/*
    ASFuelControl | Change the type of unsigned heating receipt B 8
    Source: 13 November 2026, series B (Latin B or Greek Beta), total 435.00.
    SQL Server 2019. Works at database compatibility level 100.

    1. Select the station database in SSMS and set @ExpectedDatabase.
    2. Run with @Apply = 0. Copy the correct source InvoiceId and the
       intended destination InvoiceTypeId from the result grids.
    3. Set both IDs and preview again. If it returns Ready, set @Apply = 1.

    The invoice keeps its ID and its sale lines. The destination type supplies
    the invoice form and default series. Its next number will be allocated
    when the app issues it. Invoice counters are left alone.
    The current timestamp is calculated in Europe/Athens.
    This batch changes only the selected invoice. It does not change the
    customer VAT number or the application's same-VAT validation rules.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @ExpectedDatabase sysname = N'';
DECLARE @InvoiceId uniqueidentifier = NULL;
DECLARE @NewInvoiceTypeId uniqueidentifier = NULL;
DECLARE @Apply bit = 0;

DECLARE @SourceDate date = '20261113';
DECLARE @SourceNumber int = 8;
DECLARE @SourceTotal decimal(18, 2) = 435.00;

IF @@TRANCOUNT <> 0
    THROW 50000, 'Run the script outside an existing transaction.', 1;

IF DB_ID() <= 4 OR NULLIF(@ExpectedDatabase, N'') IS NULL OR DB_NAME() <> @ExpectedDatabase
    THROW 50000, 'Select the station database and set @ExpectedDatabase.', 1;

IF OBJECT_ID(N'dbo.Invoice', N'U') IS NULL
   OR OBJECT_ID(N'dbo.InvoiceType', N'U') IS NULL
   OR OBJECT_ID(N'dbo.InvoiceLine', N'U') IS NULL
   OR OBJECT_ID(N'dbo.InvoiceRelation', N'U') IS NULL
   OR OBJECT_ID(N'dbo.MyDataInvoice', N'U') IS NULL
   OR OBJECT_ID(N'dbo.FiscalAttempt', N'U') IS NULL
   OR OBJECT_ID(N'dbo.FiscalInvoiceWorkflow', N'U') IS NULL
    THROW 50000, 'The expected ASFuelControl tables are missing.', 1;

IF @InvoiceId IS NULL OR @NewInvoiceTypeId IS NULL
BEGIN
    IF @Apply = 1
        THROW 50000, 'Set the source InvoiceId and destination InvoiceTypeId before applying.', 1;

    SELECT i.InvoiceId, i.TransactionDate, i.Series, i.Number, i.TotalAmount,
           i.VehiclePlateNumber, trader.Name AS TraderName,
           t.Description AS CurrentInvoiceType, i.InvoiceTypeId AS CurrentInvoiceTypeId,
           ISNULL(i.IsPrinted, 0) AS IsPrinted
    FROM dbo.Invoice AS i
    JOIN dbo.InvoiceType AS t ON t.InvoiceTypeId = i.InvoiceTypeId
    LEFT JOIN dbo.Trader AS trader ON trader.TraderId = i.TraderId
    WHERE i.TransactionDate >= @SourceDate AND i.TransactionDate < DATEADD(day, 1, @SourceDate)
      AND i.Series IN (N'B', N'Β') AND i.Number = @SourceNumber AND i.TotalAmount = @SourceTotal
    ORDER BY i.TransactionDate, i.InvoiceId;

    SELECT t.InvoiceTypeId AS NewInvoiceTypeId, t.Description, t.Abbreviation,
           t.DefaultSeries, t.OfficialEnumerator, t.RetailInvoice, t.HasFinancialTransactions
    FROM dbo.InvoiceType AS t
    WHERE t.TransactionType = 0 AND ISNULL(t.IsCancelation, 0) = 0
      AND ISNULL(t.Invalidated, 0) = 0
    ORDER BY t.Description, t.InvoiceTypeId;
    RETURN;
END;

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @LockResult int;
    DECLARE @LockResource nvarchar(255) =
        N'ASFuelControl.FiscalDocument:1:' + LOWER(REPLACE(CONVERT(nvarchar(36), @InvoiceId), N'-', N''));
    EXEC @LockResult = sys.sp_getapplock
        @Resource = @LockResource, @LockMode = 'Exclusive',
        @LockOwner = 'Transaction', @LockTimeout = 5000;
    IF @LockResult < 0
        THROW 50000, 'The invoice is busy. Retry after processing finishes.', 1;

    DECLARE @OldTypeId uniqueidentifier, @OldDate datetime, @OldSeries nvarchar(10), @OldNumber int;
    DECLARE @OldPrinted bit, @OldSignature nvarchar(1500), @OldQr nvarchar(1000);
    DECLARE @OldTotal decimal(18, 2), @VehicleId uniqueidentifier;
    SELECT @OldTypeId = InvoiceTypeId, @OldDate = TransactionDate, @OldSeries = Series,
           @OldNumber = Number, @OldTotal = TotalAmount, @VehicleId = VehicleId,
           @OldPrinted = IsPrinted, @OldSignature = InvoiceSignature, @OldQr = QRCodeData
    FROM dbo.Invoice WITH (UPDLOCK, HOLDLOCK)
    WHERE InvoiceId = @InvoiceId;

    IF @OldTypeId IS NULL OR @OldDate < @SourceDate OR @OldDate >= DATEADD(day, 1, @SourceDate)
       OR ISNULL(@OldSeries, N'') NOT IN (N'B', N'Β') OR @OldNumber <> @SourceNumber
       OR @OldTotal IS NULL OR @OldTotal <> @SourceTotal
        THROW 50000, 'The selected invoice no longer matches the original B 8 receipt.', 1;

    IF @NewInvoiceTypeId = @OldTypeId
        THROW 50000, 'Choose a different destination invoice type.', 1;

    IF ISNULL(@OldPrinted, 0) = 1 OR NULLIF(LTRIM(RTRIM(@OldSignature)), N'') IS NOT NULL
       OR NULLIF(LTRIM(RTRIM(@OldQr)), N'') IS NOT NULL
        THROW 50000, 'The invoice has a print flag, signature, or QR evidence. Reset refused.', 1;

    IF EXISTS (SELECT 1 FROM dbo.FiscalAttempt WITH (UPDLOCK, HOLDLOCK)
               WHERE DocumentKind = 1 AND DocumentId = @InvoiceId)
       OR EXISTS (SELECT 1 FROM dbo.FiscalInvoiceWorkflow WITH (UPDLOCK, HOLDLOCK)
                  WHERE InvoiceId = @InvoiceId)
       OR EXISTS (SELECT 1 FROM dbo.MyDataInvoice WITH (UPDLOCK, HOLDLOCK)
                  WHERE InvoiceId = @InvoiceId)
        THROW 50000, 'The invoice already has saved fiscal workflow or transmission evidence. Reset refused.', 1;

    IF OBJECT_ID(N'dbo.MyDataInvoiceHistory', N'U') IS NOT NULL
    BEGIN
        IF EXISTS (SELECT 1 FROM dbo.MyDataInvoiceHistory WITH (UPDLOCK, HOLDLOCK)
                   WHERE InvoiceId = @InvoiceId)
            THROW 50000, 'The invoice has archived myDATA history. Reset refused.', 1;
    END;

    IF OBJECT_ID(N'dbo.OutboundSubmission', N'U') IS NOT NULL
    BEGIN
        IF EXISTS (SELECT 1 FROM dbo.OutboundSubmission WITH (UPDLOCK, HOLDLOCK)
                   WHERE EntityId = @InvoiceId)
            THROW 50000, 'The invoice has outbound audit history. Reset refused.', 1;
    END;

    IF EXISTS (SELECT 1 FROM dbo.InvoiceRelation WITH (UPDLOCK, HOLDLOCK)
               WHERE ParentInvoiceId = @InvoiceId OR ChildInvoiceId = @InvoiceId)
        THROW 50000, 'The invoice is linked to another fiscal document. Reset refused.', 1;

    IF OBJECT_ID(N'dbo.FiscalHeatingCorrection', N'U') IS NOT NULL
    BEGIN
        IF EXISTS (SELECT 1 FROM dbo.FiscalHeatingCorrection WITH (UPDLOCK, HOLDLOCK)
                   WHERE @InvoiceId IN (OriginalInvoiceId, CreditInvoiceId, ReplacementInvoiceId))
            THROW 50000, 'The invoice belongs to a heating correction batch. Reset refused.', 1;
    END;

    IF OBJECT_ID(N'dbo.FiscalInvoiceTypeCorrection', N'U') IS NOT NULL
    BEGIN
        IF EXISTS (SELECT 1 FROM dbo.FiscalInvoiceTypeCorrection WITH (UPDLOCK, HOLDLOCK)
                   WHERE @InvoiceId IN (OriginalInvoiceId, CreditInvoiceId, ReplacementInvoiceId))
            THROW 50000, 'The invoice belongs to an invoice-type correction batch. Reset refused.', 1;
    END;

    IF OBJECT_ID(N'dbo.FiscalMyDieselInvoiceCorrection', N'U') IS NOT NULL
    BEGIN
        IF EXISTS (SELECT 1 FROM dbo.FiscalMyDieselInvoiceCorrection WITH (UPDLOCK, HOLDLOCK)
                   WHERE @InvoiceId IN (OriginalInvoiceId, CreditInvoiceId, ReplacementInvoiceId))
            THROW 50000, 'The invoice belongs to a myDiesel correction batch. Reset refused.', 1;
    END;

    IF OBJECT_ID(N'dbo.MyDieselCouponCase', N'U') IS NOT NULL
    BEGIN
        IF EXISTS (SELECT 1 FROM dbo.MyDieselCouponCase WITH (UPDLOCK, HOLDLOCK)
                   WHERE InvoiceId = @InvoiceId OR MarkSourceInvoiceId = @InvoiceId)
            THROW 50000, 'The invoice has a myDiesel coupon record. Reset refused.', 1;
    END;

    IF NOT EXISTS (SELECT 1 FROM dbo.InvoiceLine WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @InvoiceId)
        THROW 50000, 'The invoice has no saved lines. Reset refused.', 1;

    DECLARE @NewFormId uniqueidentifier, @NewSeries nvarchar(10), @NewTypeName nvarchar(100);
    DECLARE @NeedsVehicle bit, @NewFinancial bit, @NewSign int;
    SELECT @NewFormId = InvoiceFormId, @NewSeries = ISNULL(DefaultSeries, N''),
           @NewTypeName = Description, @NeedsVehicle = ISNULL(NeedsVehicle, 0),
           @NewFinancial = ISNULL(HasFinancialTransactions, 0), @NewSign = ISNULL(TransactionSign, 1)
    FROM dbo.InvoiceType WITH (UPDLOCK, HOLDLOCK)
    WHERE InvoiceTypeId = @NewInvoiceTypeId AND TransactionType = 0
      AND ISNULL(IsCancelation, 0) = 0 AND ISNULL(Invalidated, 0) = 0;

    IF @NewTypeName IS NULL
        THROW 50000, 'The destination type must be an active, non-cancellation sales type.', 1;

    IF @NeedsVehicle = 1 AND (@VehicleId IS NULL OR @VehicleId = '00000000-0000-0000-0000-000000000000')
        THROW 50000, 'The destination type requires a selected vehicle.', 1;

    IF OBJECT_ID(N'dbo.FinTransaction', N'U') IS NOT NULL
    BEGIN
        IF EXISTS (SELECT 1 FROM dbo.FinTransaction WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @InvoiceId)
           AND EXISTS (
               SELECT 1 FROM dbo.InvoiceType WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceTypeId = @OldTypeId
                 AND (ISNULL(HasFinancialTransactions, 0) <> @NewFinancial OR ISNULL(TransactionSign, 1) <> @NewSign)
           )
            THROW 50000, 'The target type would change how existing ledger transactions are treated.', 1;
    END;

    DECLARE @NewDate datetime = CONVERT(datetime,
        SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE 'GTB Standard Time');

    IF ISNULL(@Apply, 0) = 0
    BEGIN
        ROLLBACK TRANSACTION;
        SELECT N'Ready' AS Result, @InvoiceId AS InvoiceId, @OldTypeId AS OldInvoiceTypeId,
               @NewInvoiceTypeId AS NewInvoiceTypeId, @NewTypeName AS NewInvoiceType,
               @OldNumber AS OldNumber, 0 AS NewNumber, @OldSeries AS OldSeries,
               @NewSeries AS NewSeries, @OldDate AS OldDate, @NewDate AS NewDate;
        RETURN;
    END;

    UPDATE dbo.Invoice
    SET InvoiceTypeId = @NewInvoiceTypeId, InvoiceFormId = @NewFormId,
        Series = @NewSeries, Number = 0, TransactionDate = @NewDate
    WHERE InvoiceId = @InvoiceId;

    IF @@ROWCOUNT <> 1
        THROW 50000, 'Expected to update exactly one invoice.', 1;

    COMMIT TRANSACTION;

    SELECT N'Updated' AS Result, @InvoiceId AS InvoiceId, @OldTypeId AS OldInvoiceTypeId,
           @NewInvoiceTypeId AS NewInvoiceTypeId, @NewTypeName AS NewInvoiceType,
           @OldNumber AS OldNumber, 0 AS NewNumber, @OldSeries AS OldSeries,
           @NewSeries AS NewSeries, @OldDate AS OldDate, @NewDate AS NewDate;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
