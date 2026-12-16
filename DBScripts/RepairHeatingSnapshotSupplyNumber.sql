/*
    One-invoice, database-only repair for the installed heating correction tool.
    SQL Server 2019+ (station compatibility level 100 supported).

    Select the station database in SSMS and set @ExpectedDatabase and @InvoiceId.
    Run with @Apply = 0. Review the current Invoice.SupplyNumber, original MARK,
    and previous snapshot hash. If the number is correct, fill in the expected
    values, set @Apply = 1, rerun, then rescan in the heating correction tool.

    The only invoice JSON field changed is $.Invoice.Invoice.SupplyCode. The
    original bytes are retained in dbo.FiscalHeatingSupplySnapshotRepair before
    the update commits. The station must permit creation of that audit table on
    first apply. The actual accepted request/response, invoice and MARK are left
    untouched. This does not issue, credit, cancel, print or reissue anything.
    This script is for a shared-provider invoice with an existing snapshot. The
    legacy direct-myDATA invoices without snapshots are outside this repair.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

DECLARE @ExpectedDatabase sysname = N'';
DECLARE @InvoiceId uniqueidentifier = NULL;
DECLARE @Apply bit = 0;
DECLARE @ExpectedMark bigint = NULL;
DECLARE @ExpectedSupplyNumber nvarchar(500) = NULL;
DECLARE @ExpectedOldSha256 varchar(64) = NULL;

IF @@TRANCOUNT <> 0 OR DB_ID() <= 4 OR @ExpectedDatabase = N'' OR DB_NAME() <> @ExpectedDatabase
    THROW 50000, 'Select the station database and set @ExpectedDatabase. Run outside a transaction.', 1;

IF @InvoiceId IS NULL
    THROW 50000, 'Set @InvoiceId to the exact original invoice GUID.', 1;

IF OBJECT_ID(N'dbo.FiscalInvoiceWorkflow', N'U') IS NULL OR OBJECT_ID(N'dbo.FiscalHeatingCorrection', N'U') IS NULL
   OR OBJECT_ID(N'dbo.FiscalAttempt', N'U') IS NULL OR OBJECT_ID(N'dbo.FiscalAttemptRevision', N'U') IS NULL
   OR OBJECT_ID(N'dbo.FiscalDocumentLease', N'U') IS NULL OR OBJECT_ID(N'dbo.InvoiceRelation', N'U') IS NULL
   OR OBJECT_ID(N'dbo.MyDataInvoice', N'U') IS NULL
    THROW 50000, 'The required ASFuelControl workflow, correction or evidence tables are missing.', 1;

IF (SELECT compatibility_level FROM sys.databases WHERE database_id = DB_ID(N'tempdb')) < 130
    THROW 50000, 'This SQL Server instance must support JSON parsing in tempdb at compatibility level 130 or later.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @IdText nvarchar(36) = LOWER(CONVERT(nvarchar(36), @InvoiceId));
    DECLARE @ExternalId nvarchar(32) = REPLACE(@IdText, N'-', N'');
    DECLARE @Resource nvarchar(255) = N'ASFuelControl.FiscalDocument:1:' + @ExternalId;
    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive',
        @LockOwner = 'Transaction', @LockTimeout = 5000;
    IF @LockResult < 0
        THROW 50000, 'The invoice is being processed. Try again after it finishes.', 1;

    DECLARE @Number int, @Series nvarchar(50), @Supply nvarchar(500);
    SELECT @Number = i.Number, @Series = i.Series, @Supply = NULLIF(LTRIM(RTRIM(i.SupplyNumber)), N'')
    FROM dbo.Invoice AS i WITH (UPDLOCK, HOLDLOCK) WHERE i.InvoiceId = @InvoiceId;
    IF ISNULL(@Number, 0) <= 0 OR @Supply IS NULL
        THROW 50000, 'The original invoice needs an issued number and a populated current SupplyNumber.', 1;

    IF EXISTS (SELECT 1 FROM dbo.InvoiceRelation WITH (UPDLOCK, HOLDLOCK)
               WHERE ParentInvoiceId = @InvoiceId OR ChildInvoiceId = @InvoiceId)
       OR EXISTS (SELECT 1 FROM dbo.FiscalHeatingCorrection WITH (UPDLOCK, HOLDLOCK)
                  WHERE OriginalInvoiceId = @InvoiceId OR CreditInvoiceId = @InvoiceId OR ReplacementInvoiceId = @InvoiceId)
       OR EXISTS (SELECT 1 FROM dbo.FiscalAttempt WITH (UPDLOCK, HOLDLOCK)
                  WHERE DocumentKind = 1 AND DocumentId = @InvoiceId
                    AND Family IN ('Cancellation', 'Payment', 'ProviderSession', 'Signing'))
       OR EXISTS (SELECT 1 FROM dbo.MyDataInvoice WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @InvoiceId
                  AND (ISNULL(CancelationMark, 0) <> 0 OR ISNULL(CanceledByMark, 0) <> 0))
        THROW 50000, 'This invoice has related documents, an existing correction or conflicting fiscal history. Reconcile it first.', 1;

    DECLARE @OldBytes varbinary(max), @OldHash varchar(64);
    SELECT @OldBytes = w.Payload, @OldHash = w.PayloadSha256
    FROM dbo.FiscalInvoiceWorkflow AS w WITH (UPDLOCK, HOLDLOCK) WHERE w.InvoiceId = @InvoiceId;
    IF ISNULL(DATALENGTH(@OldBytes), 0) = 0
        THROW 50000, 'The original has no shared workflow snapshot. This is not a legacy backfill script.', 1;
    IF LOWER(CONVERT(char(64), HASHBYTES('SHA2_256', @OldBytes), 2)) <> @OldHash
        THROW 50000, 'The original snapshot fingerprint is invalid.', 1;

    -- Assign the bytes directly to a UTF-8 column, so the station's ANSI code
    -- page never interprets the Greek text. Confirm the full byte round-trip.
    DECLARE @Utf8 TABLE (TextValue varchar(max) COLLATE Latin1_General_100_BIN2_UTF8);
    INSERT @Utf8 (TextValue) VALUES (@OldBytes);
    DECLARE @OldJson nvarchar(max);
    SELECT @OldJson = CONVERT(nvarchar(max), TextValue) FROM @Utf8;
    IF ISNULL(ISJSON(@OldJson), 0) <> 1
       OR CONVERT(varbinary(max), CONVERT(varchar(max), @OldJson COLLATE Latin1_General_100_BIN2_UTF8)) <> @OldBytes
       OR ISNULL(LOWER(JSON_VALUE(@OldJson, '$.InvoiceId')), N'') <> @IdText
       OR ISNULL(LOWER(JSON_VALUE(@OldJson, '$.Invoice.Invoice.InvoiceId')), N'') <> @IdText
       OR ISNULL(TRY_CAST(JSON_VALUE(@OldJson, '$.Invoice.Invoice.Number') AS int), 0) <> @Number
       OR ISNULL(JSON_VALUE(@OldJson, '$.Invoice.Invoice.InvoiceSeries.InvoiceType.InvoiceTypeMode'), N'') <> N'0'
       OR JSON_VALUE(@OldJson, '$.MyDieselCouponCaseId') IS NOT NULL
        THROW 50000, 'The original workflow is not a valid, matching shared sale snapshot.', 1;

    DECLARE @AttemptId uniqueidentifier, @State nvarchar(32), @Blocks bit, @Operation varchar(24), @Scope nvarchar(1024);
    DECLARE @AcceptedSnapshot nvarchar(max), @RequestBytes varbinary(max), @RequestHash char(64);
    SELECT TOP (1) @AttemptId = a.AttemptId, @State = r.State, @Blocks = a.BlocksNewAttempt,
           @Operation = a.Operation, @Scope = a.Scope, @AcceptedSnapshot = r.SnapshotJson,
           @RequestBytes = a.RequestPayload, @RequestHash = a.RequestSha256
    FROM dbo.FiscalAttempt AS a WITH (UPDLOCK, HOLDLOCK)
    LEFT JOIN dbo.FiscalAttemptRevision AS r ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
    WHERE a.DocumentKind = 1 AND a.DocumentId = @InvoiceId AND a.Family = 'Submission'
    ORDER BY a.AttemptSequence DESC;

    DECLARE @Provider nvarchar(32) = JSON_VALUE(@OldJson, '$.Provider.ProviderKey');
    IF @AttemptId IS NULL OR ISNULL(@State, N'') <> N'Accepted' OR ISNULL(@Blocks, 0) <> 1
       OR @Operation <> 'Issue' OR ISNULL(@Provider, N'') COLLATE Latin1_General_100_BIN2 NOT IN (N'iTimologia', N'Ilyda.Direct')
       OR @Scope NOT LIKE @Provider + N'|%' OR ISNULL(ISJSON(@AcceptedSnapshot), 0) <> 1
       OR ISNULL(DATALENGTH(@RequestBytes), 0) = 0
       OR LOWER(CONVERT(char(64), HASHBYTES('SHA2_256', @RequestBytes), 2)) <> @RequestHash
       OR ISNULL(LOWER(JSON_VALUE(@AcceptedSnapshot, '$.InvoiceId')), N'') <> @IdText
       OR ISNULL(LOWER(JSON_VALUE(@AcceptedSnapshot, '$.AttemptId')), N'') <> LOWER(CONVERT(nvarchar(36), @AttemptId))
        THROW 50000, 'A matching accepted provider issue with its original request evidence is required.', 1;

    DECLARE @Response nvarchar(max), @RouteContext nvarchar(max), @SupplyFields int, @SupplyFieldType int;
    EXEC tempdb.sys.sp_executesql N'
        SELECT @body = ResponseJson, @route = RoutingContext FROM OPENJSON(@accepted)
            WITH (ResponseJson nvarchar(max), RoutingContext nvarchar(max));
        SELECT @fields = COUNT(*), @kind = MAX([type]) FROM OPENJSON(@workflow, ''$.Invoice.Invoice'')
            WHERE [key] = N''SupplyCode'';',
        N'@accepted nvarchar(max), @workflow nvarchar(max), @body nvarchar(max) OUTPUT, @route nvarchar(max) OUTPUT,
          @fields int OUTPUT, @kind int OUTPUT',
        @AcceptedSnapshot, @OldJson, @Response OUTPUT, @RouteContext OUTPUT, @SupplyFields OUTPUT, @SupplyFieldType OUTPUT;

    IF @SupplyFields > 1 OR (@SupplyFields = 1 AND @SupplyFieldType NOT IN (0, 1))
        THROW 50000, 'The original supply field is not a single JSON string or null. No repair was attempted.', 1;
    IF ISNULL(ISJSON(@Response), 0) <> 1 OR ISNULL(ISJSON(@RouteContext), 0) <> 1
        THROW 50000, 'The accepted provider response or route evidence is missing.', 1;
    IF ISNULL(JSON_VALUE(@RouteContext, '$.Route.ProviderKey'), N'') COLLATE Latin1_General_100_BIN2 <> @Provider
       OR ISNULL(JSON_VALUE(@RouteContext, '$.Route.TestMode'), N'') NOT IN (N'true', N'false')
       OR ISNULL(JSON_VALUE(@RouteContext, '$.Route.TestMode'), N'') <> ISNULL(JSON_VALUE(@OldJson, '$.Provider.TestMode'), N'')
       OR ISNULL(JSON_VALUE(@RouteContext, '$.Route.IssuerVat'), N'') <> ISNULL(JSON_VALUE(@OldJson, '$.Provider.IssuerVat'), N'')
       OR ISNULL(JSON_VALUE(@RouteContext, '$.Route.Account'), N'') COLLATE Latin1_General_100_BIN2 <> ISNULL(JSON_VALUE(@OldJson, '$.Provider.Account'), N'')
        THROW 50000, 'The saved workflow and accepted provider route disagree.', 1;

    DECLARE @Mark bigint, @Uid nvarchar(4000);
    IF @Provider = N'iTimologia'
    BEGIN
        SELECT @Mark = TRY_CAST(JSON_VALUE(@Response, '$.data.mark') AS bigint), @Uid = JSON_VALUE(@Response, '$.data.uid');
        IF COALESCE(NULLIF(JSON_VALUE(@Response, '$.data.cancelled_by_mark'), N''), N'0') <> N'0'
           OR (JSON_VALUE(@Response, '$.data.ext_system_id') IS NOT NULL
               AND LOWER(REPLACE(JSON_VALUE(@Response, '$.data.ext_system_id'), N'-', N'')) <> @ExternalId)
            THROW 50000, 'The accepted response is cancelled or belongs to a different invoice.', 1;
    END;
    ELSE
    BEGIN
        SELECT @Mark = TRY_CAST(JSON_VALUE(@Response, '$.invoiceMarking.mark') AS bigint),
               @Uid = JSON_VALUE(@Response, '$.invoiceMarking.invoiceIdentifier');
        IF COALESCE(NULLIF(JSON_VALUE(@Response, '$.invoiceMarking.cancellationMark'), N''), N'0') <> N'0'
           OR NULLIF(LTRIM(RTRIM(JSON_VALUE(@Response, '$.invoiceMarking.verificationHash'))), N'') IS NULL
            THROW 50000, 'The Ilyda acceptance is cancelled or lacks authentication evidence.', 1;
    END;

    IF ISNULL(@Mark, 0) <= 0 OR NULLIF(LTRIM(RTRIM(@Uid)), N'') IS NULL
       OR EXISTS (SELECT 1 FROM dbo.MyDataInvoice WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @InvoiceId AND Mark > 0 AND Mark <> @Mark)
        THROW 50000, 'The accepted response has missing or conflicting MARK/UID evidence.', 1;

    DECLARE @OldSupply nvarchar(4000) = JSON_VALUE(@OldJson, '$.Invoice.Invoice.SupplyCode');
    IF @OldSupply IS NOT NULL AND CONVERT(varbinary(max), @OldSupply) = CONVERT(varbinary(max), @Supply)
    BEGIN
        ROLLBACK TRANSACTION;
        SELECT N'Snapshot already matches the current supply number' AS Result, @InvoiceId AS InvoiceId,
               @Mark AS OriginalMark, @Supply AS SupplyNumber;
        RETURN;
    END;

    DECLARE @NewJson nvarchar(max) = JSON_MODIFY(@OldJson, '$.Invoice.Invoice.SupplyCode', @Supply);
    -- Normalize just this property to the same marker and compare the entire
    -- remaining JSON byte-for-byte before writing anything.
    DECLARE @BeforeNormalized nvarchar(max) = JSON_MODIFY(@OldJson, '$.Invoice.Invoice.SupplyCode', N'#supply#');
    DECLARE @AfterNormalized nvarchar(max) = JSON_MODIFY(@NewJson, '$.Invoice.Invoice.SupplyCode', N'#supply#');
    IF ISNULL(JSON_VALUE(@NewJson, '$.Invoice.Invoice.SupplyCode'), N'') COLLATE Latin1_General_100_BIN2 <> @Supply
       OR CONVERT(varbinary(max), @BeforeNormalized) <> CONVERT(varbinary(max), @AfterNormalized)
        THROW 50000, 'The proposed change was not limited to the original snapshot supply field.', 1;

    DECLARE @NewBytes varbinary(max) = CONVERT(varbinary(max), CONVERT(varchar(max), @NewJson COLLATE Latin1_General_100_BIN2_UTF8));
    DECLARE @NewHash char(64) = LOWER(CONVERT(char(64), HASHBYTES('SHA2_256', @NewBytes), 2));

    IF ISNULL(@Apply, 0) = 0
    BEGIN
        ROLLBACK TRANSACTION;
        SELECT N'Preview only' AS Result, @InvoiceId AS InvoiceId, @Series AS Series, @Number AS InvoiceNumber,
               @Provider AS Provider, @Mark AS OriginalMark, @OldSupply AS PreviousSnapshotSupply,
               @Supply AS CurrentSupplyNumber, @OldHash AS ExpectedOldSha256, @NewHash AS ProposedSha256;
        RETURN;
    END;

    IF ISNULL(@ExpectedMark, 0) <> @Mark OR ISNULL(@ExpectedOldSha256, '') <> @OldHash
       OR ISNULL(@ExpectedSupplyNumber, N'') COLLATE Latin1_General_100_BIN2 <> @Supply
        THROW 50000, 'The confirmed MARK, current supply number and old fingerprint must match the preview.', 1;

    -- Serialize initial audit-table creation across concurrent repairs.
    EXEC @LockResult = sys.sp_getapplock @Resource = N'ASFuelControl.HeatingSupplySnapshotRepairAudit',
        @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
    IF @LockResult < 0
        THROW 50000, 'The supply repair audit is busy. Try again.', 1;

    IF OBJECT_ID(N'dbo.FiscalHeatingSupplySnapshotRepair', N'U') IS NULL
        EXEC sys.sp_executesql N'CREATE TABLE dbo.FiscalHeatingSupplySnapshotRepair
            (InvoiceId uniqueidentifier NOT NULL PRIMARY KEY, OriginalAttemptId uniqueidentifier NOT NULL,
             OriginalMark bigint NOT NULL, PreviousSupply nvarchar(4000) NULL, CorrectedSupply nvarchar(500) NOT NULL,
             PreviousPayload varbinary(max) NOT NULL, PreviousSha256 char(64) NOT NULL, CorrectedSha256 char(64) NOT NULL,
             RepairedAtUtc datetime2(7) NOT NULL, RepairedBy sysname NOT NULL);';

    EXEC sys.sp_executesql N'
        IF EXISTS (SELECT 1 FROM dbo.FiscalHeatingSupplySnapshotRepair WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @id)
            THROW 50000, ''This invoice already has a supply repair audit record. Review it before changing the snapshot again.'', 1;
        INSERT dbo.FiscalHeatingSupplySnapshotRepair (InvoiceId, OriginalAttemptId, OriginalMark, PreviousSupply,
            CorrectedSupply, PreviousPayload, PreviousSha256, CorrectedSha256, RepairedAtUtc, RepairedBy)
        VALUES (@id, @attempt, @mark, @previous, @current, @payload, @oldHash, @newHash, SYSUTCDATETIME(), ORIGINAL_LOGIN());',
        N'@id uniqueidentifier, @attempt uniqueidentifier, @mark bigint, @previous nvarchar(4000), @current nvarchar(500),
          @payload varbinary(max), @oldHash char(64), @newHash char(64)',
        @InvoiceId, @AttemptId, @Mark, @OldSupply, @Supply, @OldBytes, @OldHash, @NewHash;

    DECLARE @Fence bigint;
    UPDATE dbo.FiscalDocumentLease SET FencingToken = FencingToken + 1 WHERE DocumentKind = 1 AND DocumentId = @InvoiceId;
    IF @@ROWCOUNT <> 1 THROW 50000, 'The original fiscal lease is missing.', 1;
    SELECT @Fence = FencingToken FROM dbo.FiscalDocumentLease WHERE DocumentKind = 1 AND DocumentId = @InvoiceId;

    UPDATE dbo.FiscalInvoiceWorkflow
    SET Payload = @NewBytes, PayloadSha256 = @NewHash, FencingToken = @Fence
    WHERE InvoiceId = @InvoiceId AND PayloadSha256 = @OldHash AND Payload = @OldBytes;
    IF @@ROWCOUNT <> 1 THROW 50000, 'The snapshot changed during repair. No repair was committed.', 1;

    COMMIT TRANSACTION;
    SELECT N'Snapshot supply updated; rescan the invoice in the heating tool' AS Result,
           @InvoiceId AS InvoiceId, @Mark AS OriginalMark, @OldSupply AS PreviousSnapshotSupply,
           @Supply AS CurrentSupplyNumber, @OldHash AS PreviousSha256, @NewHash AS CorrectedSha256;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
