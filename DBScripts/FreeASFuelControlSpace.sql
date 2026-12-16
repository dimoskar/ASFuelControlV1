/*
  Select the ASFuelControl database in a fresh SSMS window. Run this whole
  script first in preview mode. Review FreeDataMB, largest tables, candidates
  and the date range. No candidate means no space can be freed this way.

  Before applying, stop ASFuelControl and its background writers, verify a
  restorable backup on separate storage, and confirm the retention period.
  Set @ExpectedDatabase and @ApplyChanges below. Each batch commits separately.
  After interruption, preview again. Allow room in tempdb for candidate keys
  and on the transaction log volume for logged deletes.

  ChangeLog follows the 10-day minimum in UpdateDatabase20.sql (dbo.ClearLog).
  SaleSendLog is optional. It removes entries from the Send History screen.
  Its 365 days are a suggested minimum, not a site retention policy. Only use
  it if this history is dispensable. No sale, invoice or fiscal record is deleted.
*/
SET NOCOUNT ON;
DECLARE @ApplyChanges bit, @ExpectedDatabase sysname, @Target sysname;
DECLARE @ChangeDays int, @SaleDays int;
SET @ApplyChanges = 0;
SET @ExpectedDatabase = N'';
SET @Target = N'ChangeLog';  -- ChangeLog or SaleSendLog (preview each separately)
SET @ChangeDays = 10;
SET @SaleDays = 365;

IF @@TRANCOUNT <> 0 OR (@@OPTIONS & 2) <> 0 OR DB_ID() <= 4
BEGIN
    RAISERROR('Use a fresh autocommit connection to the ASFuelControl user database.', 16, 1);
    RETURN;
END;

IF @ApplyChanges IS NULL OR @Target IS NULL OR @Target NOT IN (N'ChangeLog', N'SaleSendLog')
   OR ISNULL(@ChangeDays, 0) NOT BETWEEN 10 AND 36500
   OR ISNULL(@SaleDays, 0) NOT BETWEEN 365 AND 36500
BEGIN
    RAISERROR('Check the cleanup target and retention settings.', 16, 1);
    RETURN;
END;

IF @ApplyChanges = 1 AND ISNULL(@ExpectedDatabase, N'') <> DB_NAME()
BEGIN
    RAISERROR('Set @ExpectedDatabase to the exact database name from preview.', 16, 1);
    RETURN;
END;

SELECT @@SERVERNAME AS ServerName, DB_NAME() AS DatabaseName,
       SERVERPROPERTY('Edition') AS Edition, SERVERPROPERTY('ProductVersion') AS ProductVersion,
       recovery_model_desc, log_reuse_wait_desc
FROM sys.databases WHERE database_id = DB_ID();

SELECT name AS DataFile, size / 128.0 AS FileMB,
       (size - FILEPROPERTY(name, 'SpaceUsed')) / 128.0 AS FreeDataMB
FROM sys.database_files WHERE type = 0;

SELECT TOP (20) SCHEMA_NAME(t.schema_id) AS SchemaName, t.name AS TableName,
       SUM(CASE WHEN p.index_id < 2 AND a.type = 1 THEN p.rows ELSE 0 END) AS ApproxRows,
       CAST(SUM(a.used_pages) / 128.0 AS decimal(18,2)) AS UsedMB
FROM sys.tables AS t
JOIN sys.partitions AS p ON p.object_id = t.object_id
JOIN sys.allocation_units AS a
  ON (a.type IN (1, 3) AND a.container_id = p.hobt_id)
  OR (a.type = 2 AND a.container_id = p.partition_id)
WHERE t.is_ms_shipped = 0
GROUP BY t.schema_id, t.name
ORDER BY SUM(a.used_pages) DESC;

IF COL_LENGTH(N'dbo.Invoice', N'InvoiceId') IS NULL
   OR COL_LENGTH(N'dbo.SalesTransaction', N'SalesTransactionId') IS NULL
   OR COL_LENGTH(N'dbo.Tank', N'TankId') IS NULL
BEGIN
    RAISERROR('ASFuelControl schema not recognized. No changes made.', 16, 1);
    RETURN;
END;

DECLARE @Cutoff datetime, @ObjectId int;
IF @Target = N'ChangeLog'
BEGIN
    SET @ObjectId = OBJECT_ID(N'dbo.ChangeLog', N'U');
    SET @Cutoff = DATEADD(day, -@ChangeDays, GETDATE());
    -- Keep the whole boundary minute, as dbo.ClearLog does.
    SET @Cutoff = DATEADD(minute, DATEDIFF(minute, 0, @Cutoff), 0);
END
ELSE
BEGIN
    SET @ObjectId = OBJECT_ID(N'dbo.SendLog', N'U');
    SET @Cutoff = DATEADD(day, -@SaleDays, GETDATE());
END;

