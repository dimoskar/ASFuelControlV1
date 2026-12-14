/*
    Preview with @Apply=0. Confirm the database, destination line, sale, and row counts.
    @Apply=1 relinks the original sale to the existing destination line, purges
    the old invoice and its owned rows, and removes the destination-linked sale
    when its own opening and closing totalizers are equal and valid.
    A failure rolls back everything.
    Run the apply step while dispenser, invoice, payment, and coupon processing is stopped.
    The script performs local database changes only. It makes no external calls.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @OldInvoiceId uniqueidentifier = '744591A1-C2B9-4EAA-89AC-A1CE7F0CF373';
DECLARE @DestinationInvoiceId uniqueidentifier = '1E3A951A-8CB7-4595-B363-25EEA417DA4F';
DECLARE @DestinationLineId uniqueidentifier = NULL; -- Fill in if the destination has more than one line.
DECLARE @Apply bit = 0;

IF @@TRANCOUNT<>0 OR @OldInvoiceId=@DestinationInvoiceId
    THROW 51100, 'Use distinct invoices and run the script outside any existing transaction.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    -- Take the same locks as the invoice and myDiesel workers.
    CREATE TABLE #PurgeDocuments (Kind int NOT NULL, Id uniqueidentifier NOT NULL, PRIMARY KEY (Kind, Id));
    INSERT #PurgeDocuments VALUES (1,@OldInvoiceId);
    IF OBJECT_ID(N'dbo.MyDieselCouponCase',N'U') IS NOT NULL
        EXEC sys.sp_executesql N'INSERT #PurgeDocuments
            SELECT 6,CouponCaseId FROM dbo.MyDieselCouponCase WHERE InvoiceId=@old;',
            N'@old uniqueidentifier', @old=@OldInvoiceId;

    DECLARE @Resource nvarchar(255), @LockResult int;
    DECLARE documentLocks CURSOR LOCAL FAST_FORWARD FOR
        SELECT N'ASFuelControl.FiscalDocument:' + CONVERT(nvarchar(10),Kind) + N':' +
            LOWER(REPLACE(CONVERT(nvarchar(36),Id),N'-',N''))
        FROM (SELECT Kind,Id FROM #PurgeDocuments UNION ALL SELECT 1,@DestinationInvoiceId) AS documents
        ORDER BY Kind,Id;
    OPEN documentLocks;
    FETCH NEXT FROM documentLocks INTO @Resource;
    WHILE @@FETCH_STATUS=0
    BEGIN
        EXEC @LockResult=sys.sp_getapplock @Resource=@Resource, @LockMode='Exclusive',
            @LockOwner='Transaction', @LockTimeout=5000;
        IF @LockResult<0
            THROW 51101, 'An invoice or coupon is busy. No changes were made.', 1;
        FETCH NEXT FROM documentLocks INTO @Resource;
    END;
    CLOSE documentLocks;
    DEALLOCATE documentLocks;

    IF (SELECT COUNT(*) FROM dbo.Invoice WITH (UPDLOCK,HOLDLOCK)
        WHERE InvoiceId IN (@OldInvoiceId,@DestinationInvoiceId))<>2
        THROW 51102, 'The source or destination invoice was not found in the selected database.', 1;

    CREATE TABLE #PurgeKeys (Kind varchar(24) NOT NULL, Id uniqueidentifier NOT NULL, PRIMARY KEY (Kind,Id));
    INSERT #PurgeKeys SELECT 'InvoiceLine',InvoiceLineId FROM dbo.InvoiceLine WITH (UPDLOCK,HOLDLOCK) WHERE InvoiceId=@OldInvoiceId;
    INSERT #PurgeKeys SELECT 'InvoiceRelation',InvoiceRelationId FROM dbo.InvoiceRelation WITH (UPDLOCK,HOLDLOCK)
        WHERE ParentInvoiceId=@OldInvoiceId OR ChildInvoiceId=@OldInvoiceId;

    DECLARE @SaleId uniqueidentifier, @SourceLineId uniqueidentifier;
    IF (SELECT COUNT(*) FROM dbo.InvoiceLine
        WHERE InvoiceId=@OldInvoiceId AND SaleTransactionId IS NOT NULL)<>1
        THROW 51103, 'Expected exactly one sales-linked source line.', 1;
    SELECT @SaleId=SaleTransactionId,@SourceLineId=InvoiceLineId FROM dbo.InvoiceLine
        WHERE InvoiceId=@OldInvoiceId AND SaleTransactionId IS NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM dbo.SalesTransaction WITH (UPDLOCK,HOLDLOCK) WHERE SalesTransactionId=@SaleId)
        THROW 51104, 'The sales transaction is missing.', 1;

    IF @DestinationLineId IS NULL
    BEGIN
        IF (SELECT COUNT(*) FROM dbo.InvoiceLine WITH (UPDLOCK,HOLDLOCK) WHERE InvoiceId=@DestinationInvoiceId)<>1
        BEGIN
            SELECT InvoiceLineId,FuelTypeId,Volume,VolumeNormalized,TotalPrice,SaleTransactionId,TankFillingId
            FROM dbo.InvoiceLine WHERE InvoiceId=@DestinationInvoiceId;
            THROW 51105, 'Expected one destination line. Set @DestinationLineId from the result.', 1;
        END;
        SELECT @DestinationLineId=InvoiceLineId FROM dbo.InvoiceLine WHERE InvoiceId=@DestinationInvoiceId;
    END;

    IF NOT EXISTS (
        SELECT 1 FROM dbo.InvoiceLine AS destination WITH (UPDLOCK,HOLDLOCK)
        JOIN dbo.InvoiceLine AS source ON source.InvoiceLineId=@SourceLineId
        WHERE destination.InvoiceLineId=@DestinationLineId AND destination.InvoiceId=@DestinationInvoiceId
          AND destination.FuelTypeId=source.FuelTypeId AND destination.TankFillingId IS NULL
    )
        THROW 51106, 'The destination line belongs to another invoice, fuel, or tank filling.', 1;

    IF EXISTS (SELECT 1 FROM dbo.InvoiceLine WITH (UPDLOCK,HOLDLOCK)
               WHERE SaleTransactionId=@SaleId AND InvoiceLineId NOT IN (@SourceLineId,@DestinationLineId))
        THROW 51107, 'Another invoice line already references this sale. Review the extra link first.', 1;

    DECLARE @DestinationSaleId uniqueidentifier, @DuplicateSaleId uniqueidentifier;
    SELECT @DestinationSaleId=SaleTransactionId FROM dbo.InvoiceLine WHERE InvoiceLineId=@DestinationLineId;
    IF @DestinationSaleId<>@SaleId
        SET @DuplicateSaleId=@DestinationSaleId;

    SELECT DB_NAME() AS DatabaseName,@SaleId AS SalesTransactionId,
           CASE WHEN l.InvoiceLineId=@SourceLineId THEN N'Source' ELSE N'Destination' END AS Role,
           i.InvoiceId,i.Series,i.Number,i.TransactionDate,l.InvoiceLineId,
           l.SaleTransactionId AS CurrentSaleLink,l.FuelTypeId,l.Volume,l.VolumeNormalized,l.TotalPrice,l.VatAmount
    FROM dbo.InvoiceLine AS l JOIN dbo.Invoice AS i ON i.InvoiceId=l.InvoiceId
    WHERE l.InvoiceLineId IN (@SourceLineId,@DestinationLineId);

    SELECT CASE WHEN SalesTransactionId=@SaleId THEN N'Keep' ELSE N'Candidate for deletion' END AS Disposition,
           SalesTransactionId,NozzleId,TotalizerStart,TotalizerEnd,TransactionTimeStamp
    FROM dbo.SalesTransaction WITH (UPDLOCK,HOLDLOCK)
    WHERE SalesTransactionId IN (@SaleId,@DuplicateSaleId);

    IF @DuplicateSaleId IS NOT NULL
    BEGIN
        IF NOT EXISTS (
            SELECT 1 FROM dbo.SalesTransaction
            WHERE SalesTransactionId=@DuplicateSaleId
              AND TotalizerStart>=0 AND TotalizerStart=TotalizerEnd
        )
            THROW 51116, 'The destination-linked sale must have equal, valid opening and closing totalizers.', 1;

        IF EXISTS (SELECT 1 FROM dbo.InvoiceLine WITH (UPDLOCK,HOLDLOCK)
            WHERE SaleTransactionId=@DuplicateSaleId AND InvoiceLineId<>@DestinationLineId)
            THROW 51117, 'Another invoice line references the duplicate sale.', 1;
    END;

    IF EXISTS (SELECT 1 FROM dbo.InvoiceRelation WHERE InvoiceRelationId IN
        (SELECT Id FROM #PurgeKeys WHERE Kind='InvoiceRelation')
        AND (ParentInvoiceId<>@OldInvoiceId OR ChildInvoiceId<>@OldInvoiceId))
        THROW 51108, 'The old invoice belongs to an invoice relation with another document.', 1;
    IF EXISTS (SELECT 1 FROM dbo.InvoiceLine WITH (UPDLOCK,HOLDLOCK)
        WHERE InvoiceId<>@OldInvoiceId AND InvoiceRelationId IN (SELECT Id FROM #PurgeKeys WHERE Kind='InvoiceRelation'))
       OR EXISTS (
           SELECT 1 FROM dbo.InvoiceLineRelation AS r WITH (UPDLOCK,HOLDLOCK)
           WHERE (r.InvoiceRelationId IN (SELECT Id FROM #PurgeKeys WHERE Kind='InvoiceRelation')
               OR r.ParentLineId IN (SELECT Id FROM #PurgeKeys WHERE Kind='InvoiceLine')
               OR r.ChildRelationId IN (SELECT Id FROM #PurgeKeys WHERE Kind='InvoiceLine'))
             AND (r.ParentLineId NOT IN (SELECT Id FROM #PurgeKeys WHERE Kind='InvoiceLine')
               OR r.ChildRelationId NOT IN (SELECT Id FROM #PurgeKeys WHERE Kind='InvoiceLine')))
        THROW 51109, 'A line relation is shared with another invoice.', 1;
    IF EXISTS (SELECT 1 FROM dbo.InvoiceLine WHERE InvoiceId=@OldInvoiceId AND TankFillingId IS NOT NULL)
        THROW 51110, 'The source invoice has a tank filling. This script transfers only the sales link.', 1;

    -- These records govern other documents or physical tank operations.
    DECLARE @SharedChecks table (TableName sysname NOT NULL, RowFilter nvarchar(1000) NOT NULL);
    INSERT @SharedChecks VALUES
        (N'FiscalHeatingCorrection', N'@id IN (OriginalInvoiceId,CreditInvoiceId,ReplacementInvoiceId)'),
        (N'FiscalInvoiceTypeCorrection', N'@id IN (OriginalInvoiceId,CreditInvoiceId,ReplacementInvoiceId)'),
        (N'FiscalMyDieselInvoiceCorrection', N'@id IN (OriginalInvoiceId,CreditInvoiceId,ReplacementInvoiceId) OR CouponCaseId IN (SELECT Id FROM #PurgeDocuments WHERE Kind=6)'),
        (N'MyDieselCouponCase', N'MarkSourceInvoiceId=@id AND InvoiceId<>@id'),
        (N'TankFillingOperation', N'InvoiceLineId IN (SELECT Id FROM #PurgeKeys WHERE Kind=''InvoiceLine'')'),
        (N'DeliveryGroupTank', N'InvoiceLineId IN (SELECT Id FROM #PurgeKeys WHERE Kind=''InvoiceLine'')'),
        (N'Balance', N'LastSale=@duplicate'),
        (N'PendingDelivery', N'DeliveryId=@duplicate'),
        (N'MithraPendingDelivery', N'DeliveryId=@duplicate');
    IF COL_LENGTH(N'dbo.TankFilling',N'SourceInvoiceLineId') IS NOT NULL
        INSERT @SharedChecks VALUES
            (N'TankFilling', N'SourceInvoiceLineId IN (SELECT Id FROM #PurgeKeys WHERE Kind=''InvoiceLine'')');
    IF COL_LENGTH(N'dbo.InvoiceLine',N'DeliveryGroupId') IS NOT NULL
        INSERT @SharedChecks VALUES (N'InvoiceLine', N'InvoiceId=@id AND DeliveryGroupId IS NOT NULL');

    DECLARE @TableName sysname,@Filter nvarchar(1000),@Sql nvarchar(max),@Matches bigint,@Error nvarchar(2048);
    DECLARE sharedChecks CURSOR LOCAL FAST_FORWARD FOR SELECT TableName,RowFilter FROM @SharedChecks;
    OPEN sharedChecks;
    FETCH NEXT FROM sharedChecks INTO @TableName,@Filter;
    WHILE @@FETCH_STATUS=0
    BEGIN
        IF OBJECT_ID(N'dbo.' + @TableName,N'U') IS NOT NULL
        BEGIN
            SET @Sql=N'SELECT @n=COUNT_BIG(*) FROM dbo.' + QUOTENAME(@TableName) + N' WITH (UPDLOCK,HOLDLOCK) WHERE ' + @Filter;
            EXEC sys.sp_executesql @Sql,N'@id uniqueidentifier,@duplicate uniqueidentifier,@n bigint OUTPUT',
                @id=@OldInvoiceId,@duplicate=@DuplicateSaleId,@n=@Matches OUTPUT;
            IF @Matches>0
            BEGIN
                SET @Error=N'Review this shared dependency before purging: dbo.' + @TableName;
                THROW 51111,@Error,1;
            END;
        END;
        FETCH NEXT FROM sharedChecks INTO @TableName,@Filter;
    END;
    CLOSE sharedChecks;
    DEALLOCATE sharedChecks;

    IF OBJECT_ID(N'dbo.MyDieselCouponCase',N'U') IS NOT NULL
        EXEC sys.sp_executesql N'IF EXISTS (
            SELECT CouponCaseId FROM dbo.MyDieselCouponCase WITH (UPDLOCK,HOLDLOCK) WHERE InvoiceId=@old
            EXCEPT SELECT Id FROM #PurgeDocuments WHERE Kind=6
        ) OR EXISTS (
            SELECT Id FROM #PurgeDocuments WHERE Kind=6
            EXCEPT SELECT CouponCaseId FROM dbo.MyDieselCouponCase WITH (UPDLOCK,HOLDLOCK) WHERE InvoiceId=@old
        ) THROW 51112, ''Coupon ownership changed while preparing the purge.'', 1;',
            N'@old uniqueidentifier', @old=@OldInvoiceId;

    CREATE TABLE #PurgePaymentUids (Uid nvarchar(128) COLLATE DATABASE_DEFAULT PRIMARY KEY);
    IF OBJECT_ID(N'dbo.FiscalAttempt',N'U') IS NOT NULL
    BEGIN
        INSERT #PurgeKeys SELECT 'FiscalAttempt',a.AttemptId FROM dbo.FiscalAttempt AS a WITH (UPDLOCK,HOLDLOCK)
            JOIN #PurgeDocuments AS d ON d.Kind=a.DocumentKind AND d.Id=a.DocumentId;
        IF EXISTS (SELECT 1 FROM dbo.FiscalAttempt WITH (UPDLOCK,HOLDLOCK)
            WHERE OriginalAttemptId IN (SELECT Id FROM #PurgeKeys WHERE Kind='FiscalAttempt')
              AND AttemptId NOT IN (SELECT Id FROM #PurgeKeys WHERE Kind='FiscalAttempt'))
            THROW 51113, 'A fiscal attempt owned by another document references this invoice.', 1;

        -- Payment attempts use the attempt ID as the initial UID. Revisions also record void UIDs.
        INSERT #PurgePaymentUids (Uid)
        SELECT LOWER(REPLACE(CONVERT(nvarchar(36),AttemptId),N'-',N''))
        FROM dbo.FiscalAttempt WHERE Family='Payment' AND AttemptId IN (SELECT Id FROM #PurgeKeys WHERE Kind='FiscalAttempt')
        UNION
        SELECT CONVERT(nvarchar(128),u.Uid) FROM dbo.FiscalAttemptRevision AS r WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.FiscalAttempt AS a ON a.AttemptId=r.AttemptId AND a.Family='Payment'
            CROSS APPLY (VALUES (CASE WHEN ISJSON(r.SnapshotJson)=1 THEN r.SnapshotJson END)) AS json(Snapshot)
            CROSS APPLY (VALUES (JSON_VALUE(json.Snapshot,'$.Attempt.TransactionUid')),
                                (JSON_VALUE(json.Snapshot,'$.Attempt.VoidTransactionUid'))) AS u(Uid)
        WHERE a.AttemptId IN (SELECT Id FROM #PurgeKeys WHERE Kind='FiscalAttempt') AND LEN(u.Uid) BETWEEN 1 AND 128;
    END;

    IF OBJECT_ID(N'dbo.OutboundSubmission',N'U') IS NOT NULL
        INSERT #PurgeKeys
        SELECT 'OutboundSubmission',OutboundSubmissionId FROM dbo.OutboundSubmission WITH (UPDLOCK,HOLDLOCK)
        WHERE (EntityType=N'Invoice' AND EntityId=@OldInvoiceId)
           OR (EntityType=N'SalesTransaction' AND EntityId=@DuplicateSaleId);

    DECLARE @DeletePlan table (RunOrder int PRIMARY KEY,TableName sysname NOT NULL,RowFilter nvarchar(1000) NOT NULL,MatchedRows bigint NULL);
    INSERT @DeletePlan (RunOrder,TableName,RowFilter) VALUES
        (10,N'InvoiceLineRelation',N'InvoiceRelationId IN (SELECT Id FROM #PurgeKeys WHERE Kind=''InvoiceRelation'') OR ParentLineId IN (SELECT Id FROM #PurgeKeys WHERE Kind=''InvoiceLine'') OR ChildRelationId IN (SELECT Id FROM #PurgeKeys WHERE Kind=''InvoiceLine'')'),
        (20,N'FiscalPaymentEvent',N'TransactionUid IN (SELECT Uid FROM #PurgePaymentUids)'),
        (30,N'FiscalAttemptRevision',N'AttemptId IN (SELECT Id FROM #PurgeKeys WHERE Kind=''FiscalAttempt'')'),
        (40,N'FiscalAttempt',N'AttemptId IN (SELECT Id FROM #PurgeKeys WHERE Kind=''FiscalAttempt'')'),
        (50,N'FiscalHttpExchange',N'InvoiceId=@id'),
        (60,N'OutboundSubmissionAttempt',N'OutboundSubmissionId IN (SELECT Id FROM #PurgeKeys WHERE Kind=''OutboundSubmission'')'),
        (70,N'OutboundSubmission',N'OutboundSubmissionId IN (SELECT Id FROM #PurgeKeys WHERE Kind=''OutboundSubmission'')'),
        (80,N'MyDataInvoiceHistory',N'InvoiceId=@id'),
        (90,N'MyDataInvoice',N'InvoiceId=@id'),
        (100,N'MyDieselCouponCase',N'CouponCaseId IN (SELECT Id FROM #PurgeDocuments WHERE Kind=6) AND InvoiceId=@id'),
        (110,N'FiscalInvoiceWorkflow',N'InvoiceId=@id'),
        (112,N'FiscalDocumentWorkflow',N'EXISTS (SELECT 1 FROM #PurgeDocuments AS d WHERE d.Kind=DocumentKind AND d.Id=DocumentId)'),
        (120,N'FiscalDocumentLease',N'EXISTS (SELECT 1 FROM #PurgeDocuments AS d WHERE d.Kind=DocumentKind AND d.Id=DocumentId)'),
        (125,N'SendLog',N'Action=N''SalesTransaction'' AND LOWER(EntityIdentity)=LOWER(CONVERT(nvarchar(36),@duplicate))'),
        (130,N'FinTransaction',N'InvoiceId=@id'),
        (140,N'InvoiceLine',N'InvoiceLineId IN (SELECT Id FROM #PurgeKeys WHERE Kind=''InvoiceLine'')'),
        (150,N'InvoiceRelation',N'InvoiceRelationId IN (SELECT Id FROM #PurgeKeys WHERE Kind=''InvoiceRelation'')'),
        (160,N'Invoice',N'InvoiceId=@id'),
        (170,N'TankSale',N'SalesTransactionId=@duplicate'),
        (180,N'SalesTransaction',N'SalesTransactionId=@duplicate');
    IF COL_LENGTH(N'dbo.FiscalHttpExchange',N'DocumentKind') IS NOT NULL
        UPDATE @DeletePlan SET RowFilter=N'InvoiceId=@id OR EXISTS (SELECT 1 FROM #PurgeDocuments AS d WHERE d.Kind=DocumentKind AND d.Id=DocumentId)'
        WHERE TableName=N'FiscalHttpExchange';

    DECLARE @Order int;
    DECLARE planCounts CURSOR LOCAL FAST_FORWARD FOR SELECT RunOrder,TableName,RowFilter FROM @DeletePlan ORDER BY RunOrder;
    OPEN planCounts;
    FETCH NEXT FROM planCounts INTO @Order,@TableName,@Filter;
    WHILE @@FETCH_STATUS=0
    BEGIN
        IF OBJECT_ID(N'dbo.' + @TableName,N'U') IS NOT NULL
        BEGIN
            SET @Sql=N'SELECT @n=COUNT_BIG(*) FROM dbo.' + QUOTENAME(@TableName) + N' WITH (UPDLOCK,HOLDLOCK) WHERE ' + @Filter;
            EXEC sys.sp_executesql @Sql,N'@id uniqueidentifier,@duplicate uniqueidentifier,@n bigint OUTPUT',
                @id=@OldInvoiceId,@duplicate=@DuplicateSaleId,@n=@Matches OUTPUT;
            UPDATE @DeletePlan SET MatchedRows=@Matches WHERE RunOrder=@Order;
        END;
        FETCH NEXT FROM planCounts INTO @Order,@TableName,@Filter;
    END;
    CLOSE planCounts;
    DEALLOCATE planCounts;

    SELECT TableName,MatchedRows FROM @DeletePlan WHERE MatchedRows>0 ORDER BY RunOrder;
    IF @Apply=0
    BEGIN
        ROLLBACK TRANSACTION;
        RETURN;
    END;

    DECLARE @Expected bigint;
    DECLARE deletes CURSOR LOCAL FAST_FORWARD FOR
        SELECT TableName,RowFilter,MatchedRows FROM @DeletePlan
        WHERE MatchedRows>0 AND TableName<>N'SalesTransaction' ORDER BY RunOrder;
    OPEN deletes;
    FETCH NEXT FROM deletes INTO @TableName,@Filter,@Expected;
    WHILE @@FETCH_STATUS=0
    BEGIN
        SET @Sql=N'DELETE FROM dbo.' + QUOTENAME(@TableName) + N' WHERE ' + @Filter + N'; SET @n=ROWCOUNT_BIG();';
        EXEC sys.sp_executesql @Sql,N'@id uniqueidentifier,@duplicate uniqueidentifier,@n bigint OUTPUT',
            @id=@OldInvoiceId,@duplicate=@DuplicateSaleId,@n=@Matches OUTPUT;
        IF @Matches<>@Expected
        BEGIN
            SET @Error=N'Unexpected number of deleted rows in dbo.' + @TableName;
            THROW 51114,@Error,1;
        END;
        FETCH NEXT FROM deletes INTO @TableName,@Filter,@Expected;
    END;
    CLOSE deletes;
    DEALLOCATE deletes;

    UPDATE dbo.InvoiceLine SET SaleTransactionId=@SaleId
    WHERE InvoiceLineId=@DestinationLineId AND InvoiceId=@DestinationInvoiceId
      AND (SaleTransactionId=@DestinationSaleId OR (SaleTransactionId IS NULL AND @DestinationSaleId IS NULL));
    IF @@ROWCOUNT<>1
        THROW 51115, 'The destination sale link could not be saved.', 1;

    IF @DuplicateSaleId IS NOT NULL
    BEGIN
        DELETE FROM dbo.SalesTransaction WHERE SalesTransactionId=@DuplicateSaleId;
        IF @@ROWCOUNT<>1
            THROW 51118, 'The duplicate sale could not be deleted.', 1;
    END;

    DROP TABLE #PurgePaymentUids;
    DROP TABLE #PurgeKeys;
    DROP TABLE #PurgeDocuments;
    COMMIT TRANSACTION;
    SELECT @OldInvoiceId AS PurgedInvoiceId,@DestinationInvoiceId AS DestinationInvoiceId,
           @DestinationLineId AS DestinationInvoiceLineId,@SaleId AS LinkedSalesTransactionId,
           @DuplicateSaleId AS DeletedDuplicateSalesTransactionId;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;
