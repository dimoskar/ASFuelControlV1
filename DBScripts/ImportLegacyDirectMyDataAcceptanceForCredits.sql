/*
    Adopt recorded direct-myDATA acceptance for the two original invoices.
    SQL Server 2019 or later. Run the entire batch in SSMS.

    1. Run with @Apply = 0 against the station database. Review both rows.
    2. Verify each MARK in the original myDATA environment against the displayed
       issuer, branch, issue date, series, number and UID, including cancellation.
    3. Fill in the database name, environment and original myDATA user ID and
       shared route credential-profile name (no API keys or passwords). If the
       originals used different routes, stop and reconcile them separately.
    4. Set @VerifiedInMyData = 1 and preview again. When both rows show Ready or
       Already imported, set @Apply = 1. Retry only the existing credits in the app.

    This batch changes only the parents' journal and fiscal document leases.
    It makes no external calls. The journal identifies the legacy evidence and
    labels its normalized compatibility response; it records no HTTP exchange.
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

DECLARE @Apply bit = 0;
DECLARE @ExpectedDatabase sysname = N'';
DECLARE @TestMode bit = NULL;              -- 0 = production, 1 = test
DECLARE @OriginalAccount nvarchar(200) = N'';
DECLARE @CredentialProfile nvarchar(200) = N'';
DECLARE @VerifiedInMyData bit = 0;         -- Operator confirmed both original MARKs and routes

IF @@TRANCOUNT <> 0
    THROW 50000, 'Run this batch outside any existing transaction.', 1;

IF DB_ID() <= 4 OR (@ExpectedDatabase <> N'' AND DB_NAME() <> @ExpectedDatabase)
    THROW 50000, 'Select the station database and check @ExpectedDatabase.', 1;

IF OBJECT_ID(N'dbo.Invoice', N'U') IS NULL OR OBJECT_ID(N'dbo.InvoiceRelation', N'U') IS NULL
   OR OBJECT_ID(N'dbo.MyDataInvoice', N'U') IS NULL OR OBJECT_ID(N'dbo.FiscalDocumentLease', N'U') IS NULL
   OR OBJECT_ID(N'dbo.FiscalAttempt', N'U') IS NULL OR OBJECT_ID(N'dbo.FiscalAttemptRevision', N'U') IS NULL
    THROW 50000, 'The required ASFuelControl tables are missing.', 1;

SET @OriginalAccount = LTRIM(RTRIM(@OriginalAccount));
SET @CredentialProfile = LTRIM(RTRIM(@CredentialProfile));
DECLARE @CanApply bit = CASE WHEN NULLIF(@ExpectedDatabase, N'') IS NOT NULL
                              AND @TestMode IS NOT NULL AND NULLIF(@OriginalAccount, N'') IS NOT NULL
                              AND NULLIF(@CredentialProfile, N'') IS NOT NULL AND @VerifiedInMyData = 1
                        THEN 1 ELSE 0 END;
IF @Apply = 1 AND @CanApply = 0
    THROW 50000, 'Fill in and verify the original route, database and both myDATA MARKs before applying.', 1;

DECLARE @Targets TABLE (
    PairNo int PRIMARY KEY,
    ParentId uniqueidentifier NOT NULL UNIQUE,
    CreditId uniqueidentifier NOT NULL UNIQUE,
    Mark bigint NOT NULL UNIQUE,
    ExpectedSentDate date NOT NULL,
    LegacyId uniqueidentifier NULL,
    Uid nvarchar(100) NULL,
    SentAt datetime NULL,
    QrUrl nvarchar(500) NULL,
    RequestText nvarchar(max) NULL,
    RequestXml xml NULL,
    IssuerVat nvarchar(40) NULL,
    Branch int NULL,
    Series nvarchar(50) NULL,
    InvoiceType nvarchar(20) NULL,
    AA int NULL,
    IssueDate date NULL,
    Payload varbinary(max) NULL,
    Sha256 char(64) NULL,
    ExistingAttemptId uniqueidentifier NULL,
    NewAttemptId uniqueidentifier NULL
);

INSERT @Targets (PairNo, ParentId, CreditId, Mark, ExpectedSentDate)
VALUES
    (1, 'b342f7b3-a679-417e-acc4-ed69f589e22c', 'aad8dda9-e791-44a2-a322-5ed722e1d15a', 400015676066310, '20261015'),
    (2, '4f944786-21c5-424f-8895-fb8e9c33eb15', '98481a23-c6bc-44a2-b744-771ff0a17b9c', 400015704175118, '20261017');

BEGIN TRY
    BEGIN TRANSACTION;

    IF @Apply = 1
    BEGIN
        -- Lock both credits before either parent, as the credit workflow does.
        DECLARE @Resource nvarchar(255), @LockResult int;
        DECLARE invoiceLocks CURSOR LOCAL FAST_FORWARD FOR
            SELECT N'ASFuelControl.FiscalDocument:1:' + LOWER(REPLACE(CONVERT(nvarchar(36), InvoiceId), N'-', N''))
            FROM (SELECT CreditId AS InvoiceId, 0 AS LockPriority FROM @Targets
                  UNION ALL SELECT ParentId, 1 FROM @Targets) AS d
            ORDER BY LockPriority, InvoiceId;
        OPEN invoiceLocks;
        FETCH NEXT FROM invoiceLocks INTO @Resource;
        WHILE @@FETCH_STATUS = 0
        BEGIN
            EXEC @LockResult = sys.sp_getapplock @Resource = @Resource,
                @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
            IF @LockResult < 0
                THROW 50000, 'An invoice is busy; no import was applied.', 1;
            FETCH NEXT FROM invoiceLocks INTO @Resource;
        END;
        CLOSE invoiceLocks;
        DEALLOCATE invoiceLocks;
    END;

    IF EXISTS (
        SELECT 1 FROM @Targets AS t
        LEFT JOIN dbo.Invoice AS p WITH (UPDLOCK, HOLDLOCK) ON p.InvoiceId = t.ParentId
        LEFT JOIN dbo.Invoice AS c WITH (UPDLOCK, HOLDLOCK) ON c.InvoiceId = t.CreditId
        WHERE p.InvoiceId IS NULL OR c.InvoiceId IS NULL OR p.Number <= 0
    )
        THROW 50000, 'The two expected parents and credits were not found, or a parent has no invoice number.', 1;

    IF EXISTS (
        SELECT 1 FROM @Targets AS t
        WHERE 1 <> (SELECT COUNT(*) FROM dbo.InvoiceRelation AS r WITH (UPDLOCK, HOLDLOCK)
                    WHERE r.ChildInvoiceId = t.CreditId AND r.RelationType IN (0, 1))
           OR NOT EXISTS (SELECT 1 FROM dbo.InvoiceRelation AS r WITH (UPDLOCK, HOLDLOCK)
                          WHERE r.ChildInvoiceId = t.CreditId AND r.ParentInvoiceId = t.ParentId
                            AND r.RelationType IN (0, 1))
    )
        THROW 50000, 'A credit lacks its expected single fiscal parent link.', 1;

    IF EXISTS (
        SELECT 1 FROM @Targets AS t
        WHERE 1 <> (SELECT COUNT(*) FROM dbo.MyDataInvoice AS m WITH (UPDLOCK, HOLDLOCK) WHERE m.InvoiceId = t.ParentId)
           OR EXISTS (SELECT 1 FROM dbo.MyDataInvoice AS m WITH (UPDLOCK, HOLDLOCK)
                      WHERE m.Mark = t.Mark AND m.InvoiceId <> t.ParentId)
    )
        THROW 50000, 'A legacy record or MARK is missing or ambiguous.', 1;

    UPDATE t SET LegacyId = m.MyDataInvoiceId, Uid = UPPER(LTRIM(RTRIM(m.Uid))),
        SentAt = m.DateTimeSent, QrUrl = m.QrCodeUrl, RequestText = CONVERT(nvarchar(max), m.Data)
    FROM @Targets AS t
    JOIN dbo.MyDataInvoice AS m WITH (UPDLOCK, HOLDLOCK) ON m.InvoiceId = t.ParentId AND m.Mark = t.Mark
    WHERE m.Status = 3 AND CONVERT(date, m.DateTimeSent) = t.ExpectedSentDate
      AND NULLIF(LTRIM(RTRIM(m.ProviderUrl)), N'') IS NULL
      AND ISNULL(m.CancelationMark, 0) = 0 AND ISNULL(m.CanceledByMark, 0) = 0;

    IF EXISTS (
        SELECT 1 FROM @Targets WHERE LegacyId IS NULL OR RequestText IS NULL
           OR ISNULL(LEN(Uid), 0) <> 40 OR Uid COLLATE Latin1_General_100_BIN2 LIKE N'%[^0-9A-F]%'
    )
        THROW 50000, 'A parent lacks the expected uncancelled direct-myDATA legacy record, UID, or archived request.', 1;

    IF EXISTS (
        SELECT 1 FROM @Targets AS t
        JOIN dbo.FiscalAttempt AS a WITH (UPDLOCK, HOLDLOCK)
            ON a.DocumentKind = 1 AND a.DocumentId = t.ParentId AND a.Family = 'Cancellation'
        LEFT JOIN dbo.FiscalAttemptRevision AS r ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
        WHERE r.State IS NULL OR r.State NOT IN (N'Rejected', N'FailedBeforeDispatch')
    )
        THROW 50000, 'A parent has a recorded or unresolved cancellation. Reconcile it before importing.', 1;

    -- Strip the XML declaration for parsing Unicode text. Preserve RequestText.
    UPDATE t SET RequestXml = CONVERT(xml,
        CASE WHEN LEFT(s.Body, 5) = N'<?xml' AND CHARINDEX(N'?>', s.Body) > 0
             THEN STUFF(s.Body, 1, CHARINDEX(N'?>', s.Body) + 1, N'') ELSE s.Body END)
    FROM @Targets AS t
    CROSS APPLY (VALUES (CASE WHEN LEFT(t.RequestText, 1) = NCHAR(65279)
                              THEN STUFF(t.RequestText, 1, 1, N'') ELSE t.RequestText END)) AS s(Body);

    ;WITH XMLNAMESPACES (DEFAULT 'http://www.aade.gr/myDATA/invoice/v1.0')
    UPDATE t SET IssuerVat = RequestXml.value('(/InvoicesDoc/invoice/issuer/vatNumber/text())[1]', 'nvarchar(40)'),
        Branch = TRY_CAST(RequestXml.value('(/InvoicesDoc/invoice/issuer/branch/text())[1]', 'nvarchar(20)') AS int),
        Series = COALESCE(RequestXml.value('(/InvoicesDoc/invoice/invoiceHeader/series/text())[1]', 'nvarchar(50)'), N''),
        InvoiceType = RequestXml.value('(/InvoicesDoc/invoice/invoiceHeader/invoiceType/text())[1]', 'nvarchar(20)'),
        AA = TRY_CAST(RequestXml.value('(/InvoicesDoc/invoice/invoiceHeader/aa/text())[1]', 'nvarchar(30)') AS int),
        IssueDate = TRY_CAST(RequestXml.value('(/InvoicesDoc/invoice/invoiceHeader/issueDate/text())[1]', 'nvarchar(30)') AS date)
    FROM @Targets AS t
    WHERE RequestXml.value('count(/InvoicesDoc/invoice)', 'int') = 1;

    IF EXISTS (
        SELECT 1 FROM @Targets AS t JOIN dbo.Invoice AS p ON p.InvoiceId = t.ParentId
        WHERE ISNULL(LEN(t.IssuerVat), 0) <> 9 OR t.IssuerVat COLLATE Latin1_General_100_BIN2 LIKE N'%[^0-9]%'
           OR t.Branch IS NULL OR t.Branch < 0 OR NULLIF(t.InvoiceType, N'') IS NULL
           OR t.AA IS NULL OR t.AA <> p.Number OR t.IssueDate IS NULL OR t.IssueDate <> CONVERT(date, p.TransactionDate)
           OR t.Series COLLATE Latin1_General_100_BIN2 <> ISNULL(p.Series, N'') COLLATE Latin1_General_100_BIN2
    )
        THROW 50000, 'An archived direct-myDATA XML request does not match the stored original invoice identity.', 1;

    UPDATE t SET ExistingAttemptId = a.AttemptId
    FROM @Targets AS t
    CROSS APPLY (
        SELECT TOP (1) fa.AttemptId, fa.CurrentRevision, fa.BlocksNewAttempt
        FROM dbo.FiscalAttempt AS fa WITH (UPDLOCK, HOLDLOCK)
        WHERE fa.DocumentKind = 1 AND fa.DocumentId = t.ParentId AND fa.Family = 'Submission'
        ORDER BY fa.AttemptSequence DESC
    ) AS a
    JOIN dbo.FiscalAttemptRevision AS r ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
    CROSS APPLY (VALUES (CASE WHEN ISJSON(r.SnapshotJson) = 1 THEN r.SnapshotJson ELSE N'{}' END)) AS valid(SnapshotJson)
    WHERE r.State = N'Accepted' AND a.BlocksNewAttempt = 1
      AND JSON_VALUE(valid.SnapshotJson, '$.LegacyAcceptanceImport.LegacyMyDataInvoiceId') = LOWER(CONVERT(nvarchar(36), t.LegacyId))
      AND JSON_VALUE(valid.SnapshotJson, '$.ReconciliationMark') = CONVERT(nvarchar(20), t.Mark);

    IF EXISTS (
        SELECT 1 FROM @Targets AS t JOIN dbo.FiscalAttempt AS a WITH (UPDLOCK, HOLDLOCK)
            ON a.DocumentKind = 1 AND a.DocumentId = t.ParentId AND a.Family = 'Submission'
        WHERE t.ExistingAttemptId IS NULL
    )
        THROW 50000, 'A parent already has different submission history. Reconcile through its existing attempt.', 1;

    IF EXISTS (
        SELECT 1 FROM @Targets AS t WHERE t.ExistingAttemptId IS NULL
          AND (EXISTS (SELECT 1 FROM dbo.FiscalAttempt AS a WITH (UPDLOCK, HOLDLOCK)
                       WHERE a.DocumentKind = 1 AND a.DocumentId = t.CreditId AND a.Family IN ('Submission', 'Cancellation'))
            OR EXISTS (SELECT 1 FROM dbo.MyDataInvoice AS m WITH (UPDLOCK, HOLDLOCK) WHERE m.InvoiceId = t.CreditId))
    )
        THROW 50000, 'A credit already has submission or cancellation history. Review that history first.', 1;

    UPDATE @Targets SET Payload = CONVERT(varbinary(max), CONVERT(varchar(max), RequestText COLLATE Latin1_General_100_BIN2_UTF8));
    UPDATE @Targets SET Sha256 = LOWER(CONVERT(char(64), HASHBYTES('SHA2_256', Payload), 2));

    SELECT DB_NAME() AS DatabaseName, PairNo, ParentId, CreditId, Mark, Uid, IssuerVat, Branch,
           Series, AA AS InvoiceNumber, IssueDate, InvoiceType, SentAt, Sha256 AS RequestSha256,
           CASE WHEN ExistingAttemptId IS NOT NULL THEN N'Already imported'
                WHEN @CanApply = 1 THEN N'Ready' ELSE N'Awaiting route details and myDATA verification' END AS Result
    FROM @Targets ORDER BY PairNo;

    IF @Apply = 0
    BEGIN
        ROLLBACK TRANSACTION;
        RETURN;
    END;

    DECLARE @BaseUrl nvarchar(150) = CASE WHEN @TestMode = 1
        THEN N'https://mydataapidev.aade.gr/' ELSE N'https://mydatapi.aade.gr/myDATA/' END;
    DECLARE @Scope nvarchar(400) = @BaseUrl + N'|' + @OriginalAccount;
    DECLARE @NowUtc datetime2(7) = SYSUTCDATETIME();

    UPDATE @Targets SET NewAttemptId = NEWID() WHERE ExistingAttemptId IS NULL;

    UPDATE d SET FencingToken = FencingToken + 1
    FROM dbo.FiscalDocumentLease AS d WITH (UPDLOCK, HOLDLOCK)
    JOIN @Targets AS t ON d.DocumentKind = 1 AND d.DocumentId = t.ParentId
    WHERE t.NewAttemptId IS NOT NULL;

    INSERT dbo.FiscalDocumentLease (DocumentKind, DocumentId, FencingToken)
    SELECT 1, t.ParentId, 1 FROM @Targets AS t WHERE t.NewAttemptId IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM dbo.FiscalDocumentLease AS d WITH (UPDLOCK, HOLDLOCK)
                      WHERE d.DocumentKind = 1 AND d.DocumentId = t.ParentId);

    INSERT dbo.FiscalAttempt (AttemptId, DocumentKind, DocumentId, Family, Operation, Scope, PayloadFormat,
                              RequestPayload, RequestSha256, CreatedUtc, CurrentRevision, BlocksNewAttempt, OriginalAttemptId)
    SELECT NewAttemptId, 1, ParentId, 'Submission', 'Issue', N'myDATA|' + @Scope, N'xml; charset=utf-8',
           Payload, Sha256, @NowUtc, 0, 1, NULL
    FROM @Targets WHERE NewAttemptId IS NOT NULL;

    INSERT dbo.FiscalAttemptRevision (AttemptId, Revision, State, RecordedUtc, SnapshotJson, FencingToken)
    SELECT t.NewAttemptId, 0, N'Accepted', @NowUtc, snapshot.Json, d.FencingToken
    FROM @Targets AS t
    JOIN dbo.FiscalDocumentLease AS d ON d.DocumentKind = 1 AND d.DocumentId = t.ParentId
    CROSS APPLY (SELECT N'myDATA' AS ProviderKey, @TestMode AS TestMode, t.IssuerVat, t.Branch AS IssuerBranch,
                        @CredentialProfile AS CredentialProfile, @OriginalAccount AS Account, @BaseUrl AS MyDataBaseUrl
                 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS route(Json)
    CROSS APPLY (SELECT t.Series, CONVERT(nvarchar(30), t.AA) AS AA, CONVERT(char(10), t.IssueDate, 23) AS IssueDate,
                        t.InvoiceType FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS identityFields(Json)
    CROSS APPLY (SELECT 1 AS Version, JSON_QUERY(route.Json) AS Route, JSON_QUERY(identityFields.Json) AS [Identity]
                 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS contextFields(Json)
    CROSS APPLY (SELECT N'LegacyMyDataInvoice' AS [@evidenceSource], N'Success' AS statusCode,
                        t.Mark AS invoiceMark, t.Uid AS invoiceUid, t.QrUrl AS qrUrl
                 FOR XML PATH('response'), ROOT('ResponseDoc'), TYPE) AS response(XmlBody)
    CROSS APPLY (SELECT LOWER(CONVERT(nvarchar(36), t.LegacyId)) AS LegacyMyDataInvoiceId,
                        ORIGINAL_LOGIN() AS ImportedBy, @NowUtc AS ImportedAtUtc, t.SentAt AS LegacySentAtLocal,
                        N'dbo.MyDataInvoice' AS Source, 3 AS LegacyStatus,
                        @VerifiedInMyData AS OperatorVerifiedInMyData, CONVERT(bit, 0) AS LiveAADELookup
                 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS audit(Json)
    CROSS APPLY (SELECT contextFields.Json AS RoutingContext, LOWER(CONVERT(nvarchar(36), t.NewAttemptId)) AS AttemptId,
                        LOWER(CONVERT(nvarchar(36), t.ParentId)) AS InvoiceId, @Scope AS Scope,
                        t.RequestText AS RequestXml, CONVERT(nvarchar(max), response.XmlBody) AS ResponseXml,
                        t.Uid AS ReconciliationUid, CONVERT(nvarchar(20), t.Mark) AS ReconciliationMark, N'Accepted' AS State,
                        CONVERT(varchar(33), @NowUtc, 126) + 'Z' AS StartedUtc,
                        CONVERT(varchar(33), @NowUtc, 126) + 'Z' AS CompletedUtc,
                        JSON_QUERY(audit.Json) AS LegacyAcceptanceImport
                 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS snapshot(Json)
    WHERE t.NewAttemptId IS NOT NULL;

    COMMIT TRANSACTION;
    SELECT PairNo, ParentId, CreditId, Mark, COALESCE(NewAttemptId, ExistingAttemptId) AS AttemptId,
           CASE WHEN NewAttemptId IS NULL THEN N'Already imported' ELSE N'Imported' END AS Result
    FROM @Targets ORDER BY PairNo;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
