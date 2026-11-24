SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.MithraPendingDelivery', N'U') IS NOT NULL
BEGIN
    IF OBJECT_ID(N'dbo.PendingDelivery', N'U') IS NOT NULL
    BEGIN
        RAISERROR('Both pending delivery tables exist. Resolve the name conflict before upgrading.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END;
    EXEC sp_rename N'dbo.MithraPendingDelivery', N'PendingDelivery';
END;

-- Version 70 used an unnamed unique constraint on the pump. A completed
-- handoff must be able to await its database receipt alongside a new delivery.
DECLARE @constraint nvarchar(258);
SELECT @constraint = QUOTENAME(k.name) FROM sys.key_constraints k
WHERE k.parent_object_id = OBJECT_ID(N'dbo.PendingDelivery') AND k.type = 'UQ'
AND INDEX_COL(N'dbo.PendingDelivery', k.unique_index_id, 1) = N'ControllerId'
AND INDEX_COL(N'dbo.PendingDelivery', k.unique_index_id, 2) = N'Channel'
AND INDEX_COL(N'dbo.PendingDelivery', k.unique_index_id, 3) = N'Address'
AND INDEX_COL(N'dbo.PendingDelivery', k.unique_index_id, 4) IS NULL;
IF @constraint IS NOT NULL
    EXEC (N'ALTER TABLE dbo.PendingDelivery DROP CONSTRAINT ' + @constraint);

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.PendingDelivery') AND name=N'Opening' AND is_nullable=0)
    ALTER TABLE dbo.PendingDelivery ALTER COLUMN Opening decimal(19,6) NULL;
UPDATE dbo.PendingDelivery SET Opening=NULL WHERE Opening < 0;
IF COL_LENGTH(N'dbo.PendingDelivery', N'OpenedUtc') IS NULL
    ALTER TABLE dbo.PendingDelivery ADD OpenedUtc datetime NOT NULL DEFAULT GETUTCDATE() WITH VALUES;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.PendingDelivery') AND name=N'UX_PendingDelivery_OpenNozzle')
    CREATE UNIQUE INDEX UX_PendingDelivery_OpenNozzle ON dbo.PendingDelivery(ControllerId,Channel,Address,Nozzle) WHERE EndTotal IS NULL;
COMMIT TRANSACTION;
