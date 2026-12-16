/* Λ 8 · allow one iTimologia lookup from the November 17 build.
   Select the station database, set @ExpectedDatabase, and preview with @Apply = 0.
   After verifying the preview, set @Apply = 1 and run again.
   Reopen Λ 8 and click the printer icon once. The saved Unknown attempt triggers
   a provider lookup. If the provider returns the existing invoice, printing can proceed.
   Compatible with SQL Server 2008 R2 and database compatibility level 100. */

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @ExpectedDatabase sysname = N'';
DECLARE @Apply bit = 0;
DECLARE @InvoiceId uniqueidentifier = 'c6c1f5be-2aca-4c6c-9970-287ce7db9b6a';
DECLARE @ExpectedAttemptId uniqueidentifier = 'fc63cbf7-3a9c-486f-af6b-1ad4c321c811';
DECLARE @Series nvarchar(10) = NCHAR(923);
DECLARE @RecoveryPrefix nvarchar(100) = N'"HostAutomaticRecovery":{"Version":1,"Count":';
DECLARE @RecoveryMarker nvarchar(120) = @RecoveryPrefix + N'2,"UpdatedUtc":"';
DECLARE @AuditMarker nvarchar(50) = N'"SqlManualRecoveryAllowance"';

IF @@TRANCOUNT <> 0
BEGIN
    RAISERROR(N'Run this script outside an existing transaction.', 16, 1);
    RETURN;
END;

IF DB_ID() <= 4 OR NULLIF(@ExpectedDatabase, N'') IS NULL OR DB_NAME() <> @ExpectedDatabase
BEGIN
    RAISERROR(N'Select the station database and set @ExpectedDatabase to its name.', 16, 1);
    RETURN;
END;

