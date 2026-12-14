/*
    Run against the intended ASFuelControl database. @Apply = 0 previews only.
    @Apply = 1 deletes one unsigned, unprinted invoice and its owned rows.
    Fiscal evidence, fuel movements, and links to other invoices block deletion.
    Keep invoice numbering and the station's audit history intact.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @InvoiceId uniqueidentifier = '744591A1-C2B9-4EAA-89AC-A1CE7F0CF373';
DECLARE @Apply bit = 0;

IF @@TRANCOUNT <> 0
    THROW 51000, 'Run this script outside an existing transaction.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @Resource nvarchar(255) = N'ASFuelControl.FiscalDocument:1:' +
        LOWER(REPLACE(CONVERT(nvarchar(36), @InvoiceId), N'-', N''));
    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock @Resource=@Resource, @LockMode='Exclusive',
        @LockOwner='Transaction', @LockTimeout=5000;
    IF @LockResult < 0
        THROW 51001, 'The invoice is busy. No changes were made.', 1;

    IF NOT EXISTS (SELECT 1 FROM dbo.Invoice WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId=@InvoiceId)
        THROW 51002, 'The invoice was not found in the selected database.', 1;

    SELECT DB_NAME() AS DatabaseName, InvoiceId, InvoiceTypeId, Series, Number, TransactionDate,
           TotalAmount, IsPrinted,
           CONVERT(bit, CASE WHEN NULLIF(LTRIM(RTRIM(InvoiceSignature)), N'') IS NULL THEN 0 ELSE 1 END) AS HasSignature
    FROM dbo.Invoice WHERE InvoiceId=@InvoiceId;

    DECLARE @Lines table (Id uniqueidentifier PRIMARY KEY);
    INSERT @Lines (Id)
        SELECT InvoiceLineId FROM dbo.InvoiceLine WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId=@InvoiceId;

    DECLARE @Relations table (Id uniqueidentifier PRIMARY KEY);
    INSERT @Relations (Id)
        SELECT InvoiceRelationId FROM dbo.InvoiceRelation WITH (UPDLOCK, HOLDLOCK)
        WHERE ParentInvoiceId=@InvoiceId OR ChildInvoiceId=@InvoiceId;

    DECLARE @LineRelations table (Id uniqueidentifier PRIMARY KEY);
    INSERT @LineRelations (Id)
        SELECT InvoiceLineRelationId FROM dbo.InvoiceLineRelation WITH (UPDLOCK, HOLDLOCK)
        WHERE InvoiceRelationId IN (SELECT Id FROM @Relations)
           OR ParentLineId IN (SELECT Id FROM @Lines)
           OR ChildRelationId IN (SELECT Id FROM @Lines);

    DECLARE @Ledger table (Id uniqueidentifier PRIMARY KEY);
    INSERT @Ledger (Id)
        SELECT FinTransactionId FROM dbo.FinTransaction WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId=@InvoiceId;

    CREATE TABLE #InvoiceDeleteReview
    (
        Disposition nvarchar(12) NOT NULL,
        SourceName sysname NOT NULL,
        MatchedRows bigint NOT NULL
    );

    INSERT #InvoiceDeleteReview VALUES (N'Delete', N'Invoice', 1);
    INSERT #InvoiceDeleteReview SELECT N'Delete', N'InvoiceLine', COUNT_BIG(*) FROM @Lines;
    INSERT #InvoiceDeleteReview SELECT N'Delete', N'InvoiceRelation', COUNT_BIG(*) FROM @Relations;
    INSERT #InvoiceDeleteReview SELECT N'Delete', N'InvoiceLineRelation', COUNT_BIG(*) FROM @LineRelations;
    INSERT #InvoiceDeleteReview SELECT N'Delete', N'FinTransaction', COUNT_BIG(*) FROM @Ledger;

    INSERT #InvoiceDeleteReview
        SELECT N'Block', N'Invoice is signed or printed', COUNT_BIG(*)
        FROM dbo.Invoice
        WHERE InvoiceId=@InvoiceId AND (IsPrinted=1 OR NULLIF(LTRIM(RTRIM(InvoiceSignature)), N'') IS NOT NULL);
    INSERT #InvoiceDeleteReview
        SELECT N'Block', N'Invoice line links to a sale or tank filling', COUNT_BIG(*)
        FROM dbo.InvoiceLine
        WHERE InvoiceId=@InvoiceId AND (SaleTransactionId IS NOT NULL OR TankFillingId IS NOT NULL);
    INSERT #InvoiceDeleteReview
        SELECT N'Block', N'Links to other invoices', COUNT_BIG(*)
        FROM dbo.InvoiceRelation
        WHERE InvoiceRelationId IN (SELECT Id FROM @Relations)
          AND (ParentInvoiceId<>@InvoiceId OR ChildInvoiceId<>@InvoiceId);
    INSERT #InvoiceDeleteReview
        SELECT N'Block', N'Other invoices reference target relations', COUNT_BIG(*)
        FROM dbo.InvoiceLine WITH (UPDLOCK, HOLDLOCK)
        WHERE InvoiceId<>@InvoiceId AND InvoiceRelationId IN (SELECT Id FROM @Relations);
    INSERT #InvoiceDeleteReview
        SELECT N'Block', N'Line mappings reference other invoices', COUNT_BIG(*)
        FROM dbo.InvoiceLineRelation
        WHERE InvoiceLineRelationId IN (SELECT Id FROM @LineRelations)
          AND (ParentLineId NOT IN (SELECT Id FROM @Lines) OR ChildRelationId NOT IN (SELECT Id FROM @Lines));

    -- Check journal and workflow tables where installed. Their invoice links are often soft references.
    DECLARE @Checks table (TableName sysname, RowFilter nvarchar(1000), Disposition nvarchar(12));
    INSERT @Checks VALUES
        (N'MyDataInvoice', N'InvoiceId=@id', N'Block'),
        (N'MyDataInvoiceHistory', N'InvoiceId=@id', N'Block'),
        (N'FiscalAttempt', N'DocumentKind=1 AND DocumentId=@id', N'Block'),
        (N'FiscalHttpExchange', N'InvoiceId=@id', N'Block'),
        (N'FiscalHeatingCorrection', N'@id IN (OriginalInvoiceId,CreditInvoiceId,ReplacementInvoiceId)', N'Block'),
        (N'FiscalInvoiceTypeCorrection', N'@id IN (OriginalInvoiceId,CreditInvoiceId,ReplacementInvoiceId)', N'Block'),
        (N'FiscalMyDieselInvoiceCorrection', N'@id IN (OriginalInvoiceId,CreditInvoiceId,ReplacementInvoiceId)', N'Block'),
        (N'MyDieselCouponCase', N'@id IN (InvoiceId,MarkSourceInvoiceId)', N'Block'),
        (N'OutboundSubmission', N'EntityId=@id', N'Block'),
        (N'TankFillingOperation', N'InvoiceLineId IN (SELECT InvoiceLineId FROM dbo.InvoiceLine WHERE InvoiceId=@id)', N'Block'),
        (N'DeliveryGroupTank', N'InvoiceLineId IN (SELECT InvoiceLineId FROM dbo.InvoiceLine WHERE InvoiceId=@id)', N'Block'),
        (N'FiscalInvoiceWorkflow', N'InvoiceId=@id', N'Delete'),
        (N'FiscalDocumentLease', N'DocumentKind=1 AND DocumentId=@id', N'Delete');

    IF COL_LENGTH(N'dbo.FiscalHttpExchange', N'DocumentKind') IS NOT NULL
        UPDATE @Checks SET RowFilter=N'InvoiceId=@id OR (DocumentKind=1 AND DocumentId=@id)' WHERE TableName=N'FiscalHttpExchange';
    IF COL_LENGTH(N'dbo.InvoiceLine', N'DeliveryGroupId') IS NOT NULL
        INSERT @Checks VALUES (N'InvoiceLine', N'InvoiceId=@id AND DeliveryGroupId IS NOT NULL', N'Block');
    IF COL_LENGTH(N'dbo.TankFilling', N'SourceInvoiceLineId') IS NOT NULL
        INSERT @Checks VALUES (N'TankFilling', N'SourceInvoiceLineId IN (SELECT InvoiceLineId FROM dbo.InvoiceLine WHERE InvoiceId=@id)', N'Block');

    DECLARE @TableName sysname, @RowFilter nvarchar(1000), @Disposition nvarchar(12), @Sql nvarchar(max);
    DECLARE checks CURSOR LOCAL FAST_FORWARD FOR SELECT TableName, RowFilter, Disposition FROM @Checks;
    OPEN checks;
    FETCH NEXT FROM checks INTO @TableName, @RowFilter, @Disposition;
    WHILE @@FETCH_STATUS=0
    BEGIN
        IF OBJECT_ID(N'dbo.' + @TableName, N'U') IS NOT NULL
        BEGIN
            SET @Sql=N'INSERT #InvoiceDeleteReview
                SELECT @disposition, @name, COUNT_BIG(*) FROM dbo.' + QUOTENAME(@TableName) +
                N' WITH (UPDLOCK, HOLDLOCK) WHERE ' + @RowFilter + N';';
            EXEC sys.sp_executesql @Sql, N'@id uniqueidentifier, @disposition nvarchar(12), @name sysname',
                @id=@InvoiceId, @disposition=@Disposition, @name=@TableName;
        END;
        FETCH NEXT FROM checks INTO @TableName, @RowFilter, @Disposition;
    END;
    CLOSE checks;
    DEALLOCATE checks;

    SELECT Disposition, SourceName, MatchedRows FROM #InvoiceDeleteReview
        WHERE MatchedRows>0 ORDER BY Disposition, SourceName;

    IF @Apply=0
    BEGIN
        ROLLBACK TRANSACTION;
        RETURN;
    END;

    IF EXISTS (SELECT 1 FROM #InvoiceDeleteReview WHERE Disposition=N'Block' AND MatchedRows>0)
        THROW 51003, 'Deletion blocked. Review the Block rows in the result. No changes were made.', 1;

    DELETE FROM dbo.InvoiceLineRelation WHERE InvoiceLineRelationId IN (SELECT Id FROM @LineRelations);
    DELETE FROM dbo.InvoiceLine WHERE InvoiceLineId IN (SELECT Id FROM @Lines);
    DELETE FROM dbo.InvoiceRelation WHERE InvoiceRelationId IN (SELECT Id FROM @Relations);
    DELETE FROM dbo.FinTransaction WHERE FinTransactionId IN (SELECT Id FROM @Ledger);
    IF OBJECT_ID(N'dbo.FiscalInvoiceWorkflow', N'U') IS NOT NULL
        EXEC sys.sp_executesql N'DELETE FROM dbo.FiscalInvoiceWorkflow WHERE InvoiceId=@id;',
            N'@id uniqueidentifier', @id=@InvoiceId;
    IF OBJECT_ID(N'dbo.FiscalDocumentLease', N'U') IS NOT NULL
        EXEC sys.sp_executesql N'DELETE FROM dbo.FiscalDocumentLease WHERE DocumentKind=1 AND DocumentId=@id;',
            N'@id uniqueidentifier', @id=@InvoiceId;

    DELETE FROM dbo.Invoice WHERE InvoiceId=@InvoiceId;
    IF @@ROWCOUNT<>1
        THROW 51004, 'The final delete affected an unexpected number of invoices.', 1;

    DROP TABLE #InvoiceDeleteReview;
    COMMIT TRANSACTION;
    SELECT @InvoiceId AS DeletedInvoiceId;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;