IF @ObjectId IS NULL
BEGIN
    RAISERROR('The selected log table is unavailable. No changes made.', 16, 1);
    RETURN;
END;

IF @ApplyChanges = 1 AND
   (ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION'), 0) <> 1
    OR EXISTS (SELECT 1 FROM sys.triggers WHERE parent_id = @ObjectId AND is_disabled = 0)
    OR EXISTS (SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id = @ObjectId))
BEGIN
    RAISERROR('Check database VIEW DEFINITION permission, log triggers and incoming foreign keys before cleanup.', 16, 1);
    RETURN;
END;

-- Stage keys in tempdb once. The logs have GUID keys and may lack date indexes.
IF OBJECT_ID(N'tempdb..#ASFuelLogKeys') IS NOT NULL DROP TABLE #ASFuelLogKeys;
CREATE TABLE #ASFuelLogKeys
(
    Seq bigint IDENTITY(1,1) PRIMARY KEY,
    LogId uniqueidentifier NOT NULL,
    LoggedAt datetime NOT NULL,
    SaleId uniqueidentifier NULL
);

DECLARE @Last bigint, @Start bigint, @Deleted bigint, @BatchRows int;
BEGIN TRY
    IF @Target = N'ChangeLog'
    BEGIN
        INSERT #ASFuelLogKeys (LogId, LoggedAt)
        SELECT ChangeLogId, DateTimeStamp FROM dbo.ChangeLog WHERE DateTimeStamp < @Cutoff;
    END
    ELSE
    BEGIN
        -- Compare as text since legacy EntityIdentity also contains free text.
        INSERT #ASFuelLogKeys (LogId, LoggedAt, SaleId)
        SELECT l.SendLogId, l.LastSent, s.SalesTransactionId
        FROM dbo.SendLog AS l
        JOIN dbo.SalesTransaction AS s ON LOWER(CONVERT(nvarchar(36), s.SalesTransactionId)) = LOWER(l.EntityIdentity)
        WHERE l.[Action] = N'SalesTransaction' AND l.SentStatus = 1
          AND l.SendDate < @Cutoff AND l.LastSent < @Cutoff
          AND s.SentDateTime >= s.TransactionTimeStamp AND s.SentDateTime < @Cutoff
          AND s.SentDateTime > '19000101';
    END;

    SELECT @Target AS TargetLog, @Cutoff AS BeforeLocalTime, COUNT_BIG(*) AS EligibleRows,
           MIN(LoggedAt) AS Oldest, MAX(LoggedAt) AS Newest, @ApplyChanges AS ApplyChanges
    FROM #ASFuelLogKeys;

    SELECT @Last = ISNULL(MAX(Seq), 0) FROM #ASFuelLogKeys;
    SET @Start = 0;
    SET @Deleted = 0;
    WHILE @ApplyChanges = 1 AND @Start < @Last
    BEGIN
        IF @Target = N'ChangeLog'
        BEGIN
            DELETE l
            FROM #ASFuelLogKeys AS k
            JOIN dbo.ChangeLog AS l ON l.ChangeLogId = k.LogId
            WHERE k.Seq > @Start AND k.Seq <= @Start + 500
              AND l.DateTimeStamp = k.LoggedAt AND l.DateTimeStamp < @Cutoff;
            SET @BatchRows = @@ROWCOUNT;
        END
        ELSE
        BEGIN
            DELETE l
            FROM #ASFuelLogKeys AS k
            JOIN dbo.SendLog AS l ON l.SendLogId = k.LogId
            JOIN dbo.SalesTransaction AS s ON s.SalesTransactionId = k.SaleId
            WHERE k.Seq > @Start AND k.Seq <= @Start + 500
              AND LOWER(CONVERT(nvarchar(36), s.SalesTransactionId)) = LOWER(l.EntityIdentity)
              AND l.[Action] = N'SalesTransaction' AND l.SentStatus = 1
              AND l.SendDate < @Cutoff AND l.LastSent = k.LoggedAt AND l.LastSent < @Cutoff
              AND s.SentDateTime >= s.TransactionTimeStamp AND s.SentDateTime < @Cutoff
              AND s.SentDateTime > '19000101';
            SET @BatchRows = @@ROWCOUNT;
        END;
        SET @Deleted = @Deleted + @BatchRows;
        SET @Start = @Start + 500;
    END;
    DROP TABLE #ASFuelLogKeys;
    SELECT @Deleted AS DeletedRows, name AS DataFile,
           (size - FILEPROPERTY(name, 'SpaceUsed')) / 128.0 AS FreeDataMB
    FROM sys.database_files WHERE type = 0;
END TRY
BEGIN CATCH
    DECLARE @Error nvarchar(1800);
    SET @Error = ERROR_MESSAGE();
    RAISERROR('Stopped. Earlier batches remain committed. Preview again before retrying. %s', 16, 1, @Error);
END CATCH;
