SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.DeliveryGroupTank', 'ExtractionGroupId') IS NULL
BEGIN
    DECLARE @constraint sysname;
    SELECT @constraint = kc.name
    FROM sys.key_constraints kc
    JOIN sys.index_columns ic ON ic.object_id=kc.parent_object_id AND ic.index_id=kc.unique_index_id
    JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
    WHERE kc.parent_object_id=OBJECT_ID('dbo.DeliveryGroupTank') AND kc.type='UQ' AND c.name='InvoiceLineId';

    IF @constraint IS NOT NULL
    BEGIN
        DECLARE @drop nvarchar(300) = N'ALTER TABLE dbo.DeliveryGroupTank DROP CONSTRAINT ' + QUOTENAME(@constraint);
        EXEC sp_executesql @drop;
    END;

    ALTER TABLE dbo.DeliveryGroupTank ALTER COLUMN InvoiceLineId uniqueidentifier NULL;
    ALTER TABLE dbo.DeliveryGroupTank ADD ExtractionGroupId uniqueidentifier NULL, ExtractionTraderId uniqueidentifier NULL;
    EXEC(N'ALTER TABLE dbo.DeliveryGroupTank ADD CONSTRAINT CK_DeliveryGroupTank_Operation
        CHECK ((InvoiceLineId IS NOT NULL AND ExtractionGroupId IS NULL AND ExtractionTraderId IS NULL)
            OR (InvoiceLineId IS NULL AND ExtractionGroupId IS NOT NULL AND ExtractionTraderId IS NOT NULL));
        CREATE UNIQUE INDEX IX_DeliveryGroupTank_Line ON dbo.DeliveryGroupTank(InvoiceLineId,TankId) WHERE InvoiceLineId IS NOT NULL;
        CREATE UNIQUE INDEX IX_DeliveryGroupTank_Extraction ON dbo.DeliveryGroupTank(ExtractionGroupId,TankId) WHERE ExtractionGroupId IS NOT NULL;');
END;

COMMIT TRANSACTION;
