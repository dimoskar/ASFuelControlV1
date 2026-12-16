/*
    Run in SSMS against the site ASFuelControl database.
    Review both pairs and their single-line links with @Apply = 0.
    Set @Apply = 1 to insert the missing links together in one transaction.
    The script writes local relations only. It never submits an invoice.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply bit = 1;

IF @@TRANCOUNT <> 0
BEGIN
    RAISERROR(N'Run this script outside an existing transaction.', 16, 1);
    RETURN;
END;

IF OBJECT_ID(N'dbo.Invoice', N'U') IS NULL OR OBJECT_ID(N'dbo.InvoiceType', N'U') IS NULL
   OR OBJECT_ID(N'dbo.InvoiceLine', N'U') IS NULL OR OBJECT_ID(N'dbo.InvoiceRelation', N'U') IS NULL
   OR OBJECT_ID(N'dbo.InvoiceLineRelation', N'U') IS NULL
BEGIN
    RAISERROR(N'Select the site ASFuelControl database with the invoice relation tables.', 16, 1);
    RETURN;
END;

DECLARE @Pairs TABLE (
    PairNo int PRIMARY KEY,
    SourceInvoiceId uniqueidentifier NOT NULL UNIQUE,
    CreditInvoiceId uniqueidentifier NOT NULL UNIQUE,
    RelationType int NULL,
    InvoiceRelationId uniqueidentifier NULL,
    ParentLineId uniqueidentifier NULL,
    ChildLineId uniqueidentifier NULL,
    ExistingLineRelationId uniqueidentifier NULL
);

INSERT @Pairs (PairNo, SourceInvoiceId, CreditInvoiceId)
VALUES
    (1, 'b342f7b3-a679-417e-acc4-ed69f589e22c', 'aad8dda9-e791-44a2-a322-5ed722e1d15a'),
    (2, '4f944786-21c5-424f-8895-fb8e9c33eb15', '98481a23-c6bc-44a2-b744-771ff0a17b9c');

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @Documents TABLE (InvoiceId uniqueidentifier PRIMARY KEY);
    INSERT @Documents (InvoiceId)
    SELECT SourceInvoiceId FROM @Pairs
    UNION ALL
    SELECT CreditInvoiceId FROM @Pairs;

    IF @Apply = 1
    BEGIN
        -- Use the same application locks as the shared invoice workflow.
        DECLARE @Resource nvarchar(255), @LockResult int;
        DECLARE invoiceLocks CURSOR LOCAL FAST_FORWARD FOR
            SELECT N'ASFuelControl.FiscalDocument:1:' + LOWER(REPLACE(CONVERT(nvarchar(36), InvoiceId), N'-', N''))
            FROM @Documents ORDER BY InvoiceId;
        OPEN invoiceLocks;
        FETCH NEXT FROM invoiceLocks INTO @Resource;
        WHILE @@FETCH_STATUS = 0
        BEGIN
            EXEC @LockResult = sys.sp_getapplock @Resource = @Resource,
                @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
            IF @LockResult < 0
                RAISERROR(N'An invoice is busy. Retry when invoice processing has finished.', 16, 1);
            FETCH NEXT FROM invoiceLocks INTO @Resource;
        END;
        CLOSE invoiceLocks;
        DEALLOCATE invoiceLocks;
    END;

    IF EXISTS (
        SELECT 1 FROM @Documents AS d
        LEFT JOIN dbo.Invoice AS i WITH (UPDLOCK, HOLDLOCK) ON i.InvoiceId = d.InvoiceId
        WHERE i.InvoiceId IS NULL
    )
        RAISERROR(N'At least one of the four invoice IDs was not found in this database.', 16, 1);

    -- Match the standard transformation code. IsCancelation is also the app's
    -- legacy flag for financial credits. Official type 215 is a special cancellation.
    UPDATE pair
    SET RelationType = CASE WHEN t.IsCancelation = 1 THEN 0 ELSE 1 END
    FROM @Pairs AS pair
    JOIN dbo.Invoice AS c ON c.InvoiceId = pair.CreditInvoiceId
    JOIN dbo.InvoiceType AS t ON t.InvoiceTypeId = c.InvoiceTypeId
    WHERE t.OfficialEnumerator <> 215
      AND (t.IsCancelation = 1 OR t.OfficialEnumerator IN (168, 169, 175));

    IF EXISTS (SELECT 1 FROM @Pairs WHERE RelationType IS NULL)
        RAISERROR(N'At least one child invoice has an unrecognized credit type or is a type-215 cancellation.', 16, 1);

    IF EXISTS (
        SELECT d.InvoiceId FROM @Documents AS d
        LEFT JOIN dbo.InvoiceLine AS l WITH (UPDLOCK, HOLDLOCK) ON l.InvoiceId = d.InvoiceId
        GROUP BY d.InvoiceId
        HAVING COUNT(l.InvoiceLineId) <> 1
    )
        RAISERROR(N'Each of the four invoices must have exactly one invoice line.', 16, 1);

    UPDATE pair SET ParentLineId = s.InvoiceLineId, ChildLineId = c.InvoiceLineId
    FROM @Pairs AS pair
    JOIN dbo.InvoiceLine AS s ON s.InvoiceId = pair.SourceInvoiceId
    JOIN dbo.InvoiceLine AS c ON c.InvoiceId = pair.CreditInvoiceId
    WHERE s.FuelTypeId = c.FuelTypeId;

    IF EXISTS (SELECT 1 FROM @Pairs WHERE ParentLineId IS NULL OR ChildLineId IS NULL)
        RAISERROR(N'The source and credit line must reference the same fuel type in each pair.', 16, 1);

    -- An existing exact match can be reused. Conflicting fiscal or local-copy
    -- parents and reversed links need reconciliation before adding a new link.
    IF EXISTS (
        SELECT 1 FROM @Pairs AS pair
        JOIN dbo.InvoiceRelation AS r WITH (UPDLOCK, HOLDLOCK)
            ON r.ChildInvoiceId = pair.CreditInvoiceId AND r.RelationType IN (0, 1, 2)
        WHERE r.ParentInvoiceId <> pair.SourceInvoiceId OR r.RelationType <> pair.RelationType
    ) OR EXISTS (
        SELECT 1 FROM @Pairs AS pair
        JOIN dbo.InvoiceRelation AS r WITH (UPDLOCK, HOLDLOCK)
            ON r.ParentInvoiceId = pair.CreditInvoiceId AND r.ChildInvoiceId = pair.SourceInvoiceId
        WHERE r.RelationType IN (0, 1, 2)
    )
        RAISERROR(N'A credit already has a conflicting or reversed invoice relation. Review the existing links.', 16, 1);

    IF EXISTS (
        SELECT pair.PairNo FROM @Pairs AS pair
        JOIN dbo.InvoiceRelation AS r WITH (UPDLOCK, HOLDLOCK)
            ON r.ParentInvoiceId = pair.SourceInvoiceId AND r.ChildInvoiceId = pair.CreditInvoiceId
           AND r.RelationType = pair.RelationType
        GROUP BY pair.PairNo HAVING COUNT(*) > 1
    )
        RAISERROR(N'Duplicate invoice relations already exist. Review them before applying this script.', 16, 1);

    UPDATE pair SET InvoiceRelationId = r.InvoiceRelationId
    FROM @Pairs AS pair
    JOIN dbo.InvoiceRelation AS r WITH (UPDLOCK, HOLDLOCK)
        ON r.ParentInvoiceId = pair.SourceInvoiceId AND r.ChildInvoiceId = pair.CreditInvoiceId
       AND r.RelationType = pair.RelationType;

    IF EXISTS (
        SELECT 1 FROM @Pairs AS pair
        JOIN dbo.InvoiceLineRelation AS lr WITH (UPDLOCK, HOLDLOCK)
            ON lr.ChildRelationId = pair.ChildLineId OR lr.InvoiceRelationId = pair.InvoiceRelationId
        WHERE pair.InvoiceRelationId IS NULL OR lr.InvoiceRelationId <> pair.InvoiceRelationId
           OR lr.ParentLineId <> pair.ParentLineId OR lr.ChildRelationId <> pair.ChildLineId
    ) OR EXISTS (
        SELECT pair.PairNo FROM @Pairs AS pair
        JOIN dbo.InvoiceLineRelation AS lr WITH (UPDLOCK, HOLDLOCK)
            ON lr.InvoiceRelationId = pair.InvoiceRelationId
        GROUP BY pair.PairNo HAVING COUNT(*) > 1
    )
        RAISERROR(N'A credit line already has a conflicting or duplicate line relation. Review the existing links.', 16, 1);

    UPDATE pair SET ExistingLineRelationId = lr.InvoiceLineRelationId
    FROM @Pairs AS pair
    JOIN dbo.InvoiceLineRelation AS lr WITH (UPDLOCK, HOLDLOCK)
        ON lr.InvoiceRelationId = pair.InvoiceRelationId
       AND lr.ParentLineId = pair.ParentLineId AND lr.ChildRelationId = pair.ChildLineId;

    SELECT DB_NAME() AS DatabaseName, pair.PairNo, pair.RelationType,
           CASE pair.RelationType WHEN 0 THEN N'Cancel' ELSE N'Replace' END AS AppRelationType,
           s.Number AS SourceNumber, s.Series AS SourceSeries, s.TransactionDate AS SourceDate,
           pair.SourceInvoiceId, pair.ParentLineId, sl.FuelTypeId, sl.Volume AS SourceVolume, sl.TotalPrice AS SourceGross,
           c.Number AS CreditNumber, c.Series AS CreditSeries, c.TransactionDate AS CreditDate,
           pair.CreditInvoiceId, pair.ChildLineId, cl.Volume AS CreditVolume, cl.TotalPrice AS CreditGross,
           CASE WHEN pair.InvoiceRelationId IS NULL THEN N'Insert' ELSE N'Reuse' END AS InvoiceRelationAction,
           CASE WHEN pair.ExistingLineRelationId IS NULL THEN N'Insert' ELSE N'Reuse' END AS InvoiceLineRelationAction
    FROM @Pairs AS pair
    JOIN dbo.Invoice AS s ON s.InvoiceId = pair.SourceInvoiceId
    JOIN dbo.Invoice AS c ON c.InvoiceId = pair.CreditInvoiceId
    JOIN dbo.InvoiceLine AS sl ON sl.InvoiceLineId = pair.ParentLineId
    JOIN dbo.InvoiceLine AS cl ON cl.InvoiceLineId = pair.ChildLineId
    ORDER BY pair.PairNo;

    IF @Apply = 0
    BEGIN
        ROLLBACK TRANSACTION;
        RETURN;
    END;

    INSERT dbo.InvoiceRelation (InvoiceRelationId, ParentInvoiceId, ChildInvoiceId, RelationType)
    SELECT NEWID(), SourceInvoiceId, CreditInvoiceId, RelationType
    FROM @Pairs WHERE InvoiceRelationId IS NULL;
    DECLARE @InvoiceRelationsInserted int = @@ROWCOUNT;

    UPDATE pair SET InvoiceRelationId = r.InvoiceRelationId
    FROM @Pairs AS pair
    JOIN dbo.InvoiceRelation AS r
        ON r.ParentInvoiceId = pair.SourceInvoiceId AND r.ChildInvoiceId = pair.CreditInvoiceId
       AND r.RelationType = pair.RelationType
    WHERE pair.InvoiceRelationId IS NULL;

    INSERT dbo.InvoiceLineRelation (InvoiceLineRelationId, InvoiceRelationId, ParentLineId, ChildRelationId)
    SELECT NEWID(), InvoiceRelationId, ParentLineId, ChildLineId
    FROM @Pairs WHERE ExistingLineRelationId IS NULL;
    DECLARE @LineRelationsInserted int = @@ROWCOUNT;

    COMMIT TRANSACTION;
    SELECT @InvoiceRelationsInserted AS InvoiceRelationsInserted,
           @LineRelationsInserted AS InvoiceLineRelationsInserted;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    DECLARE @Message nvarchar(2048) = ERROR_MESSAGE();
    RAISERROR(N'%s', 16, 1, @Message);
END CATCH;