IF OBJECT_ID(N'dbo.Invoice', N'U') IS NULL OR OBJECT_ID(N'dbo.MyDataInvoice', N'U') IS NULL
    OR OBJECT_ID(N'dbo.FiscalDocumentLease', N'U') IS NULL
    OR OBJECT_ID(N'dbo.FiscalInvoiceWorkflow', N'U') IS NULL
    OR OBJECT_ID(N'dbo.FiscalAttempt', N'U') IS NULL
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

    EXEC @LockResult = sys.sp_getapplock
        @Resource = @Resource, @LockMode = 'Exclusive',
        @LockOwner = 'Transaction', @LockTimeout = 5000;
    IF @LockResult < 0
        RAISERROR(N'Another operation holds the invoice. Close the invoice window and retry.', 16, 1);

    IF NOT EXISTS (SELECT 1 FROM dbo.Invoice WITH (UPDLOCK, HOLDLOCK)
        WHERE InvoiceId = @InvoiceId AND Series = @Series AND Number = 8
          AND NULLIF(InvoiceSignature, N'') IS NULL AND NULLIF(QRCodeData, N'') IS NULL)
        OR EXISTS (SELECT 1 FROM dbo.MyDataInvoice WITH (UPDLOCK, HOLDLOCK)
            WHERE InvoiceId = @InvoiceId AND Mark > 0)
        RAISERROR(N'The invoice identity or fiscal evidence no longer matches the reported case.', 16, 1);

    DECLARE @Workflow varchar(max);
    SELECT @Workflow = CONVERT(varchar(max), Payload)
    FROM dbo.FiscalInvoiceWorkflow WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @InvoiceId;
    IF @Workflow IS NULL OR CHARINDEX('"ProviderKey":"iTimologia"', @Workflow) = 0
        OR CHARINDEX('"Payment":null', @Workflow) = 0 OR CHARINDEX('"Signing":null', @Workflow) = 0
        OR CHARINDEX('"LocalOnly":false', @Workflow) = 0
        OR EXISTS (SELECT 1 FROM dbo.FiscalAttempt WITH (UPDLOCK, HOLDLOCK)
            WHERE DocumentKind = 1 AND DocumentId = @InvoiceId AND Family <> 'Submission')
        RAISERROR(N'The saved invoice workflow is no longer a provider-only issuance.', 16, 1);

    DECLARE @AttemptId uniqueidentifier, @Revision bigint, @State nvarchar(32);
    DECLARE @Scope nvarchar(1024), @Operation varchar(24), @Blocking bit;
    DECLARE @Snapshot nvarchar(max), @RecordedUtc datetime2(7);
    SELECT TOP (1) @AttemptId = a.AttemptId, @Revision = a.CurrentRevision,
        @Scope = a.Scope, @Operation = a.Operation, @Blocking = a.BlocksNewAttempt,
        @State = r.State, @Snapshot = r.SnapshotJson, @RecordedUtc = r.RecordedUtc
    FROM dbo.FiscalAttempt AS a WITH (UPDLOCK, HOLDLOCK)
    INNER JOIN dbo.FiscalAttemptRevision AS r WITH (HOLDLOCK)
        ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
    WHERE a.DocumentKind = 1 AND a.DocumentId = @InvoiceId AND a.Family = 'Submission'
    ORDER BY a.AttemptSequence DESC;

    IF @AttemptId IS NULL OR @AttemptId <> @ExpectedAttemptId OR @State <> N'Unknown'
        OR @Operation <> 'Issue' OR @Blocking <> 1 OR @Scope NOT LIKE N'iTimologia|%'
        OR CHARINDEX(N'"StatusCode":503,"ResponseJson":', @Snapshot) = 0
        RAISERROR(N'The latest attempt is no longer the reported blocking iTimologia HTTP 503.', 16, 1);

    IF EXISTS (SELECT 1 FROM dbo.FiscalAttemptRevision WITH (HOLDLOCK)
        WHERE AttemptId = @AttemptId AND CHARINDEX(@AuditMarker, SnapshotJson) > 0)
        RAISERROR(N'The one-time SQL lookup allowance was already recorded for this attempt.', 16, 1);

    -- The legacy serializer writes the recovery metadata as the final JSON property.
    DECLARE @RecoveryPosition int = CHARINDEX(@RecoveryMarker, @Snapshot COLLATE Latin1_General_BIN2);
    IF @RecoveryPosition = 0 OR RIGHT(@Snapshot, 3) <> N'"}}'
        OR LEN(@Snapshot) - @RecoveryPosition - LEN(@RecoveryMarker) NOT BETWEEN 20 AND 40
        OR CHARINDEX(N'"', @Snapshot, @RecoveryPosition + LEN(@RecoveryMarker)) <> LEN(@Snapshot) - 2
        RAISERROR(N'The latest snapshot does not have the expected exhausted recovery counter.', 16, 1);

    IF @Apply = 1
    BEGIN
        DECLARE @NowUtc datetime2(7) = SYSUTCDATETIME();
        IF @NowUtc < @RecordedUtc
            RAISERROR(N'The database clock precedes the latest fiscal revision.', 16, 1);

        UPDATE dbo.FiscalDocumentLease WITH (UPDLOCK, HOLDLOCK)
        SET FencingToken = FencingToken + 1
        WHERE DocumentKind = 1 AND DocumentId = @InvoiceId;
        IF @@ROWCOUNT <> 1
            RAISERROR(N'The invoice fiscal lease is missing.', 16, 1);

        DECLARE @Fence bigint;
        SELECT @Fence = FencingToken FROM dbo.FiscalDocumentLease
        WHERE DocumentKind = 1 AND DocumentId = @InvoiceId;

        DECLARE @NewSnapshot nvarchar(max) = STUFF(@Snapshot,
            @RecoveryPosition + LEN(@RecoveryPrefix), 1, N'1');
        SET @NewSnapshot = LEFT(@NewSnapshot, LEN(@NewSnapshot) - 1) + N',' + @AuditMarker +
            N':{"Version":1,"PreviousCount":2,"NewCount":1,"RecordedUtc":"' +
            CONVERT(nvarchar(33), @NowUtc, 126) + N'Z"}}';

        INSERT dbo.FiscalAttemptRevision (AttemptId, Revision, State, RecordedUtc, SnapshotJson, FencingToken)
        VALUES (@AttemptId, @Revision + 1, @State, @NowUtc, @NewSnapshot, @Fence);

        UPDATE dbo.FiscalAttempt SET CurrentRevision = @Revision + 1
        WHERE AttemptId = @AttemptId AND CurrentRevision = @Revision AND BlocksNewAttempt = 1;
        IF @@ROWCOUNT <> 1
            RAISERROR(N'The fiscal attempt changed during the repair.', 16, 1);
    END;

    COMMIT TRANSACTION;
    SELECT CASE WHEN @Apply = 1 THEN N'Applied' ELSE N'Preview' END AS Result,
        DB_NAME() AS DatabaseName, @Series AS Series, 8 AS InvoiceNumber,
        @InvoiceId AS InvoiceId, @AttemptId AS AttemptId, @State AS SubmissionState,
        @Revision + CONVERT(int, @Apply) AS CurrentRevision,
        2 AS PreviousRecoveryCount, CASE WHEN @Apply = 1 THEN 1 ELSE 2 END AS CurrentRecoveryCount;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    DECLARE @Error nvarchar(2048) = ERROR_MESSAGE();
    RAISERROR(N'%s', 16, 1, @Error);
END CATCH;
