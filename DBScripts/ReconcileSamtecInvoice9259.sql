/*
    Invoice 9259 only. SQL Server 2008 R2 / compatibility level 100.

    1. Run in SSMS against the station database. Set @ExpectedDatabase and
       preview with @Apply = 0. Check the invoice, current attempt and payment.
    2. Record authoritative Samtec confirmation that this InvoiceUID was not
       signed and POS confirmation that the original EUR 87.01 payment on
       terminal 01187403 did not charge. Enter both evidence references or
       describe the source and finding for each, without card data.
       Enter UTC lookup times if available. If unavailable, set
       @AttestBothOutcomesAfterDispatch = 1 only if you verified both final
       outcomes for the dispatch shown in the preview. The audit will record
       the attestation time and leave any missing lookup time blank.
       A timeout, missing last invoice, or blank POS screen is insufficient.
    3. Compare the preview with the prefilled attempt ID, revision and host
       payment type below. If they differ, review the new state and evidence
       before making any change. Set @Apply = 1 and run in the same station
       database. The script records the outcome without sending.
    4. Refresh invoice 9259 in the app. Use "Διαβίβαση" and confirm the new
       signing attempt. The app rebuilds the request from the saved invoice.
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

DECLARE @ExpectedDatabase sysname = N'ASFuelControlDB';
DECLARE @Apply bit = 0;
DECLARE @ExpectedAttemptId uniqueidentifier = '0DB36F89-8D6B-40A7-90C3-9FE3B17E1452';
DECLARE @ExpectedRevision bigint = 6;
DECLARE @ExpectedPaymentType int = 0; -- Credit (on account).
DECLARE @AttestBothOutcomesAfterDispatch bit = 0;
DECLARE @SamtecEvidence nvarchar(2000) = NULL;
DECLARE @SamtecCheckedUtc datetime2(7) = NULL;
DECLARE @PosEvidence nvarchar(2000) = NULL;
DECLARE @PosCheckedUtc datetime2(7) = NULL;

DECLARE @InvoiceId uniqueidentifier = 'e8597ade-0383-4a20-89de-359fc5d615da';
DECLARE @InvoiceNumber int = 9259;
DECLARE @TerminalId varchar(8) = '01187403';
DECLARE @Amount decimal(18,2) = 87.01;

IF @@TRANCOUNT <> 0 OR @Apply IS NULL
BEGIN
    RAISERROR(N'Use a session with no open transaction and set @Apply to 0 or 1.', 16, 1);
    RETURN;
END;

IF DB_ID() <= 4 OR NULLIF(LTRIM(RTRIM(@ExpectedDatabase)), N'') IS NULL OR DB_NAME() <> @ExpectedDatabase
BEGIN
    RAISERROR(N'Select the station database and set @ExpectedDatabase to match it.', 16, 1);
    RETURN;
END;

IF OBJECT_ID(N'dbo.Invoice', N'U') IS NULL OR OBJECT_ID(N'dbo.InvoiceType', N'U') IS NULL
    OR OBJECT_ID(N'dbo.MyDataInvoice', N'U') IS NULL OR OBJECT_ID(N'dbo.FiscalInvoiceWorkflow', N'U') IS NULL
    OR OBJECT_ID(N'dbo.FiscalDocumentLease', N'U') IS NULL OR OBJECT_ID(N'dbo.FiscalAttempt', N'U') IS NULL
    OR OBJECT_ID(N'dbo.FiscalAttemptRevision', N'U') IS NULL
BEGIN
    RAISERROR(N'The expected ASFuelControl tables are missing.', 16, 1);
    RETURN;
END;

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @LockResult int;
    DECLARE @Resource nvarchar(255) = N'ASFuelControl.FiscalDocument:1:' +
        LOWER(REPLACE(CONVERT(nvarchar(36), @InvoiceId), N'-', N''));
    EXEC @LockResult = sys.sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive',
        @LockOwner = 'Transaction', @LockTimeout = 5000;
    IF @LockResult < 0
        RAISERROR(N'The application holds the fiscal invoice lock. Close its invoice window and retry.', 16, 1);

    DECLARE @PaymentType int;
    SELECT @PaymentType = i.PaymentType
    FROM dbo.Invoice AS i WITH (UPDLOCK, HOLDLOCK)
    INNER JOIN dbo.InvoiceType AS t WITH (HOLDLOCK) ON t.InvoiceTypeId = i.InvoiceTypeId
    WHERE i.InvoiceId = @InvoiceId AND i.[Number] = @InvoiceNumber
        AND i.TransactionDate >= '20261211' AND i.TransactionDate < '20261212'
        AND ISNULL(i.Series, N'') = N'' AND t.OfficialEnumerator = 222 AND i.TotalAmount = @Amount
        AND ISNULL(i.IsPrinted, 0) = 0 AND NULLIF(i.InvoiceSignature, N'') IS NULL
        AND NULLIF(i.QRCodeData, N'') IS NULL;

    IF @PaymentType IS NULL OR @PaymentType NOT IN (0, 1, 3, 4)
        RAISERROR(N'The invoice is ineligible or its corrected host payment type is missing, unsupported or still card.', 16, 1);

    IF EXISTS (SELECT 1 FROM dbo.MyDataInvoice WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @InvoiceId)
        RAISERROR(N'Saved myDATA history requires separate reconciliation.', 16, 1);

    IF NOT EXISTS (SELECT 1 FROM dbo.FiscalInvoiceWorkflow WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @InvoiceId)
        RAISERROR(N'The original fiscal workflow is missing.', 16, 1);

    DECLARE @AttemptId uniqueidentifier, @Revision bigint, @State nvarchar(32), @Blocking bit;
    DECLARE @Format nvarchar(128), @Scope nvarchar(1024), @RequestHash char(64);
    DECLARE @Wire varchar(max), @Outcome nvarchar(max), @RecordedUtc datetime2(7);
    SELECT TOP (1) @AttemptId = a.AttemptId, @Revision = a.CurrentRevision, @Blocking = a.BlocksNewAttempt,
        @Format = a.PayloadFormat, @Scope = a.Scope, @RequestHash = a.RequestSha256,
        @Wire = CONVERT(varchar(max), a.RequestPayload), @State = r.State,
        @Outcome = r.SnapshotJson, @RecordedUtc = r.RecordedUtc
    FROM dbo.FiscalAttempt AS a WITH (UPDLOCK, HOLDLOCK)
    INNER JOIN dbo.FiscalAttemptRevision AS r WITH (HOLDLOCK)
        ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
    WHERE a.DocumentKind = 1 AND a.DocumentId = @InvoiceId AND a.Family = 'Signing' AND a.Operation = 'Sign'
    ORDER BY a.AttemptSequence DESC;

    IF @AttemptId IS NULL OR @State <> N'Unknown' OR @Blocking <> 1
        OR @Format <> N'samtec-sign-json/v1' OR CHARINDEX(N'"SignerKey":"Samtec"', @Scope) = 0
        OR CHARINDEX('"InvoiceUID":"' + CONVERT(varchar(36), @InvoiceId) + '"', @Wire) = 0
        OR CHARINDEX('"InvoiceNo":"9259"', @Wire) = 0
        OR CHARINDEX('"Payments":[{"Type":1,', @Wire) = 0
        OR CHARINDEX('"EftposTID":"' + @TerminalId + '"', @Wire) = 0
        OR CHARINDEX(N'"Response":null', @Outcome) = 0
        OR CHARINDEX(N'"ResultDiagnostic":"Signing was interrupted; the original outcome must be reconciled."', @Outcome) = 0
        RAISERROR(N'The latest signing revision is no longer the reported interrupted Samtec card request.', 16, 1);

    IF EXISTS (
        SELECT 1
        FROM dbo.FiscalAttempt AS a WITH (UPDLOCK, HOLDLOCK)
        LEFT JOIN dbo.FiscalAttemptRevision AS r WITH (HOLDLOCK)
            ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
        WHERE a.DocumentKind = 1 AND a.DocumentId = @InvoiceId AND a.AttemptId <> @AttemptId
            AND (a.Family <> 'Signing' OR a.Operation <> 'Sign' OR a.BlocksNewAttempt = 1
                OR r.State IS NULL OR r.State NOT IN (N'Rejected', N'FailedBeforeDispatch'))
    ) OR EXISTS (
        SELECT 1
        FROM dbo.FiscalAttempt AS a WITH (HOLDLOCK)
        INNER JOIN dbo.FiscalAttemptRevision AS r WITH (HOLDLOCK) ON r.AttemptId = a.AttemptId
        WHERE a.DocumentKind = 1 AND a.DocumentId = @InvoiceId AND r.State = N'Signed'
    )
        RAISERROR(N'Other fiscal activity or a prior signature requires separate reconciliation.', 16, 1);

    DECLARE @LastDispatchUtc datetime2(7);
    SELECT @LastDispatchUtc = MAX(RecordedUtc)
    FROM dbo.FiscalAttemptRevision WITH (HOLDLOCK)
    WHERE AttemptId = @AttemptId AND State = N'Signing';
    IF @LastDispatchUtc IS NULL
        RAISERROR(N'The original signing dispatch revision is missing.', 16, 1);

    IF @Apply = 1
    BEGIN
        DECLARE @NowUtc datetime2(7) = SYSUTCDATETIME();
        IF @ExpectedAttemptId IS NULL OR @ExpectedAttemptId <> @AttemptId
            OR @ExpectedRevision IS NULL OR @ExpectedRevision <> @Revision
            OR @ExpectedPaymentType IS NULL OR @ExpectedPaymentType <> @PaymentType
            RAISERROR(N'Copy the attempt ID, revision and host payment type from a current preview.', 16, 1);

        IF NULLIF(LTRIM(RTRIM(@SamtecEvidence)), N'') IS NULL
            RAISERROR(N'Enter the Samtec evidence reference or describe how you verified the invoice was unsigned.', 16, 1);
        IF NULLIF(LTRIM(RTRIM(@PosEvidence)), N'') IS NULL
            RAISERROR(N'Enter the POS evidence reference or describe how you verified there was no charge.', 16, 1);
        IF (@SamtecCheckedUtc IS NULL OR @PosCheckedUtc IS NULL)
            AND ISNULL(@AttestBothOutcomesAfterDispatch, 0) <> 1
            RAISERROR(N'Enter both lookup times or attest that you verified both outcomes after the last dispatch.', 16, 1);
        IF @SamtecCheckedUtc < @LastDispatchUtc
            RAISERROR(N'The Samtec lookup time precedes the last signing dispatch. Confirm the outcome again.', 16, 1);
        IF @PosCheckedUtc < @LastDispatchUtc
            RAISERROR(N'The POS lookup time precedes the last signing dispatch. Confirm the outcome again.', 16, 1);
        IF @SamtecCheckedUtc > @NowUtc OR @PosCheckedUtc > @NowUtc
            RAISERROR(N'A lookup time is later than the database UTC clock. Check the timezone conversion and server clock.', 16, 1);
        IF @NowUtc < @RecordedUtc
            RAISERROR(N'The database UTC clock precedes the current fiscal revision. Check the server clock.', 16, 1);

        -- Store operator evidence as XML text in the Response string field expected by the signing store.
        -- A missing lookup time remains absent. RecordedUtc timestamps this operator entry.
        DECLARE @EvidenceXml xml;
        SELECT @EvidenceXml = (
            SELECT @InvoiceId AS [@InvoiceUID], @AttemptId AS [@AttemptId], @Revision AS [@PriorRevision],
                @RequestHash AS [@RequestSha256], ORIGINAL_LOGIN() AS [@RecordedBy],
                @NowUtc AS [@RecordedUtc], @LastDispatchUtc AS [@LastDispatchUtc],
                CASE WHEN @SamtecCheckedUtc IS NULL OR @PosCheckedUtc IS NULL
                    THEN N'OperatorAttestation' ELSE N'EvidenceWithLookupTimes' END AS [@EvidenceKind],
                @TerminalId AS [POS/@TerminalId], @Amount AS [POS/@AmountEUR],
                @PosCheckedUtc AS [POS/@CheckedUtc], N'NoCharge' AS [POS/@Result], @PosEvidence AS [POS/Reference],
                @SamtecCheckedUtc AS [Samtec/@CheckedUtc], N'NotSigned' AS [Samtec/@Result],
                @SamtecEvidence AS [Samtec/Reference], @PaymentType AS [CorrectedHostPaymentType]
            FOR XML PATH('ManualSamtecReconciliation'), TYPE
        );
        DECLARE @Response nvarchar(max) = CONVERT(nvarchar(max), @EvidenceXml);
        SET @Response = REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(
            @Response, N'\', N'\\'), N'"', N'\"'), NCHAR(13), N'\r'), NCHAR(10), N'\n'), NCHAR(9), N'\t');
        DECLARE @NewOutcome nvarchar(max) = N'{"Signature":null,"QrCode":null,"ExternalReference":null,"Response":"' +
            @Response + N'","ResultDiagnostic":"Operator evidence confirms Samtec did not sign and POS did not charge.","Diagnostic":null}';

        UPDATE dbo.FiscalDocumentLease
        SET FencingToken = FencingToken + 1
        WHERE DocumentKind = 1 AND DocumentId = @InvoiceId;
        IF @@ROWCOUNT <> 1
            RAISERROR(N'The fiscal document lease is missing.', 16, 1);

        DECLARE @Fence bigint;
        SELECT @Fence = FencingToken FROM dbo.FiscalDocumentLease WHERE DocumentKind = 1 AND DocumentId = @InvoiceId;
        INSERT dbo.FiscalAttemptRevision (AttemptId, Revision, State, RecordedUtc, SnapshotJson, FencingToken)
        VALUES (@AttemptId, @Revision + 1, N'Rejected', @NowUtc, @NewOutcome, @Fence);

        UPDATE dbo.FiscalAttempt
        SET CurrentRevision = @Revision + 1, BlocksNewAttempt = 0
        WHERE AttemptId = @AttemptId AND CurrentRevision = @Revision AND BlocksNewAttempt = 1;
        IF @@ROWCOUNT <> 1
            RAISERROR(N'The signing attempt changed during reconciliation.', 16, 1);
    END;

    COMMIT TRANSACTION;
    SELECT CASE WHEN @Apply = 1 THEN N'Applied' ELSE N'Preview' END AS Result,
        DB_NAME() AS DatabaseName, @InvoiceNumber AS InvoiceNumber, @InvoiceId AS InvoiceId,
        @AttemptId AS AttemptId, @Revision + CONVERT(int, @Apply) AS CurrentRevision,
        CASE WHEN @Apply = 1 THEN N'Rejected' ELSE @State END AS SigningState,
        @PaymentType AS HostPaymentType,
        CASE @PaymentType WHEN 0 THEN N'Credit' WHEN 1 THEN N'Cash' WHEN 3 THEN N'Fleet card' WHEN 4 THEN N'IRIS' END AS PaymentMethod,
        @LastDispatchUtc AS LastDispatchUtc, @RequestHash AS RequestSha256;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    DECLARE @Error nvarchar(2048) = ERROR_MESSAGE();
    RAISERROR(N'%s', 16, 1, @Error);
END CATCH;
