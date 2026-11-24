SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.PendingDelivery', N'U') IS NULL AND OBJECT_ID(N'dbo.MithraPendingDelivery', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PendingDelivery
    (
        DeliveryId uniqueidentifier NOT NULL PRIMARY KEY,
        ControllerId uniqueidentifier NOT NULL,
        Channel int NOT NULL,
        Address int NOT NULL,
        Nozzle int NOT NULL,
        Opening decimal(19,6) NOT NULL,
        UnitPrice decimal(19,6) NOT NULL,
        Closing bit NOT NULL DEFAULT 0,
        DisplayVolume decimal(19,6) NOT NULL DEFAULT 0,
        DisplayAmount decimal(19,6) NOT NULL DEFAULT 0,
        EndTotal decimal(19,6) NULL,
        NeedsReview bit NOT NULL DEFAULT 0,
        UNIQUE (ControllerId, Channel, Address)
    );
END;
COMMIT TRANSACTION;
