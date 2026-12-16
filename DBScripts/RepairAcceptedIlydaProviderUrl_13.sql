-- SQL Server 2016+. Run in SSMS in the affected station database.
-- Preview first. If the identity and proposed Ilyda URL are correct, set @Apply to 1.
-- On apply the current submission advances by one Accepted revision. The original
-- response remains in the previous revision. No invoice or POS request is sent.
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
DECLARE @InvoiceId uniqueidentifier = '5BCF6EE5-DED6-48C2-9C22-43475DFE5FB8';
DECLARE @ExpectedMark bigint = 400016240917830;
-- Ilyda production provider address for this invoice. The QR field holds its document link.
DECLARE @ProviderUrl nvarchar(40) = N'https://vs.gr';

IF @@TRANCOUNT <> 0 OR DB_ID() <= 4
BEGIN
    RAISERROR('Select the station database and run outside an existing transaction.', 16, 1);
    RETURN;
END;

BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @Resource nvarchar(255) = N'ASFuelControl.FiscalDocument:1:' + LOWER(REPLACE(CONVERT(nvarchar(36), @InvoiceId), '-', ''));
    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock @Resource=@Resource, @LockMode='Exclusive',
        @LockOwner='Transaction', @LockTimeout=5000, @DbPrincipal='public';
    IF @LockResult < 0 RAISERROR('The invoice is busy. Retry when processing finishes.',16,1);
    IF NOT EXISTS (SELECT 1 FROM dbo.Invoice WHERE InvoiceId=@InvoiceId AND Number=13)
        RAISERROR('Invoice 13 with the supplied GUID was not found in this database.',16,1);

    DECLARE @Attempt uniqueidentifier, @Revision bigint, @State nvarchar(32), @Scope nvarchar(1024),
        @Operation varchar(24), @Blocks bit, @Snapshot nvarchar(max), @Response nvarchar(max);
    SELECT TOP (1) @Attempt=a.AttemptId, @Revision=a.CurrentRevision, @Blocks=a.BlocksNewAttempt,
        @Operation=a.Operation, @Scope=a.Scope, @State=r.State, @Snapshot=r.SnapshotJson
    FROM dbo.FiscalAttempt a WITH (UPDLOCK,HOLDLOCK)
    JOIN dbo.FiscalAttemptRevision r ON r.AttemptId=a.AttemptId AND r.Revision=a.CurrentRevision
    WHERE a.DocumentKind=1 AND a.DocumentId=@InvoiceId AND a.Family='Submission'
    ORDER BY a.AttemptSequence DESC;
    IF @Attempt IS NULL OR @State<>'Accepted' OR @Blocks<>1 OR @Operation<>'Issue' OR @Scope NOT LIKE N'Ilyda.Direct|%'
        RAISERROR('The latest submission for invoice 13 is not an accepted Ilyda issue.',16,1);
    IF ISNULL(ISJSON(@Snapshot),0)<>1 OR ISNULL(JSON_VALUE(@Snapshot,'$.State'),'')<>'Accepted'
       OR LOWER(ISNULL(JSON_VALUE(@Snapshot,'$.InvoiceId'),''))<>LOWER(CONVERT(nvarchar(36),@InvoiceId))
       OR LOWER(ISNULL(JSON_VALUE(@Snapshot,'$.AttemptId'),''))<>LOWER(CONVERT(nvarchar(36),@Attempt))
        RAISERROR('The saved submission identity does not match the invoice and attempt.',16,1);

    -- ResponseJson is an escaped JSON string, often longer than JSON_VALUE's
    -- 4,000-character limit. Use tempdb's parser for older station compatibility levels.
    DECLARE @ReadBody nvarchar(max) = N'SELECT @body = ResponseJson FROM OPENJSON(@doc)
        WITH (ResponseJson nvarchar(max) ''$.ResponseJson'');';
    EXEC tempdb.sys.sp_executesql @ReadBody, N'@doc nvarchar(max), @body nvarchar(max) OUTPUT',
        @doc=@Snapshot, @body=@Response OUTPUT;
    IF ISNULL(ISJSON(@Response),0)<>1 OR ISNULL(JSON_VALUE(@Response,'$.invoiceMarking.mark'),'')<>CONVERT(nvarchar(20),@ExpectedMark)
        RAISERROR('The accepted response does not contain the expected MARK.',16,1);
    DECLARE @Uid nvarchar(4000)=JSON_VALUE(@Response,'$.invoiceMarking.invoiceIdentifier'),
        @ProviderId nvarchar(4000)=JSON_VALUE(@Response,'$.invoiceMarking.invoiceId'),
        @Existing nvarchar(max),
        @Qr nvarchar(4000)=JSON_VALUE(@Response,'$.invoiceMarking.qrCode');
    IF NULLIF(@Uid,'') IS NULL OR NULLIF(@ProviderId,'') IS NULL OR NULLIF(JSON_VALUE(@Response,'$.invoiceMarking.verificationHash'),'') IS NULL
        RAISERROR('Other Ilyda acceptance or print evidence is missing. Inspect the response before repair.',16,1);
    DECLARE @TestMode nvarchar(10)=JSON_VALUE(@Snapshot,'$.TestMode');
    IF ISNULL(@TestMode,'')<>'false' RAISERROR('This repair is for the production Ilyda invoice only.',16,1);
    DECLARE @UrlFields int, @UrlType int;
    EXEC tempdb.sys.sp_executesql N'SELECT @n=COUNT(*), @t=MAX(type), @v=MAX(value)
        FROM OPENJSON(@body,''$.invoiceMarking'') WHERE [key]=N''providerUrl'';',
        N'@body nvarchar(max),@n int OUTPUT,@t int OUTPUT,@v nvarchar(max) OUTPUT',
        @body=@Response,@n=@UrlFields OUTPUT,@t=@UrlType OUTPUT,@v=@Existing OUTPUT;
    IF @UrlFields>1 OR (@UrlFields=1 AND @UrlType NOT IN (0,1))
        RAISERROR('Unexpected providerUrl structure. Review the saved response.',16,1);
    DECLARE @Status nvarchar(200);
    IF CONVERT(varbinary(max),@Existing)=CONVERT(varbinary(max),@ProviderUrl)
        SET @Status=N'Provider URL already correct.';
    ELSE
    BEGIN
        DECLARE @RowMark bigint, @RowUid nvarchar(255);
        SELECT @RowMark=Mark,@RowUid=Uid
        FROM dbo.MyDataInvoice WITH (UPDLOCK,HOLDLOCK) WHERE InvoiceId=@InvoiceId;
        DECLARE @Rows int=@@ROWCOUNT;
        IF @Rows>1 OR (@Rows=1 AND (ISNULL(@RowMark,0)<>@ExpectedMark OR
            (NULLIF(@RowUid,'') IS NOT NULL AND @RowUid<>@Uid AND @RowUid<>@ProviderId)))
            RAISERROR('Conflicting myDATA records or fiscal identity. Nothing was changed.',16,1);

        IF NULLIF(LTRIM(RTRIM(@Existing)),N'') IS NOT NULL AND
            @Existing<>@ProviderUrl+N'/' AND @Existing NOT LIKE @ProviderUrl+N'/iv/invoice/download/_%'
            RAISERROR('Unexpected existing providerUrl. Inspect the saved response before changing it.',16,1);
        SET @Status=N'Ready to repair';
        IF @Apply=1
        BEGIN
            DECLARE @FixedBody nvarchar(max)=JSON_MODIFY(@Response,'$.invoiceMarking.providerUrl',@ProviderUrl);
            -- Materialize a scalar string before nesting it so ResponseJson
            -- retains the serialized string shape expected by the installed app.
            DECLARE @NewSnapshot nvarchar(max)=JSON_MODIFY(@Snapshot,'strict $.ResponseJson',CONVERT(nvarchar(max),@FixedBody));
            DECLARE @CheckBody nvarchar(max);
            EXEC tempdb.sys.sp_executesql @ReadBody, N'@doc nvarchar(max), @body nvarchar(max) OUTPUT',
                @doc=@NewSnapshot, @body=@CheckBody OUTPUT;
            IF @CheckBody IS NULL OR CONVERT(varbinary(max),@CheckBody)<>CONVERT(varbinary(max),@FixedBody) OR
                ISNULL(JSON_VALUE(@CheckBody,'$.invoiceMarking.providerUrl'),N'')<>@ProviderUrl
                RAISERROR('The new response failed its round-trip validation.',16,1);

            DECLARE @Fence bigint;
            UPDATE dbo.FiscalDocumentLease SET FencingToken=FencingToken+1 WHERE DocumentKind=1 AND DocumentId=@InvoiceId;
            IF @@ROWCOUNT<>1 RAISERROR('Fiscal lease not found.',16,1);
            SELECT @Fence=FencingToken FROM dbo.FiscalDocumentLease WHERE DocumentKind=1 AND DocumentId=@InvoiceId;
            INSERT dbo.FiscalAttemptRevision(AttemptId,Revision,State,RecordedUtc,SnapshotJson,FencingToken)
                VALUES(@Attempt,@Revision+1,'Accepted',SYSUTCDATETIME(),@NewSnapshot,@Fence);
            UPDATE dbo.FiscalAttempt SET CurrentRevision=@Revision+1
                WHERE AttemptId=@Attempt AND CurrentRevision=@Revision AND BlocksNewAttempt=1;
            IF @@ROWCOUNT<>1 RAISERROR('Concurrent submission change. Repair rolled back.',16,1);
            SET @Revision=@Revision+1;
            SET @Status=N'Repaired. Reopen invoice 13 and select Print.';
        END;
    END;
    COMMIT TRANSACTION;
    SELECT DB_NAME() AS StationDatabase, @InvoiceId AS InvoiceId, @ExpectedMark AS Mark,
           @Attempt AS AttemptId, @Revision AS CurrentRevision, @Existing AS PreviousProviderUrl,
           @ProviderUrl AS ProposedProviderUrl, @Qr AS SavedQrCode, @Status AS Result;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    DECLARE @Message nvarchar(2048)=ERROR_MESSAGE();
    RAISERROR('%s',16,1,@Message);
END CATCH;
