-- K/3, full credit of K/59. Run in the site's ASFuelControl database.
-- Preview first. Set @Apply to 1 to commit the reviewed correction.
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply bit = 0;
DECLARE @Credit uniqueidentifier = 'ACD189FE-B7CD-459C-86D1-2E589E50F177',
        @Source uniqueidentifier = 'B8F4A9E7-55C4-4517-A921-2C857EF82235',
        @CreditLine uniqueidentifier = 'AE3953D9-C25A-470B-8E64-6F01338F5B3D',
        @SourceLine uniqueidentifier = 'A2F88CA9-5439-4D72-90A8-2D3D93CF8494';

IF @@TRANCOUNT <> 0
BEGIN
    RAISERROR('Run the repair outside an existing transaction.', 16, 1);
    RETURN;
END;

BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @Resource nvarchar(255) = N'ASFuelControl.FiscalDocument:1:' + LOWER(REPLACE(CONVERT(nvarchar(36), @Credit), '-', ''));
    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive',
        @LockOwner = 'Transaction', @LockTimeout = 5000;
    IF @LockResult < 0 RAISERROR('K/3 is busy. Retry when invoice processing has finished.', 16, 1);

    IF NOT EXISTS (
        SELECT 1
        FROM dbo.Invoice AS c WITH (UPDLOCK, HOLDLOCK)
        JOIN dbo.InvoiceType AS t ON t.InvoiceTypeId = c.InvoiceTypeId
        JOIN dbo.InvoiceRelation AS r WITH (HOLDLOCK) ON r.ChildInvoiceId = c.InvoiceId
        JOIN dbo.Invoice AS s WITH (HOLDLOCK) ON s.InvoiceId = r.ParentInvoiceId
        WHERE c.InvoiceId = @Credit AND s.InvoiceId = @Source AND c.Number = 3 AND s.Number = 59
          AND c.Series = s.Series AND c.TotalAmount = 155.69 AND s.TotalAmount = 155.69
          AND c.VatAmount = 0 AND s.VatAmount = 0
          AND s.DiscountAmount = 39.67 AND s.DiscountAmountWhole = 39.67 AND s.DiscountAmountRetail = 39.67
          AND c.DiscountAmount = 39.67 AND c.DiscountAmountWhole = 39.67 AND c.DiscountAmountRetail = 39.67
          AND (t.IsCancelation = 1 OR t.OfficialEnumerator IN (168,169,175)) AND t.OfficialEnumerator <> 215)
        RAISERROR('Invoice identity, source relation, discount, VAT or gross differs from the reviewed pair.', 16, 1);

    IF (SELECT COUNT(*) FROM dbo.InvoiceLine WITH (HOLDLOCK) WHERE InvoiceId = @Source) <> 1
       OR (SELECT COUNT(*) FROM dbo.InvoiceLine WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @Credit) <> 1
        RAISERROR('Expected exactly one line on both invoices.', 16, 1);

    DECLARE @Price decimal(18,5), @Discount decimal(18,2), @Gross decimal(18,2), @DiscountPercentage decimal(18,5);
    SELECT @Price = s.UnitPriceWhole, @Discount = s.DiscountAmountWhole, @Gross = s.TotalPrice,
           @DiscountPercentage = s.DiscountPercentage
    FROM dbo.InvoiceLine AS s WITH (HOLDLOCK)
    JOIN dbo.InvoiceLine AS c WITH (UPDLOCK, HOLDLOCK) ON s.FuelTypeId = c.FuelTypeId AND s.Volume = c.Volume
    WHERE s.InvoiceLineId = @SourceLine AND s.InvoiceId = @Source AND c.InvoiceLineId = @CreditLine AND c.InvoiceId = @Credit
      AND s.Volume = 120.000 AND s.UnitPriceWhole = 1.62800 AND s.TotalPrice = 155.69 AND c.TotalPrice = s.TotalPrice
      AND s.VatPercentage = 0 AND c.VatPercentage = 0 AND s.VatAmount = 0 AND c.VatAmount = 0
      AND s.DiscountAmount = 39.67 AND s.DiscountAmountWhole = 39.67 AND s.DiscountAmountRetail = 39.67
      AND ((c.DiscountAmount = 49.20 AND c.DiscountAmountWhole = 49.20 AND c.DiscountAmountRetail = 49.20)
        OR (c.DiscountAmount = 39.67 AND c.DiscountAmountWhole = 39.67 AND c.DiscountAmountRetail = 39.67))
      AND ROUND(s.Volume * s.UnitPriceWhole, 2) - s.DiscountAmountWhole = s.TotalPrice;
    IF @Price IS NULL RAISERROR('The saved lines differ from the reviewed full credit. No repair applied.', 16, 1);

    SELECT c.InvoiceId, l.InvoiceLineId, l.UnitPriceWhole AS CurrentNetUnitPrice, @Price AS NewUnitPrice,
           l.DiscountAmountWhole AS CurrentLineDiscount, @Discount AS NewLineDiscount,
           c.NettoAmount AS CurrentNetBeforeDiscount, @Gross + @Discount AS NewNetBeforeDiscount,
           @Gross AS Payable, @Apply AS ApplyChanges
    FROM dbo.Invoice AS c JOIN dbo.InvoiceLine AS l ON l.InvoiceId = c.InvoiceId WHERE c.InvoiceId = @Credit;

    IF EXISTS (SELECT 1 FROM dbo.Invoice WHERE InvoiceId = @Credit AND
        (IsPrinted = 1 OR NULLIF(LTRIM(RTRIM(InvoiceSignature)), '') IS NOT NULL OR NULLIF(LTRIM(RTRIM(QRCodeData)), '') IS NOT NULL))
        RAISERROR('K/3 already has printing or signature evidence. Review its fiscal status before correction.', 16, 1);
    IF EXISTS (SELECT 1 FROM dbo.FiscalInvoiceWorkflow WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @Credit)
       OR EXISTS (SELECT 1 FROM dbo.FiscalAttempt WITH (UPDLOCK, HOLDLOCK) WHERE DocumentKind = 1 AND DocumentId = @Credit)
       OR EXISTS (SELECT 1 FROM dbo.MyDataInvoice WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @Credit)
        RAISERROR('K/3 has a saved workflow or fiscal evidence. Use the existing workflow to recover or correct it.', 16, 1);
    IF OBJECT_ID('dbo.MyDataInvoiceHistory','U') IS NOT NULL
        IF EXISTS (SELECT 1 FROM dbo.MyDataInvoiceHistory WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @Credit)
            RAISERROR('K/3 has historical myDATA evidence. Review the existing submission.', 16, 1);
    IF OBJECT_ID('dbo.OutboundSubmission','U') IS NOT NULL
        IF EXISTS (SELECT 1 FROM dbo.OutboundSubmission WITH (UPDLOCK, HOLDLOCK) WHERE EntityId = @Credit)
            RAISERROR('K/3 has an outbound submission record. Review its existing status.', 16, 1);
    IF OBJECT_ID('dbo.FiscalHttpExchange','U') IS NOT NULL
        IF EXISTS (SELECT 1 FROM dbo.FiscalHttpExchange WITH (UPDLOCK, HOLDLOCK) WHERE InvoiceId = @Credit)
            RAISERROR('K/3 has a recorded fiscal exchange. Review the previous response.', 16, 1);

    IF @Apply = 1
    BEGIN
        UPDATE dbo.InvoiceLine SET UnitPrice = @Price, UnitPriceWhole = @Price, UnitPriceRetail = @Price,
            DiscountAmount = @Discount, DiscountAmountWhole = @Discount, DiscountAmountRetail = @Discount,
            DiscountPercentage = @DiscountPercentage
        WHERE InvoiceId = @Credit AND InvoiceLineId = @CreditLine;
        IF @@ROWCOUNT <> 1 RAISERROR('Expected to correct one credit line.', 16, 1);
        UPDATE dbo.Invoice SET NettoAmount = @Gross + @Discount, NettoAfterDiscount = @Gross
        WHERE InvoiceId = @Credit;
        IF @@ROWCOUNT <> 1 RAISERROR('Expected to correct one credit header.', 16, 1);
        COMMIT TRANSACTION;
        SELECT @Credit AS CorrectedInvoiceId, @Gross AS Payable;
    END
    ELSE ROLLBACK TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    DECLARE @Error nvarchar(2048) = ERROR_MESSAGE();
    RAISERROR('%s', 16, 1, @Error);
END CATCH;
