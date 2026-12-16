-- Invoice 3820, Ilyda, MARK 400016240917830. Select the affected station database in SSMS.
-- Preview first. Set @Apply to 1 only when the preview reports Ready to repair.
-- For printing, use the matching application fix even when the URL is already present.
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply bit = 0;
DECLARE @InvoiceId uniqueidentifier = '9B17F537-1E73-4A24-A850-FD71011EEBC2';
DECLARE @Mark bigint = 400016240917830;
DECLARE @ProviderUrl nvarchar(255) = N'https://vs.gr/iv/invoice/download/uhhs_1/uhhs_1~k1~4e93f4edbd8b61230d0d7d885c98a8f55d4fb559~OQwj4fKVQKwTGLmQuh8LKrwpf61GLd-c9ngUcZAPO98';

IF @@TRANCOUNT <> 0 OR DB_ID() <= 4
BEGIN
    RAISERROR('Select the station database and run outside an existing transaction.', 16, 1);
    RETURN;
END;

BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @Resource nvarchar(255) = N'ASFuelControl.FiscalDocument:1:' + LOWER(REPLACE(CONVERT(nvarchar(36), @InvoiceId), '-', ''));
    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive',
        @LockOwner = 'Transaction', @LockTimeout = 5000, @DbPrincipal = 'public';
    IF @LockResult < 0 RAISERROR('Invoice is busy. Retry after processing completes.', 16, 1);

    IF NOT EXISTS (SELECT 1 FROM dbo.Invoice WITH (UPDLOCK,HOLDLOCK) WHERE InvoiceId = @InvoiceId AND Number = 3820)
        RAISERROR('Invoice ID and number do not match in this database.', 16, 1);

    DECLARE @Scope nvarchar(1024), @State nvarchar(32), @Operation varchar(24);
    SELECT TOP (1) @Scope = a.Scope, @State = r.State, @Operation = a.Operation
    FROM dbo.FiscalAttempt AS a
    JOIN dbo.FiscalAttemptRevision AS r ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
    WHERE a.DocumentKind = 1 AND a.DocumentId = @InvoiceId AND a.Family = 'Submission'
    ORDER BY a.AttemptSequence DESC;
    IF @State IS NULL OR @State <> 'Accepted' OR @Operation <> 'Issue' OR @Scope NOT LIKE N'Ilyda.Direct|%'
        RAISERROR('No current accepted Ilyda invoice submission for this ID. Nothing to repair in this database.', 16, 1);

    DECLARE @Existing nvarchar(max), @SavedMark bigint;
    SELECT @Existing = ProviderUrl, @SavedMark = Mark FROM dbo.MyDataInvoice WITH (UPDLOCK,HOLDLOCK) WHERE InvoiceId = @InvoiceId;
    IF @@ROWCOUNT <> 1 OR @SavedMark IS NULL OR @SavedMark <> @Mark
        RAISERROR('Expected exactly one myDATA row for this InvoiceId and MARK. Verify the station and invoice.', 16, 1);

    DECLARE @Status nvarchar(128);
    IF CONVERT(varbinary(max), @Existing) = CONVERT(varbinary(max), @ProviderUrl)
        SET @Status = N'URL already correct. Use the print fix.';
    ELSE
    BEGIN
        -- Allow the literal clipboard escaping of this exact URL as well as a blank value.
        IF NULLIF(LTRIM(RTRIM(@Existing)), N'') IS NOT NULL AND
            CONVERT(varbinary(max), REPLACE(REPLACE(LTRIM(RTRIM(@Existing)), N'\:', N':'), N'\~', N'~')) <> CONVERT(varbinary(max), @ProviderUrl)
            RAISERROR('A different provider URL is present. It was preserved for review.', 16, 1);
        SET @Status = N'Ready to repair';
        IF @Apply = 1
        BEGIN
            UPDATE dbo.MyDataInvoice SET ProviderUrl = @ProviderUrl WHERE InvoiceId = @InvoiceId AND Mark = @Mark;
            IF @@ROWCOUNT <> 1 RAISERROR('Unexpected row count. Repair rolled back.', 16, 1);
            SET @Status = N'Provider URL repaired. Use the print fix.';
        END;
    END;
    COMMIT TRANSACTION;
    SELECT DB_NAME() AS StationDatabase, @InvoiceId AS InvoiceId, @Mark AS Mark, @Status AS Result;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    DECLARE @Message nvarchar(2048) = ERROR_MESSAGE();
    RAISERROR('%s', 16, 1, @Message);
END CATCH;
