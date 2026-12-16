/*
    One-time reconciliation for TDAP 6836 and its existing credit PT 1.
    Requires SQL Server 2019 or newer. Supports database compatibility level 100.
    Run the whole batch in SSMS.

    1. Enter the station database name. Run with @Apply = 0 to check the records.
    2. Enter the original route's account and exact credential profile name
       from the ASFuelControl route configuration. Never paste a key or password.
    3. Run the preview again. If it says Ready, change @Apply to 1 and run
       the whole batch. After Imported, retry the existing credit in the app.

    Setting @Apply to 1 adopts the recorded legacy acceptance. The batch does
    not contact AADE and cannot detect a cancellation missing from local history.
    The normalized response is derived from dbo.MyDataInvoice and is marked as
    such in the journal. No external response or lookup is claimed.
    It changes only the parent's shared journal and its fiscal document lease.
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
DECLARE @Apply bit = 0;
DECLARE @TestMode bit = NULL;              -- 0 for production, 1 for test
DECLARE @OriginalAccount nvarchar(200) = N'';
DECLARE @CredentialProfile nvarchar(200) = N'';

DECLARE @ParentId uniqueidentifier = 'DFE4EB96-5A9A-43A5-BBFC-3F8CA35F1B58';
DECLARE @CreditId uniqueidentifier = '2D145432-A0B2-4F2A-B7D6-903C262FF612';
DECLARE @Mark bigint = 400015739281317;
DECLARE @InvoiceDate date = '20261020';
DECLARE @MarkText nvarchar(20) = CONVERT(nvarchar(20), @Mark);

IF @@TRANCOUNT <> 0
    THROW 50000, 'Run this batch outside any existing transaction.', 1;

IF DB_ID() <= 4 OR NULLIF(@ExpectedDatabase, N'') IS NULL
   OR DB_NAME() <> @ExpectedDatabase
    THROW 50000, 'Set @ExpectedDatabase and select that station database.', 1;

IF OBJECT_ID(N'dbo.Invoice', N'U') IS NULL
   OR OBJECT_ID(N'dbo.InvoiceRelation', N'U') IS NULL
   OR OBJECT_ID(N'dbo.MyDataInvoice', N'U') IS NULL
   OR OBJECT_ID(N'dbo.FiscalDocumentLease', N'U') IS NULL
   OR OBJECT_ID(N'dbo.FiscalAttempt', N'U') IS NULL
   OR OBJECT_ID(N'dbo.FiscalAttemptRevision', N'U') IS NULL
    THROW 50000, 'The required ASFuelControl tables are missing.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    -- Same lock name and order as the credit workflow, which reads the parent
    -- while holding the credit lease. Transaction locks release on rollback.
    DECLARE @LockResult int;
    DECLARE @Resource nvarchar(255) =
        N'ASFuelControl.FiscalDocument:1:' + LOWER(REPLACE(CONVERT(nvarchar(36), @CreditId), N'-', N''));
    EXEC @LockResult = sys.sp_getapplock
        @Resource = @Resource, @LockMode = 'Exclusive',
        @LockOwner = 'Transaction', @LockTimeout = 5000;
    IF @LockResult < 0
        THROW 50000, 'The credit is busy. Try again after it finishes processing.', 1;

    SET @Resource =
        N'ASFuelControl.FiscalDocument:1:' + LOWER(REPLACE(CONVERT(nvarchar(36), @ParentId), N'-', N''));
    EXEC @LockResult = sys.sp_getapplock
        @Resource = @Resource, @LockMode = 'Exclusive',
        @LockOwner = 'Transaction', @LockTimeout = 5000;
    IF @LockResult < 0
        THROW 50000, 'The parent is busy. Try again after it finishes processing.', 1;

    IF NOT EXISTS (
        SELECT 1 FROM dbo.Invoice WITH (UPDLOCK, HOLDLOCK)
        WHERE InvoiceId = @ParentId AND Number = 6836
          AND CONVERT(date, TransactionDate) = @InvoiceDate
    ) OR NOT EXISTS (
        SELECT 1 FROM dbo.Invoice WITH (UPDLOCK, HOLDLOCK)
        WHERE InvoiceId = @CreditId AND Number = 1
          AND CONVERT(date, TransactionDate) = '20261123'
    )
        THROW 50000, 'The expected parent and credit were not found.', 1;

    IF (SELECT COUNT(*) FROM dbo.InvoiceRelation WITH (UPDLOCK, HOLDLOCK)
        WHERE ChildInvoiceId = @CreditId AND RelationType IN (0, 1)) <> 1
       OR NOT EXISTS (
           SELECT 1 FROM dbo.InvoiceRelation WITH (UPDLOCK, HOLDLOCK)
           WHERE ChildInvoiceId = @CreditId AND ParentInvoiceId = @ParentId
             AND RelationType = 0
       )
        THROW 50000, 'The credit no longer has the expected single parent link.', 1;

    IF (SELECT COUNT(*) FROM dbo.MyDataInvoice WITH (UPDLOCK, HOLDLOCK)
        WHERE InvoiceId = @ParentId) <> 1
       OR EXISTS (
           SELECT 1 FROM dbo.MyDataInvoice WITH (UPDLOCK, HOLDLOCK)
           WHERE Mark = @Mark AND InvoiceId <> @ParentId
       )
        THROW 50000, 'The legacy parent or MARK is ambiguous.', 1;

    DECLARE @LegacyId uniqueidentifier, @SentAt datetime, @Uid nvarchar(100);
    DECLARE @RequestXml nvarchar(max), @QrUrl nvarchar(500);
    SELECT @LegacyId = MyDataInvoiceId, @SentAt = DateTimeSent, @Uid = UPPER(LTRIM(RTRIM(Uid))),
           @RequestXml = CONVERT(nvarchar(max), [Data]), @QrUrl = QrCodeUrl
    FROM dbo.MyDataInvoice WITH (UPDLOCK, HOLDLOCK)
    WHERE InvoiceId = @ParentId AND Mark = @Mark AND Status = 3
      AND NULLIF(LTRIM(RTRIM(ProviderUrl)), N'') IS NULL
      AND ISNULL(CancelationMark, 0) = 0 AND ISNULL(CanceledByMark, 0) = 0;

    IF @LegacyId IS NULL OR @SentAt IS NULL OR @RequestXml IS NULL OR @Uid IS NULL
       OR LEN(@Uid) <> 40 OR @Uid COLLATE Latin1_General_100_BIN2 LIKE N'%[^0-9A-F]%'
        THROW 50000, 'The legacy row lacks the expected accepted MARK, UID, or request.', 1;

    IF EXISTS (
        SELECT 1 FROM dbo.FiscalAttempt AS a WITH (UPDLOCK, HOLDLOCK)
        LEFT JOIN dbo.FiscalAttemptRevision AS r
          ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
        WHERE a.DocumentKind = 1 AND a.DocumentId = @ParentId
          AND a.Family = 'Cancellation'
          AND (r.State IS NULL OR r.State NOT IN (N'Rejected', N'FailedBeforeDispatch'))
    )
        THROW 50000, 'Parent cancellation is recorded or unresolved. Reconcile it first.', 1;

    DECLARE @ExistingAttemptId uniqueidentifier, @ExistingState nvarchar(32);
    DECLARE @ExistingSnapshot nvarchar(max), @ExistingBlocking bit;
    SELECT TOP (1)
           @ExistingAttemptId = a.AttemptId, @ExistingState = r.State,
           @ExistingSnapshot = r.SnapshotJson, @ExistingBlocking = a.BlocksNewAttempt
    FROM dbo.FiscalAttempt AS a WITH (UPDLOCK, HOLDLOCK)
    LEFT JOIN dbo.FiscalAttemptRevision AS r
      ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
    WHERE a.DocumentKind = 1 AND a.DocumentId = @ParentId AND a.Family = 'Submission'
    ORDER BY a.AttemptSequence DESC;

    IF @ExistingAttemptId IS NOT NULL
    BEGIN
        IF @ExistingState = N'Accepted' AND @ExistingBlocking = 1
           AND ISJSON(@ExistingSnapshot) = 1
           AND JSON_VALUE(@ExistingSnapshot, '$.LegacyAcceptanceImport.LegacyMyDataInvoiceId')
               = LOWER(CONVERT(nvarchar(36), @LegacyId))
           AND JSON_VALUE(@ExistingSnapshot, '$.ReconciliationMark') = @MarkText
        BEGIN
            ROLLBACK TRANSACTION;
            SELECT N'Already imported' AS Result, @ExistingAttemptId AS AttemptId, @Mark AS Mark;
            RETURN;
        END;
        THROW 50000, 'The parent has an existing shared submission. Use its recorded workflow.', 1;
    END;

    IF EXISTS (
        SELECT 1 FROM dbo.FiscalAttempt WITH (UPDLOCK, HOLDLOCK)
        WHERE DocumentKind = 1 AND DocumentId = @CreditId
          AND Family IN ('Submission', 'Cancellation')
    ) OR EXISTS (
        SELECT 1 FROM dbo.MyDataInvoice WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @CreditId
    )
        THROW 50000, 'The credit already has submission or cancellation history. Resolve it first.', 1;

    -- Remove the encoding declaration for SQL XML parsing. The journal
    -- retains the original request string and its UTF-8 fingerprint.
    DECLARE @RequestForParse nvarchar(max) = @RequestXml;
    IF LEFT(@RequestForParse, 1) = NCHAR(65279) SET @RequestForParse = STUFF(@RequestForParse, 1, 1, N'');
    IF LEFT(@RequestForParse, 6) = N'<?xml ' AND CHARINDEX(N'?>', @RequestForParse) > 0
        SET @RequestForParse = STUFF(@RequestForParse, 1, CHARINDEX(N'?>', @RequestForParse) + 1, N'');

    DECLARE @Request xml;
    BEGIN TRY
        SET @Request = CONVERT(xml, @RequestForParse);
    END TRY
    BEGIN CATCH
        THROW 50000, 'The stored legacy request is not valid XML.', 1;
    END CATCH;
    IF @Request IS NULL
        THROW 50000, 'The stored legacy request is not valid XML.', 1;

    DECLARE @OriginalCount int;
    ;WITH XMLNAMESPACES (DEFAULT 'http://www.aade.gr/myDATA/invoice/v1.0')
    SELECT @OriginalCount = @Request.value('count(/InvoicesDoc/invoice)', 'int');
    IF @OriginalCount <> 1
        THROW 50000, 'The stored request must contain one direct myDATA invoice.', 1;

    DECLARE @IssuerVat nvarchar(40), @Branch int, @Series nvarchar(50), @InvoiceType nvarchar(20);
    DECLARE @OriginalAA int, @OriginalDate date;
    ;WITH XMLNAMESPACES (DEFAULT 'http://www.aade.gr/myDATA/invoice/v1.0')
    SELECT @IssuerVat = @Request.value('(/InvoicesDoc/invoice/issuer/vatNumber/text())[1]', 'nvarchar(40)'),
           @Branch = TRY_CAST(@Request.value('(/InvoicesDoc/invoice/issuer/branch/text())[1]', 'nvarchar(20)') AS int),
           @Series = COALESCE(@Request.value('(/InvoicesDoc/invoice/invoiceHeader/series/text())[1]', 'nvarchar(50)'), N''),
           @InvoiceType = @Request.value('(/InvoicesDoc/invoice/invoiceHeader/invoiceType/text())[1]', 'nvarchar(20)'),
           @OriginalAA = TRY_CAST(@Request.value('(/InvoicesDoc/invoice/invoiceHeader/aa/text())[1]', 'nvarchar(30)') AS int),
           @OriginalDate = TRY_CAST(@Request.value('(/InvoicesDoc/invoice/invoiceHeader/issueDate/text())[1]', 'nvarchar(30)') AS date);

    IF ISNULL(LEN(@IssuerVat), 0) <> 9 OR @IssuerVat COLLATE Latin1_General_100_BIN2 LIKE N'%[^0-9]%'
       OR @Branch IS NULL OR @Branch < 0 OR NULLIF(@InvoiceType, N'') IS NULL
       OR ISNULL(@OriginalAA, 0) <> 6836 OR @OriginalDate IS NULL OR @OriginalDate <> @InvoiceDate
        THROW 50000, 'The stored request does not have the expected invoice identity and issuer.', 1;

    SET @OriginalAccount = LTRIM(RTRIM(@OriginalAccount));
    SET @CredentialProfile = LTRIM(RTRIM(@CredentialProfile));
    IF @TestMode IS NULL OR NULLIF(@OriginalAccount, N'') IS NULL
       OR NULLIF(@CredentialProfile, N'') IS NULL
    BEGIN
        IF @Apply = 1
            THROW 50000, 'Supply the original myDATA route details before applying.', 1;
        ROLLBACK TRANSACTION;
        SELECT N'Awaiting original myDATA route' AS Result, @ParentId AS ParentId,
               @CreditId AS CreditId, @Mark AS Mark, @SentAt AS LegacySentAt;
        RETURN;
    END;

    DECLARE @Payload varbinary(max) = CONVERT(varbinary(max),
        CONVERT(varchar(max), @RequestXml COLLATE Latin1_General_100_BIN2_UTF8));
    DECLARE @Sha256 char(64) = LOWER(CONVERT(char(64), HASHBYTES('SHA2_256', @Payload), 2));
    IF @Sha256 IS NULL
        THROW 50000, 'Could not calculate the request fingerprint.', 1;

    IF ISNULL(@Apply, 0) = 0
    BEGIN
        ROLLBACK TRANSACTION;
        SELECT N'Ready' AS Result, @ParentId AS ParentId, @CreditId AS CreditId,
               @Mark AS Mark, @TestMode AS TestMode, @Sha256 AS RequestSha256;
        RETURN;
    END;

    DECLARE @BaseUrl nvarchar(150) = CASE WHEN @TestMode = 1
        THEN N'https://mydataapidev.aade.gr/' ELSE N'https://mydatapi.aade.gr/myDATA/' END;
    DECLARE @Scope nvarchar(400) = @BaseUrl + N'|' + @OriginalAccount;
    DECLARE @Route nvarchar(max), @Identity nvarchar(max), @RoutingContext nvarchar(max);
    SELECT @Route = (SELECT N'myDATA' AS ProviderKey, @TestMode AS TestMode,
        @IssuerVat AS IssuerVat, @Branch AS IssuerBranch, @CredentialProfile AS CredentialProfile,
        @OriginalAccount AS Account, @BaseUrl AS MyDataBaseUrl FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
    SELECT @Identity = (SELECT @Series AS Series, N'6836' AS AA,
        CONVERT(char(10), @InvoiceDate, 23) AS IssueDate, @InvoiceType AS InvoiceType
        FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
    SELECT @RoutingContext = (SELECT 1 AS Version, JSON_QUERY(@Route) AS Route,
        JSON_QUERY(@Identity) AS [Identity] FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);

    -- Compatibility response used by the parent mapper. Its provenance is
    -- explicit here and in the audit metadata, with no invented HTTP exchange.
    DECLARE @Response xml = (SELECT N'LegacyMyDataInvoice' AS [@evidenceSource],
        N'Success' AS statusCode, @MarkText AS invoiceMark, @Uid AS invoiceUid, @QrUrl AS qrUrl
        FOR XML PATH('response'), ROOT('ResponseDoc'), TYPE);
    DECLARE @AttemptId uniqueidentifier = NEWID();
    DECLARE @NowUtc datetime2(7) = SYSUTCDATETIME();
    -- The legacy sender used DateTime.Now. Athens was UTC+03 on 2026-10-20.
    DECLARE @StartedUtc datetime2(7) = CONVERT(datetime2(7), DATEADD(hour, -3, @SentAt));
    DECLARE @AttemptText nvarchar(36) = LOWER(CONVERT(nvarchar(36), @AttemptId));
    DECLARE @ParentText nvarchar(36) = LOWER(CONVERT(nvarchar(36), @ParentId));
    DECLARE @Audit nvarchar(max) = (SELECT LOWER(CONVERT(nvarchar(36), @LegacyId)) AS LegacyMyDataInvoiceId,
        ORIGINAL_LOGIN() AS ImportedBy, @NowUtc AS ImportedAtUtc,
        N'dbo.MyDataInvoice' AS Source, 3 AS LegacyStatus, CONVERT(bit, 0) AS LiveAADELookup
        FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
    DECLARE @Snapshot nvarchar(max) = (
        SELECT @RoutingContext AS RoutingContext, @AttemptText AS AttemptId, @ParentText AS InvoiceId,
               @Scope AS Scope, @RequestXml AS RequestXml, CONVERT(nvarchar(max), @Response) AS ResponseXml,
               @Uid AS ReconciliationUid,
               @MarkText AS ReconciliationMark, N'Accepted' AS State,
               CONVERT(varchar(33), @StartedUtc, 126) + 'Z' AS StartedUtc,
               CONVERT(varchar(33), @NowUtc, 126) + 'Z' AS CompletedUtc,
               JSON_QUERY(@Audit) AS LegacyAcceptanceImport
        FOR JSON PATH, WITHOUT_ARRAY_WRAPPER
    );

    DECLARE @Fence bigint;
    UPDATE dbo.FiscalDocumentLease WITH (UPDLOCK, HOLDLOCK)
    SET FencingToken = FencingToken + 1
    WHERE DocumentKind = 1 AND DocumentId = @ParentId;
    IF @@ROWCOUNT = 0
        INSERT dbo.FiscalDocumentLease (DocumentKind, DocumentId, FencingToken)
        VALUES (1, @ParentId, 1);
    SELECT @Fence = FencingToken FROM dbo.FiscalDocumentLease
    WHERE DocumentKind = 1 AND DocumentId = @ParentId;

    INSERT dbo.FiscalAttempt
        (AttemptId, DocumentKind, DocumentId, Family, Operation, Scope, PayloadFormat,
         RequestPayload, RequestSha256, CreatedUtc, CurrentRevision, BlocksNewAttempt, OriginalAttemptId)
    VALUES
        (@AttemptId, 1, @ParentId, 'Submission', 'Issue', N'myDATA|' + @Scope, N'xml; charset=utf-8',
         @Payload, @Sha256, @StartedUtc, 0, 1, NULL);

    INSERT dbo.FiscalAttemptRevision (AttemptId, Revision, State, RecordedUtc, SnapshotJson, FencingToken)
    VALUES (@AttemptId, 0, N'Accepted', @NowUtc, @Snapshot, @Fence);

    COMMIT TRANSACTION;
    SELECT N'Imported' AS Result, @AttemptId AS AttemptId, @ParentId AS ParentId,
           @CreditId AS CreditId, @Mark AS Mark, @Sha256 AS RequestSha256;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
