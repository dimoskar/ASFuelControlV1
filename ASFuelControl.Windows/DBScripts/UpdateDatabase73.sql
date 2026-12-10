SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.InvoiceLine', 'DeliveryGroupId') IS NULL
    ALTER TABLE dbo.InvoiceLine ADD DeliveryGroupId uniqueidentifier NULL;
IF COL_LENGTH('dbo.TankFilling', 'SourceInvoiceLineId') IS NULL
BEGIN
    ALTER TABLE dbo.TankFilling ADD SourceInvoiceLineId uniqueidentifier NULL REFERENCES dbo.InvoiceLine(InvoiceLineId);
    EXEC ('CREATE INDEX IX_TankFilling_SourceLine ON dbo.TankFilling(SourceInvoiceLineId)');
END;
IF OBJECT_ID('dbo.DeliveryGroupTank') IS NULL
    CREATE TABLE dbo.DeliveryGroupTank (
        OperationId uniqueidentifier NOT NULL PRIMARY KEY,
        InvoiceLineId uniqueidentifier NOT NULL REFERENCES dbo.InvoiceLine(InvoiceLineId),
        TankId uniqueidentifier NOT NULL,
        ReturnedIdle datetime NULL,
        UNIQUE (InvoiceLineId, TankId)
    );
IF OBJECT_ID('dbo.CK_InvoiceLine_GroupFilling') IS NULL
    EXEC ('ALTER TABLE dbo.InvoiceLine ADD CONSTRAINT CK_InvoiceLine_GroupFilling CHECK (DeliveryGroupId IS NULL OR TankFillingId IS NULL)');
IF OBJECT_ID('dbo.TankFillingInvoiceView','V') IS NOT NULL
    EXEC ('ALTER VIEW dbo.TankFillingInvoiceView AS
        SELECT it.TransactionType,it.InvoiceTypeId,f.Volume,f.VolumeNormalized,f.VolumeReal,f.VolumeRealNormalized,
               f.LevelStart,f.LevelEnd,f.TankTemperatureStart,f.TankTemperatureEnd,f.TransactionTime,f.TransactionTimeEnd,
               f.TankId,NEWID() AS ViewId,
               CASE WHEN f.SourceInvoiceLineId IS NULL THEN l.Volume ELSE f.Volume END AS InvoiceVolume,
               CASE WHEN f.SourceInvoiceLineId IS NULL THEN l.VolumeNormalized ELSE f.VolumeNormalized END AS InvoiceVolumeNormalized
        FROM dbo.TankFilling f JOIN dbo.InvoiceLine l ON l.TankFillingId=f.TankFillingId OR l.InvoiceLineId=f.SourceInvoiceLineId
        JOIN dbo.Invoice i ON i.InvoiceId=l.InvoiceId JOIN dbo.InvoiceType it ON it.InvoiceTypeId=i.InvoiceTypeId');
IF OBJECT_ID('dbo.TankFillingView','V') IS NOT NULL
    EXEC ('ALTER VIEW dbo.TankFillingView AS
        SELECT NEWID() AS ViewId,f.TransactionTime AS StartTime,f.TransactionTimeEnd AS EndTime,
               f.LevelStart,f.LevelEnd,f.TankTemperatureStart AS TempStart,f.TankTemperatureEnd AS TempEnd,
               f.VolumeReal AS TFVolume,f.VolumeRealNormalized AS TFVolumeNormalized,
               CASE WHEN f.SourceInvoiceLineId IS NULL THEN l.Volume ELSE f.Volume END AS INVVolume,
               CASE WHEN f.SourceInvoiceLineId IS NULL THEN l.VolumeNormalized ELSE f.VolumeNormalized END AS INVVolumeNormalized,
               l.Temperature AS INVTemp,l.FuelDensity,l.UnitPrice,i.Number,i.VehiclePlateNumber,it.Description,
               fuel.Name,t.TankNumber,u.UserName
        FROM dbo.TankFilling f LEFT JOIN dbo.ApplicationUser u ON u.ApplicationUserId=f.ApplicationUserId
        LEFT JOIN dbo.Tank t ON t.TankId=f.TankId LEFT JOIN dbo.FuelType fuel ON fuel.FuelTypeId=t.FuelTypeId
        FULL JOIN dbo.InvoiceLine l ON l.TankFillingId=f.TankFillingId OR l.InvoiceLineId=f.SourceInvoiceLineId
        FULL JOIN dbo.Invoice i ON i.InvoiceId=l.InvoiceId LEFT JOIN dbo.InvoiceType it ON it.InvoiceTypeId=i.InvoiceTypeId');
COMMIT TRANSACTION;
