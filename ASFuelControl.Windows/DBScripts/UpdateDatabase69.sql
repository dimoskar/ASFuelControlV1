-- Durable, restart-safe tank filling operations. SQL Server 2008 R2 compatible.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.TankFillingOperation', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TankFillingOperation
    (
        OperationId uniqueidentifier NOT NULL,
        TankId uniqueidentifier NOT NULL,
        Mode int NOT NULL,
        State int NOT NULL,
        IsLiterCheck bit NOT NULL,
        InvoiceLineId uniqueidentifier NULL,
        InvoiceTypeId uniqueidentifier NULL,
        FuelTypeId uniqueidentifier NULL,
        VehicleId uniqueidentifier NULL,
        StartFuelHeight decimal(18, 6) NULL,
        StartWaterHeight decimal(18, 6) NULL,
        StartTemperature decimal(18, 6) NULL,
        EndFuelHeight decimal(18, 6) NULL,
        EndWaterHeight decimal(18, 6) NULL,
        EndTemperature decimal(18, 6) NULL,
        Started datetime NULL,
        DeliveryStarted datetime NULL,
        WaitingStarted datetime NULL,
        WaitingShouldEnd datetime NULL,
        LastError nvarchar(2000) NULL,
        UpdatedUtc datetime NOT NULL CONSTRAINT DF_TankFillingOperation_UpdatedUtc DEFAULT GETUTCDATE(),
        CONSTRAINT PK_TankFillingOperation PRIMARY KEY (OperationId),
        CONSTRAINT UQ_TankFillingOperation_Tank UNIQUE (TankId)
    );
END;

COMMIT TRANSACTION;
