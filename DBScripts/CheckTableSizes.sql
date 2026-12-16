-- Select the ASFuelControl database in SSMS and run the entire script.
-- Read-only. Uses SQL Server metadata for tables visible to your login.
-- 128 SQL Server pages = 1 MB. The transaction log is reported separately.

SELECT DB_NAME() AS DatabaseName,
       SERVERPROPERTY('Edition') AS Edition,
       SERVERPROPERTY('ProductVersion') AS ProductVersion,
       CAST(SUM(CASE WHEN type = 0 THEN CONVERT(bigint, size) ELSE 0 END) / 128.0 AS decimal(19,2)) AS DataFileMB,
       CAST(SUM(CASE WHEN type = 0 THEN CONVERT(bigint, FILEPROPERTY(name, 'SpaceUsed')) ELSE 0 END) / 128.0 AS decimal(19,2)) AS UsedDataMB,
       CAST(SUM(CASE WHEN type = 0 THEN CONVERT(bigint, size) - FILEPROPERTY(name, 'SpaceUsed') ELSE 0 END) / 128.0 AS decimal(19,2)) AS FreeDataMB,
       CAST(SUM(CASE WHEN type = 1 THEN CONVERT(bigint, size) ELSE 0 END) / 128.0 AS decimal(19,2)) AS LogFileMB
FROM sys.database_files;

-- Count each base partition once even when it also stores large or overflow values.
-- BaseTableMB includes the clustered index. SecondaryIndexMB covers additional indexes.
-- ReservedMB includes UsedMB and pages reserved for future use by the table.
;WITH PartitionSpace AS
(
    SELECT p.object_id, p.index_id, p.partition_id, p.rows AS ApproxRows,
           SUM(a.used_pages) AS UsedPages, SUM(a.total_pages) AS ReservedPages
    FROM sys.partitions AS p
    JOIN sys.allocation_units AS a
      ON (a.type IN (1, 3) AND a.container_id = p.hobt_id)
      OR (a.type = 2 AND a.container_id = p.partition_id)
    GROUP BY p.object_id, p.index_id, p.partition_id, p.rows
)
SELECT SCHEMA_NAME(t.schema_id) AS SchemaName, t.name AS TableName,
       SUM(CASE WHEN ps.index_id IN (0, 1) THEN ps.ApproxRows ELSE 0 END) AS ApproxRows,
       CAST(SUM(ps.UsedPages) / 128.0 AS decimal(19,2)) AS UsedMB,
       CAST(SUM(CASE WHEN ps.index_id IN (0, 1) THEN ps.UsedPages ELSE 0 END) / 128.0 AS decimal(19,2)) AS BaseTableMB,
       CAST(SUM(CASE WHEN ps.index_id > 1 THEN ps.UsedPages ELSE 0 END) / 128.0 AS decimal(19,2)) AS SecondaryIndexMB,
       CAST(SUM(ps.ReservedPages) / 128.0 AS decimal(19,2)) AS ReservedMB
FROM sys.tables AS t
JOIN PartitionSpace AS ps ON ps.object_id = t.object_id
WHERE t.is_ms_shipped = 0
GROUP BY t.schema_id, t.name
ORDER BY SUM(ps.UsedPages) DESC, SchemaName, TableName;
