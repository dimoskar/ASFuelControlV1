/*
    Restore one historical ΑΠΛ.Θ. provider invoice. SQL Server 2019+,
    including station databases at compatibility level 100. Run the entire batch
    in SSMS. JSON parsing that requires level 130 runs in tempdb; all writes and
    invoice locks stay in the station database. No compatibility changes needed.
    To check the server and database, run separately:
    SELECT SERVERPROPERTY('ProductVersion'), compatibility_level
    FROM sys.databases WHERE database_id = DB_ID();

    1. Set @ExpectedDatabase. If @InvoiceId is NULL, the batch only lists
       ΑΠΛ.Θ. candidates. Copy the exact InvoiceId of the intended original.
    2. Supply the original provider request and the reviewed InvoiceWorkflowSnapshot
       as unmodified JSON text (escape apostrophes as doubled apostrophes in SQL).
       Supply their SHA-256 hashes from the original UTF-8 files (Get-FileHash).
       The workflow snapshot must come from a
       backup or a reviewed reconstruction of the original host and print data.
       The provider request alone cannot recover the host snapshot or print data.
    3. Supply the retained accepted provider response JSON and the independently
       verified provider identity, date, issuer/branch, account, environment,
       MARK and UID. Confirm the original remains active (not cancelled or
       credited) in that destination. Record the evidence reference, review time
       and original issue attempt time in UTC. Do not enter credentials or tokens.
       iTimologia also requires the original issue endpoint from the request log.
    4. Review the result with @Apply = 0. Set @Apply = 1 for that invoice only
       after reviewing the evidence. Then rescan in the heating correction tool.

    No provider calls, invoice changes, printing or resubmission. Preview rolls
    back. The script checks the historical inputs; it cannot verify a portal
    record itself. Keep all evidence and any populated copy of this script private.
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
DECLARE @InvoiceId uniqueidentifier = NULL;
DECLARE @Request nvarchar(max) = NULL;
DECLARE @Workflow nvarchar(max) = NULL;
DECLARE @ExpectedRequestSha256 varchar(64) = NULL;
DECLARE @ExpectedWorkflowSha256 varchar(64) = NULL;
DECLARE @Response nvarchar(max) = NULL;
DECLARE @VerifiedProvider nvarchar(32) = NULL;     -- iTimologia or Ilyda.Direct
DECLARE @VerifiedAccount nvarchar(200) = NULL;
DECLARE @VerifiedTestMode bit = NULL;
DECLARE @VerifiedVat nvarchar(9) = NULL;
DECLARE @VerifiedBranch int = NULL;
DECLARE @VerifiedSeries nvarchar(50) = NULL;      -- exact provider series; usually '0' if unspecified locally
DECLARE @VerifiedNumber int = NULL;
DECLARE @VerifiedIssueDate date = NULL;
DECLARE @VerifiedInvoiceType nvarchar(10) = NULL;
DECLARE @VerifiedMark bigint = NULL;
DECLARE @VerifiedUid nvarchar(128) = NULL;
DECLARE @EvidenceReference nvarchar(300) = NULL;  -- secure export/archive reference
DECLARE @VerifiedUtc datetime2(7) = NULL;
DECLARE @StartedUtc datetime2(7) = NULL;
DECLARE @OriginalEndpoint nvarchar(400) = NULL;

IF @@TRANCOUNT <> 0
    THROW 50000, 'Run outside any existing transaction.', 1;

IF DB_ID() <= 4 OR NULLIF(@ExpectedDatabase, N'') IS NULL OR DB_NAME() <> @ExpectedDatabase
    THROW 50000, 'Select the station database and set @ExpectedDatabase.', 1;

IF @InvoiceId IS NULL AND @Apply = 0
BEGIN
    SELECT i.InvoiceId, t.Abbreviation, i.Series, i.Number, i.TransactionDate,
           i.TotalAmount, i.SupplyNumber,
           CONVERT(bit, CASE WHEN w.InvoiceId IS NULL THEN 0 ELSE 1 END) AS HasWorkflow
    FROM dbo.Invoice AS i
    JOIN dbo.InvoiceType AS t ON t.InvoiceTypeId = i.InvoiceTypeId
    LEFT JOIN dbo.FiscalInvoiceWorkflow AS w ON w.InvoiceId = i.InvoiceId
    WHERE t.Abbreviation IN (N'ΑΠΛ.Θ.', N'ΑΠΛ.Θ')
    ORDER BY i.TransactionDate, i.Number;
    RETURN;
END;

IF (SELECT compatibility_level FROM sys.databases WHERE database_id = DB_ID(N'tempdb')) < 130
    THROW 50000, 'The SQL Server 2019+ instance must provide JSON parsing in tempdb at compatibility level 130 or later.', 1;

DECLARE @NowUtc datetime2(7) = SYSUTCDATETIME();
IF @InvoiceId IS NULL OR ISNULL(ISJSON(@Request), 0) <> 1
   OR ISNULL(ISJSON(@Workflow), 0) <> 1 OR ISNULL(ISJSON(@Response), 0) <> 1
   OR @VerifiedProvider IS NULL OR @VerifiedProvider COLLATE Latin1_General_100_BIN2 NOT IN (N'iTimologia', N'Ilyda.Direct')
   OR NULLIF(LTRIM(RTRIM(@VerifiedAccount)), N'') IS NULL OR @VerifiedTestMode IS NULL
   OR ISNULL(LEN(@VerifiedVat), 0) <> 9 OR @VerifiedVat COLLATE Latin1_General_100_BIN2 LIKE N'%[^0-9]%'
   OR ISNULL(@VerifiedBranch, -1) < 0 OR @VerifiedSeries IS NULL OR ISNULL(@VerifiedNumber, 0) <= 0
   OR @VerifiedIssueDate IS NULL OR NULLIF(@VerifiedInvoiceType, N'') IS NULL
   OR ISNULL(@VerifiedMark, 0) <= 0 OR NULLIF(LTRIM(RTRIM(@VerifiedUid)), N'') IS NULL
   OR NULLIF(LTRIM(RTRIM(@EvidenceReference)), N'') IS NULL OR @VerifiedUtc IS NULL
   OR @StartedUtc IS NULL OR @StartedUtc > @VerifiedUtc OR @VerifiedUtc > @NowUtc
    THROW 50000, 'Supply the exact invoice, historical payloads and verified provider evidence.', 1;

DECLARE @RequestBytes varbinary(max) = CONVERT(varbinary(max), CONVERT(varchar(max), @Request COLLATE Latin1_General_100_BIN2_UTF8));
DECLARE @WorkflowBytes varbinary(max) = CONVERT(varbinary(max), CONVERT(varchar(max), @Workflow COLLATE Latin1_General_100_BIN2_UTF8));
DECLARE @RequestHash char(64) = LOWER(CONVERT(char(64), HASHBYTES('SHA2_256', @RequestBytes), 2));
DECLARE @WorkflowHash char(64) = LOWER(CONVERT(char(64), HASHBYTES('SHA2_256', @WorkflowBytes), 2));
IF ISNULL(LOWER(@ExpectedRequestSha256), '') <> @RequestHash OR ISNULL(LOWER(@ExpectedWorkflowSha256), '') <> @WorkflowHash
    THROW 50000, 'The supplied JSON does not match the SHA-256 fingerprints of the original UTF-8 files.', 1;

DECLARE @Route nvarchar(max) = JSON_QUERY(@Workflow, '$.Provider');
DECLARE @Invoice nvarchar(max) = JSON_QUERY(@Workflow, '$.Invoice.Invoice');
DECLARE @JsonFields TABLE (Section varchar(24), JsonValue nvarchar(max));
-- OPENJSON resolves in tempdb, even when the station database is level 100.
-- Parameters are passed untouched; the JSON is data, never executable SQL.
INSERT @JsonFields (Section, JsonValue)
EXEC tempdb.sys.sp_executesql N'
    SELECT ''PrintContent'', [value] FROM OPENJSON(@workflow) WHERE [key] = ''PrintContent'' AND [type] = 1
    UNION ALL SELECT ''RelatedSale'', [value] FROM OPENJSON(@workflow, ''$.Invoice.Parents'')
    UNION ALL SELECT ''RelatedSale'', [value] FROM OPENJSON(@workflow, ''$.Invoice.SaleCorrelations'')
    UNION ALL SELECT ''RelatedSale'', [value] FROM OPENJSON(@request, ''$.invoice_header.correlated_invoices'')
    UNION ALL SELECT ''RelatedSale'', [value] FROM OPENJSON(@request, ''$.precedingInvoices'')
    UNION ALL SELECT ''IlydaAttachment'', ReferenceData FROM OPENJSON(@request, ''$.additionalSupportDocs'')
        WITH (Description nvarchar(100) ''$.description'', ReferenceData nvarchar(max) ''$.reference'')
        WHERE Description = N''##InvoicesDoc##''
    UNION ALL SELECT ''IlydaUnaccepted'', Code FROM OPENJSON(@response, ''$.errors'')
        WITH (Fatal nvarchar(10) ''$.fatal'', Code nvarchar(10) ''$.code'')
        WHERE Fatal = N''true'' OR Code IN (N''MQ001'', N''MQ002'')
    UNION ALL SELECT ''HeatingLine'', NULL FROM OPENJSON(@workflow, ''$.Invoice.Invoice.InvoiceLines'')
        WITH (FuelCode int ''$.OfficialFuelCode'', ItemFuelCode int ''$.SalesItem.OfficialFuelCode'')
        WHERE COALESCE(FuelCode, ItemFuelCode) IN (30, 31);',
    N'@workflow nvarchar(max), @request nvarchar(max), @response nvarchar(max)', @Workflow, @Request, @Response;

DECLARE @PrintContent nvarchar(max);
SELECT @PrintContent = JsonValue FROM @JsonFields WHERE Section = 'PrintContent';
DECLARE @InvoiceIdText nvarchar(36) = LOWER(CONVERT(nvarchar(36), @InvoiceId));
DECLARE @LocalExternalId nvarchar(32) = REPLACE(@InvoiceIdText, N'-', N'');
DECLARE @SnapshotSeries nvarchar(50) = COALESCE(NULLIF(LTRIM(RTRIM(JSON_VALUE(@Invoice, '$.Series'))), N''),
    NULLIF(LTRIM(RTRIM(JSON_VALUE(@Invoice, '$.InvoiceSeries.Series'))), N''), N'0');

IF ISNULL(TRY_CAST(JSON_VALUE(@Workflow, '$.Version') AS int), 0) NOT IN (1, 2)
   OR ISNULL(JSON_VALUE(@Workflow, '$.InvoiceId'), N'') <> @InvoiceIdText
   OR ISNULL(JSON_VALUE(@Invoice, '$.InvoiceId'), N'') <> @InvoiceIdText
   OR ISNULL(JSON_VALUE(@Workflow, '$.LocalOnly'), N'') <> N'false'
   OR JSON_QUERY(@Workflow, '$.Signing') IS NOT NULL OR JSON_QUERY(@Workflow, '$.Payment') IS NOT NULL
   OR JSON_VALUE(@Workflow, '$.MyDieselCouponCaseId') IS NOT NULL
   OR JSON_QUERY(@Workflow, '$.MyDieselScope') IS NOT NULL
   OR JSON_QUERY(@Workflow, '$.Invoice.Movement') IS NOT NULL OR JSON_QUERY(@Workflow, '$.Invoice.Delivery') IS NOT NULL
   OR EXISTS (SELECT 1 FROM @JsonFields WHERE Section = 'RelatedSale')
   OR ISNULL(JSON_VALUE(@Invoice, '$.InvoiceSeries.IsDeliveryNote'), N'') <> N'false'
   OR NULLIF(LTRIM(RTRIM(JSON_VALUE(@Workflow, '$.PrintDestination'))), N'') IS NULL
   OR NULLIF(LTRIM(RTRIM(JSON_VALUE(@Workflow, '$.PrintFormat'))), N'') IS NULL
   OR ISNULL(LEN(@PrintContent), 0) = 0
   OR DATALENGTH(@PrintContent) % 8 <> 0 OR @PrintContent COLLATE Latin1_General_100_BIN2 LIKE N'%[^A-Za-z0-9+/=]%'
   OR ISNULL(JSON_VALUE(@Route, '$.ProviderKey'), N'') COLLATE Latin1_General_100_BIN2 <> @VerifiedProvider
   OR ISNULL(JSON_VALUE(@Route, '$.Account'), N'') COLLATE Latin1_General_100_BIN2 <> @VerifiedAccount
   OR ISNULL(JSON_VALUE(@Route, '$.TestMode'), N'') <> CASE @VerifiedTestMode WHEN 1 THEN N'true' ELSE N'false' END
   OR ISNULL(JSON_VALUE(@Route, '$.IssuerVat'), N'') <> @VerifiedVat
   OR ISNULL(TRY_CAST(JSON_VALUE(@Route, '$.IssuerBranch') AS int), -1) <> @VerifiedBranch
   OR NULLIF(LTRIM(RTRIM(JSON_VALUE(@Route, '$.CredentialProfile'))), N'') IS NULL
   OR JSON_VALUE(@Route, '$.MyDataBaseUrl') IS NOT NULL
    THROW 50000, 'The workflow snapshot is incomplete or disagrees with the verified invoice and route.', 1;

DECLARE @EmptyXml xml = N'';
DECLARE @PrintBytes varbinary(max) = @EmptyXml.value('xs:base64Binary(sql:variable("@PrintContent"))', 'varbinary(max)');
IF ISNULL(DATALENGTH(@PrintBytes), 0) = 0
    THROW 50000, 'The saved print data is missing.', 1;

DECLARE @RequestVat nvarchar(100), @RequestBranch int, @RequestSeries nvarchar(100);
DECLARE @RequestAA nvarchar(50), @RequestDate date, @RequestType nvarchar(20);
DECLARE @Gross decimal(19,4), @Net decimal(19,4), @Vat decimal(19,4);
DECLARE @MarkText nvarchar(50), @Uid nvarchar(200), @ScopeJson nvarchar(max);

IF @VerifiedProvider = N'iTimologia'
BEGIN
    DECLARE @RequestExternalId nvarchar(100) = JSON_VALUE(@Request, '$.ext_system_id');
    DECLARE @ResponseExternalId nvarchar(100) = JSON_VALUE(@Response, '$.data.ext_system_id');
    IF @OriginalEndpoint IS NULL OR @OriginalEndpoint NOT LIKE N'https://%'
       OR @OriginalEndpoint LIKE N'%[?@#]%'
       OR (@RequestExternalId IS NOT NULL AND LOWER(REPLACE(@RequestExternalId, N'-', N'')) <> @LocalExternalId)
       OR (@ResponseExternalId IS NOT NULL AND LOWER(REPLACE(@ResponseExternalId, N'-', N'')) <> @LocalExternalId)
       OR COALESCE(NULLIF(JSON_VALUE(@Response, '$.data.cancelled_by_mark'), N''), N'0') <> N'0'
       OR JSON_VALUE(@Request, '$.invoice_header.special_invoice_category') IS NOT NULL
        THROW 50000, 'iTimologia endpoint, external ID, cancellation or original request is inconsistent.', 1;

    SELECT @RequestVat = JSON_VALUE(@Request, '$.issuer.vat_number'),
           @RequestBranch = TRY_CAST(JSON_VALUE(@Request, '$.issuer.branch') AS int),
           @RequestSeries = JSON_VALUE(@Request, '$.invoice_header.series'),
           @RequestAA = JSON_VALUE(@Request, '$.invoice_header.aa'),
           @RequestDate = TRY_CAST(LEFT(JSON_VALUE(@Request, '$.invoice_header.issue_date'), 10) AS date),
           @RequestType = JSON_VALUE(@Request, '$.invoice_header.invoice_type'),
           @Gross = TRY_CAST(JSON_VALUE(@Request, '$.invoice_summary.total_gross_value') AS decimal(19,4)),
           @Net = TRY_CAST(JSON_VALUE(@Request, '$.invoice_summary.total_net_value') AS decimal(19,4)),
           @Vat = TRY_CAST(JSON_VALUE(@Request, '$.invoice_summary.total_vat_amount') AS decimal(19,4)),
           @MarkText = JSON_VALUE(@Response, '$.data.mark'), @Uid = JSON_VALUE(@Response, '$.data.uid');
    SET @ScopeJson = (SELECT @VerifiedTestMode AS TestMode, @VerifiedVat AS IssuerVat,
                            @OriginalEndpoint AS Endpoint FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
END;
ELSE
BEGIN
    DECLARE @Attachment nvarchar(max), @AttachmentCount int;
    SELECT @Attachment = MAX(JsonValue), @AttachmentCount = COUNT(*)
    FROM @JsonFields WHERE Section = 'IlydaAttachment';

    IF @AttachmentCount <> 1 OR NULLIF(@Attachment, N'') IS NULL
       OR JSON_VALUE(@Request, '$.aadeData.aadeSpecialInvoiceCategory') IS NOT NULL
       OR NULLIF(LTRIM(RTRIM(JSON_VALUE(@Response, '$.invoiceMarking.verificationHash'))), N'') IS NULL
       OR COALESCE(NULLIF(JSON_VALUE(@Response, '$.invoiceMarking.cancellationMark'), N''), N'0') <> N'0'
       OR EXISTS (SELECT 1 FROM @JsonFields WHERE Section = 'IlydaUnaccepted')
        THROW 50000, 'Ilyda requires the original XML and a final accepted response with authentication evidence.', 1;

    DECLARE @XmlBytes varbinary(max) = @EmptyXml.value('xs:base64Binary(sql:variable("@Attachment"))', 'varbinary(max)');
    DECLARE @OriginalXml xml = TRY_CAST(@XmlBytes AS xml);
    IF @OriginalXml IS NULL OR @OriginalXml.value('count(/*:InvoicesDoc/*:invoice)', 'int') <> 1
       OR @OriginalXml.exist('//*:specialInvoiceCategory') = 1
       OR @OriginalXml.exist('//*:correlatedInvoices') = 1
        THROW 50000, 'The Ilyda attachment must contain one uncorrelated original without a special category.', 1;

    SELECT @RequestVat = @OriginalXml.value('(/*:InvoicesDoc/*:invoice/*:issuer/*:vatNumber/text())[1]', 'nvarchar(100)'),
           @RequestBranch = TRY_CAST(@OriginalXml.value('(/*:InvoicesDoc/*:invoice/*:issuer/*:branch/text())[1]', 'nvarchar(20)') AS int),
           @RequestSeries = @OriginalXml.value('(/*:InvoicesDoc/*:invoice/*:invoiceHeader/*:series/text())[1]', 'nvarchar(100)'),
           @RequestAA = @OriginalXml.value('(/*:InvoicesDoc/*:invoice/*:invoiceHeader/*:aa/text())[1]', 'nvarchar(50)'),
           @RequestDate = TRY_CAST(@OriginalXml.value('(/*:InvoicesDoc/*:invoice/*:invoiceHeader/*:issueDate/text())[1]', 'nvarchar(30)') AS date),
           @RequestType = @OriginalXml.value('(/*:InvoicesDoc/*:invoice/*:invoiceHeader/*:invoiceType/text())[1]', 'nvarchar(20)'),
           @Gross = TRY_CAST(JSON_VALUE(@Request, '$.docTotal.invoiceTotalAmountWithVat') AS decimal(19,4)),
           @Net = TRY_CAST(JSON_VALUE(@Request, '$.docTotal.invoiceTotalWithoutVat') AS decimal(19,4)),
           @Vat = TRY_CAST(JSON_VALUE(@Request, '$.docTotal.invoiceTotalVatAmount') AS decimal(19,4)),
           @MarkText = JSON_VALUE(@Response, '$.invoiceMarking.mark'), @Uid = JSON_VALUE(@Response, '$.invoiceMarking.invoiceIdentifier');

    DECLARE @IlydaInvoiceNumber nvarchar(300) = CONCAT(@VerifiedVat, N'|', CONVERT(char(10), @VerifiedIssueDate, 103),
        N'|', @VerifiedBranch, N'|', @VerifiedInvoiceType, N'|', @VerifiedSeries, N'|', @VerifiedNumber);
    DECLARE @ReturnedIlydaNumber nvarchar(300) = COALESCE(JSON_VALUE(@Response, '$.invoiceNumber'),
        JSON_VALUE(@Response, '$.invoiceMarking.invoiceNumber'));
    IF ISNULL(JSON_VALUE(@Request, '$.seller.sellerVatIdentifier'), N'') <> @VerifiedVat
       OR ISNULL(JSON_VALUE(@Request, '$.serialNumber'), N'') <> ISNULL(@RequestAA, N'')
       OR ISNULL(JSON_VALUE(@Request, '$.seriesNumber'), N'') COLLATE Latin1_General_100_BIN2 <> ISNULL(@RequestSeries, N'')
       OR ISNULL(JSON_VALUE(@Request, '$.invoiceNumber'), N'') COLLATE Latin1_General_100_BIN2 <> @IlydaInvoiceNumber
       OR (@ReturnedIlydaNumber IS NOT NULL AND @ReturnedIlydaNumber COLLATE Latin1_General_100_BIN2 <> @IlydaInvoiceNumber)
        THROW 50000, 'Ilyda request and embedded original identity disagree.', 1;

    SET @ScopeJson = (SELECT @VerifiedTestMode AS TestMode, @VerifiedVat AS IssuerVat
                      FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
END;

IF ISNULL(@RequestVat, N'') <> @VerifiedVat OR ISNULL(@RequestBranch, -1) <> @VerifiedBranch
   OR ISNULL(@RequestSeries, N'') COLLATE Latin1_General_100_BIN2 <> @VerifiedSeries
   OR ISNULL(@RequestAA, N'') <> CONVERT(nvarchar(20), @VerifiedNumber)
   OR @RequestDate IS NULL OR @RequestDate <> @VerifiedIssueDate
   OR ISNULL(@RequestType, N'') <> @VerifiedInvoiceType OR @RequestType NOT IN (N'1.1', N'1.4', N'1.6', N'11.1')
   OR ISNULL(@Gross, 0) <= 0 OR @Net IS NULL OR @Vat IS NULL OR @Net + @Vat <> @Gross
   OR ISNULL(@MarkText, N'') <> CONVERT(nvarchar(20), @VerifiedMark)
   OR ISNULL(@Uid, N'') COLLATE Latin1_General_100_BIN2 <> @VerifiedUid
   OR ISNULL(TRY_CAST(JSON_VALUE(@Invoice, '$.Number') AS int), 0) <> @VerifiedNumber
   OR TRY_CAST(LEFT(JSON_VALUE(@Invoice, '$.PrintedDateTime'), 10) AS date) IS NULL
   OR TRY_CAST(LEFT(JSON_VALUE(@Invoice, '$.PrintedDateTime'), 10) AS date) <> @VerifiedIssueDate
   OR @SnapshotSeries COLLATE Latin1_General_100_BIN2 <> @VerifiedSeries
   OR ISNULL(TRY_CAST(JSON_VALUE(@Invoice, '$.InvoiceSeries.InvoiceType.InvoiceTypeMode') AS int), -1) <> 0
   OR ISNULL(TRY_CAST(JSON_VALUE(@Invoice, '$.TotalAmount') AS decimal(19,4)), 0) <> @Gross
   OR TRY_CAST(JSON_VALUE(@Invoice, '$.VATAmount') AS decimal(19,4)) IS NULL
   OR TRY_CAST(JSON_VALUE(@Invoice, '$.VATAmount') AS decimal(19,4)) <> @Vat
   OR ISNULL(JSON_VALUE(@Workflow, '$.Invoice.Company.CompanyTaxId'), N'') <> @VerifiedVat
   OR ISNULL(TRY_CAST(COALESCE(NULLIF(JSON_VALUE(@Workflow, '$.Invoice.Company.CompanyBranch'), N''), N'0') AS int), -1) <> @VerifiedBranch
   OR NULLIF(LTRIM(RTRIM(JSON_VALUE(@Invoice, '$.SupplyCode'))), N'') IS NULL
   OR NOT EXISTS (SELECT 1 FROM @JsonFields WHERE Section = 'HeatingLine')
    THROW 50000, 'The original request, workflow snapshot and verified acceptance disagree or the sale is outside this import.', 1;

DECLARE @Scope nvarchar(1024) = @VerifiedProvider + N'|' + @ScopeJson;
DECLARE @Identity nvarchar(max) = (
    SELECT @VerifiedSeries AS Series, @RequestAA AS AA, CONVERT(char(10), @VerifiedIssueDate, 23) AS IssueDate,
           @VerifiedInvoiceType AS InvoiceType FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
DECLARE @RoutingContext nvarchar(max) = (
    SELECT 1 AS Version, JSON_QUERY(@Route) AS Route, JSON_QUERY(@Identity) AS [Identity]
    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);

BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @Resource nvarchar(255) = N'ASFuelControl.FiscalDocument:1:' + @LocalExternalId;
    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive',
        @LockOwner = 'Transaction', @LockTimeout = 5000;
    IF @LockResult < 0
        THROW 50000, 'The invoice is being processed. Try again after it finishes.', 1;

    IF NOT EXISTS (
        SELECT 1 FROM dbo.Invoice AS i WITH (UPDLOCK, HOLDLOCK)
        JOIN dbo.InvoiceType AS t ON t.InvoiceTypeId = i.InvoiceTypeId
        WHERE i.InvoiceId = @InvoiceId AND t.Abbreviation IN (N'ΑΠΛ.Θ.', N'ΑΠΛ.Θ') AND ISNULL(t.IsCancelation, 0) = 0
          AND CONVERT(date, i.TransactionDate) = @VerifiedIssueDate AND i.Number = @VerifiedNumber
          AND COALESCE(NULLIF(LTRIM(RTRIM(i.Series)), N''), N'0') COLLATE Latin1_General_100_BIN2 = @VerifiedSeries
          AND i.TotalAmount = @Gross AND i.VatAmount = @Vat
          AND i.SupplyNumber = JSON_VALUE(@Invoice, '$.SupplyCode')
    )
        THROW 50000, 'The station invoice does not match the reviewed original sale.', 1;

    IF EXISTS (SELECT 1 FROM dbo.InvoiceRelation WITH (UPDLOCK, HOLDLOCK)
               WHERE ParentInvoiceId = @InvoiceId OR ChildInvoiceId = @InvoiceId)
       OR EXISTS (SELECT 1 FROM dbo.MyDataInvoice WITH (UPDLOCK, HOLDLOCK)
                  WHERE (InvoiceId = @InvoiceId AND (ISNULL(CancelationMark, 0) <> 0
                         OR ISNULL(CanceledByMark, 0) <> 0 OR (Mark > 0 AND Mark <> @VerifiedMark)))
                     OR (Mark = @VerifiedMark AND (InvoiceId IS NULL OR InvoiceId <> @InvoiceId)))
       OR EXISTS (SELECT 1 FROM dbo.FiscalAttempt WITH (UPDLOCK, HOLDLOCK)
                  WHERE DocumentKind = 1 AND DocumentId = @InvoiceId
                    AND Family IN ('Cancellation', 'Payment', 'ProviderSession', 'Signing'))
        THROW 50000, 'Related invoices or conflicting fiscal history need reconciliation before import.', 1;

    DECLARE @HasWorkflow bit = 0;
    IF EXISTS (SELECT 1 FROM dbo.FiscalInvoiceWorkflow WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @InvoiceId)
    BEGIN
        IF NOT EXISTS (SELECT 1 FROM dbo.FiscalInvoiceWorkflow WHERE InvoiceId = @InvoiceId
                       AND PayloadSha256 = @WorkflowHash AND Payload = @WorkflowBytes)
            THROW 50000, 'An existing workflow differs from the reviewed snapshot.', 1;
        SET @HasWorkflow = 1;
    END;

    DECLARE @AttemptId uniqueidentifier, @HasAttempt bit = 0;
    DECLARE @AttemptCount int;
    SELECT @AttemptCount = COUNT(*) FROM dbo.FiscalAttempt WITH (UPDLOCK, HOLDLOCK)
    WHERE DocumentKind = 1 AND DocumentId = @InvoiceId AND Family = 'Submission';

    -- Read only from the verified station DB under the same transaction. The
    -- explicit names keep the app lock and writes in the station context.
    DECLARE @Station nvarchar(258) = QUOTENAME(DB_NAME());
    DECLARE @JournalSql nvarchar(max) = N'
        SELECT a.AttemptId, a.DocumentId FROM ' + @Station + N'.dbo.FiscalAttempt AS a WITH (UPDLOCK, HOLDLOCK)
        JOIN ' + @Station + N'.dbo.FiscalAttemptRevision AS r ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
        CROSS APPLY OPENJSON(CASE WHEN ISJSON(r.SnapshotJson) = 1 THEN r.SnapshotJson ELSE N''{}'' END)
            WITH (ResponseJson nvarchar(max), ResponseXml nvarchar(max), ReconciliationMark nvarchar(50),
                  RoutingContext nvarchar(max)) AS saved
        CROSS APPLY (SELECT CASE WHEN ISJSON(saved.ResponseJson) = 1 THEN saved.ResponseJson ELSE N''{}'' END,
                            CASE WHEN ISJSON(saved.RoutingContext) = 1 THEN saved.RoutingContext ELSE N''{}'' END,
                            TRY_CONVERT(xml, saved.ResponseXml)) AS evidence(ResponseBody, RouteContext, ResponseXml)
        CROSS APPLY (SELECT CASE WHEN JSON_VALUE(evidence.RouteContext, ''$.Route.IssuerVat'') = @vat
              AND JSON_VALUE(evidence.RouteContext, ''$.Route.IssuerBranch'') = @branch
              AND JSON_VALUE(evidence.RouteContext, ''$.Route.TestMode'') = @testMode
              AND JSON_VALUE(evidence.RouteContext, ''$.Identity.AA'') = @aa
              AND ISNULL(JSON_VALUE(evidence.RouteContext, ''$.Identity.Series''), N'''') COLLATE Latin1_General_100_BIN2 = @series
              AND LEFT(JSON_VALUE(evidence.RouteContext, ''$.Identity.IssueDate''), 10) = @issueDate
              AND JSON_VALUE(evidence.RouteContext, ''$.Identity.InvoiceType'') = @invoiceType
              THEN 1 ELSE 0 END) AS fiscalIdentity(Matches)
        WHERE a.DocumentKind = 1 AND a.Family = ''Submission'' AND (r.State = N''Accepted'' OR a.BlocksNewAttempt = 1)
          AND ((a.DocumentId = @invoiceId AND fiscalIdentity.Matches = 1
                AND a.Operation = ''Issue'' AND a.BlocksNewAttempt = 1 AND r.State = N''Accepted''
                AND a.PayloadFormat = N''json; charset=utf-8'' AND a.RequestSha256 = @requestHash AND a.RequestPayload = @requestBytes
                AND a.Scope LIKE @provider + N''|%''
                AND saved.ResponseJson COLLATE Latin1_General_100_BIN2 = @response
                AND JSON_VALUE(evidence.RouteContext, ''$.Version'') = N''1''
                AND JSON_VALUE(evidence.RouteContext, ''$.Route.ProviderKey'') COLLATE Latin1_General_100_BIN2 = @provider
                AND JSON_VALUE(evidence.RouteContext, ''$.Route.Account'') COLLATE Latin1_General_100_BIN2 = @account
                AND JSON_VALUE(evidence.RouteContext, ''$.Route.CredentialProfile'') COLLATE Latin1_General_100_BIN2 = @profile)
               OR (a.DocumentId <> @invoiceId AND (fiscalIdentity.Matches = 1 OR a.RequestSha256 = @requestHash
                   OR @mark IN (saved.ReconciliationMark, JSON_VALUE(evidence.ResponseBody, ''$.data.mark''),
                       JSON_VALUE(evidence.ResponseBody, ''$.invoiceMarking.mark''),
                       evidence.ResponseXml.value(''(//*:invoiceMark/text())[1]'', ''nvarchar(50)'')))));';

    DECLARE @JournalMatches TABLE (AttemptId uniqueidentifier, DocumentId uniqueidentifier);
    DECLARE @Profile nvarchar(4000) = JSON_VALUE(@Route, '$.CredentialProfile');
    DECLARE @BranchText nvarchar(20) = CONVERT(nvarchar(20), @VerifiedBranch);
    DECLARE @TestModeText nvarchar(5) = JSON_VALUE(@Route, '$.TestMode');
    DECLARE @IssueDateText char(10) = CONVERT(char(10), @VerifiedIssueDate, 23);
    INSERT @JournalMatches (AttemptId, DocumentId)
    EXEC tempdb.sys.sp_executesql @JournalSql, N'@invoiceId uniqueidentifier, @requestHash char(64),
        @requestBytes varbinary(max), @provider nvarchar(32), @response nvarchar(max), @account nvarchar(200),
        @profile nvarchar(4000), @mark nvarchar(50), @vat nvarchar(9), @branch nvarchar(20), @testMode nvarchar(5),
        @aa nvarchar(50), @series nvarchar(50), @issueDate char(10), @invoiceType nvarchar(10)',
        @InvoiceId, @RequestHash, @RequestBytes, @VerifiedProvider, @Response, @VerifiedAccount, @Profile,
        @MarkText, @VerifiedVat, @BranchText, @TestModeText, @RequestAA, @VerifiedSeries, @IssueDateText, @VerifiedInvoiceType;

    IF @AttemptCount > 0
    BEGIN
        SELECT @AttemptId = AttemptId FROM @JournalMatches WHERE DocumentId = @InvoiceId;
        IF @AttemptCount <> 1 OR @AttemptId IS NULL
            THROW 50000, 'Existing submission history differs from the verified acceptance. Reconcile it before import.', 1;
        SET @HasAttempt = 1;
    END;

    IF EXISTS (SELECT 1 FROM @JournalMatches WHERE DocumentId <> @InvoiceId)
        THROW 50000, 'Another invoice already claims the provider MARK or fiscal identity.', 1;

    IF @HasWorkflow = 1 AND @HasAttempt = 1 OR ISNULL(@Apply, 0) = 0
    BEGIN
        ROLLBACK TRANSACTION;
        SELECT CASE WHEN @HasWorkflow = 1 AND @HasAttempt = 1 THEN N'Already present' ELSE N'Ready for import' END AS Result,
               @InvoiceId AS InvoiceId, @VerifiedProvider AS Provider, @VerifiedTestMode AS TestMode,
               @VerifiedMark AS Mark, @HasWorkflow AS HasWorkflow, @HasAttempt AS HasAcceptedSubmission,
               @RequestHash AS RequestSha256, @WorkflowHash AS WorkflowSha256;
        RETURN;
    END;

    DECLARE @Fence bigint;
    UPDATE dbo.FiscalDocumentLease WITH (UPDLOCK, HOLDLOCK)
    SET FencingToken = FencingToken + 1 WHERE DocumentKind = 1 AND DocumentId = @InvoiceId;
    IF @@ROWCOUNT = 0
        INSERT dbo.FiscalDocumentLease (DocumentKind, DocumentId, FencingToken) VALUES (1, @InvoiceId, 1);
    SELECT @Fence = FencingToken FROM dbo.FiscalDocumentLease WHERE DocumentKind = 1 AND DocumentId = @InvoiceId;

    IF @HasWorkflow = 0
        INSERT dbo.FiscalInvoiceWorkflow (InvoiceId, Payload, PayloadSha256, CreatedUtc, FencingToken)
        VALUES (@InvoiceId, @WorkflowBytes, @WorkflowHash, @NowUtc, @Fence);

    IF @HasAttempt = 0
    BEGIN
        SET @AttemptId = NEWID();
        DECLARE @Audit nvarchar(max) = (
            SELECT @EvidenceReference AS EvidenceReference, ORIGINAL_LOGIN() AS ImportedBy,
                   CONVERT(varchar(33), @VerifiedUtc, 126) + 'Z' AS VerifiedUtc,
                   CONVERT(varchar(33), @NowUtc, 126) + 'Z' AS ImportedUtc,
                   @WorkflowHash AS WorkflowSha256, @RequestHash AS RequestSha256
            FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
        DECLARE @JournalSnapshot nvarchar(max) = (
            SELECT @RoutingContext AS RoutingContext, @AttemptId AS AttemptId, @InvoiceId AS InvoiceId,
                   @VerifiedTestMode AS TestMode, @VerifiedVat AS IssuerVat, @OriginalEndpoint AS Endpoint,
                   @Request AS RequestJson, @Response AS ResponseJson, N'Accepted' AS State,
                   @Uid AS InvoiceUid, @Uid AS ReconciliationUid, @MarkText AS ReconciliationMark,
                   CONVERT(varchar(33), @StartedUtc, 126) + 'Z' AS CreatedUtc,
                   JSON_QUERY(@Audit) AS LegacyAcceptanceImport
            FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);

        INSERT dbo.FiscalAttempt (AttemptId, DocumentKind, DocumentId, Family, Operation, Scope, PayloadFormat,
            RequestPayload, RequestSha256, CreatedUtc, CurrentRevision, BlocksNewAttempt, OriginalAttemptId)
        VALUES (@AttemptId, 1, @InvoiceId, 'Submission', 'Issue', @Scope, N'json; charset=utf-8', @RequestBytes,
            @RequestHash, @StartedUtc, 0, 1, NULL);
        INSERT dbo.FiscalAttemptRevision (AttemptId, Revision, State, RecordedUtc, SnapshotJson, FencingToken)
        VALUES (@AttemptId, 0, N'Accepted', @NowUtc, @JournalSnapshot, @Fence);
    END;

    COMMIT TRANSACTION;
    SELECT N'Imported' AS Result, @InvoiceId AS InvoiceId, @AttemptId AS AttemptId,
           @VerifiedMark AS Mark, @RequestHash AS RequestSha256, @WorkflowHash AS WorkflowSha256;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
