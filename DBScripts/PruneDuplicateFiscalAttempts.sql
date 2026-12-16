/*
  ASFuelControl fiscal journal (SQL Server 2008 R2 or later).
  Select the affected database in a new SSMS window. Run the entire batch.
  1. Preview first. Repeated request bytes alone do not prove a duplicate.
     Review the breakdown, eligible request MB and affected documents.
  2. Stop ASFuelControl, PrintAgent and any other writers. Verify a restorable
     backup and that you can discard the individual retry IDs and timestamps.
     Check available transaction log space. Fix the repeating failure too.
  3. Enter the database name below and set @ApplyChanges = 1. Run again.
     Batches commit independently. After interruption preview again.

  Only locally failed print and signing retries with exactly two revisions
  (Prepared -> FailedBeforeDispatch) are eligible. Retain the newest identical
  failure, the first print (source for reprints), and any referenced attempt.
  No dispatched operations, submissions, payments or recovery chains are pruned.
*/
DECLARE @ApplyChanges int, @ExpectedDatabase sysname;
SET @ApplyChanges = 0;
SET @ExpectedDatabase = N'';

IF @@TRANCOUNT <> 0 OR (@@OPTIONS & 2) <> 0 OR DB_ID() <= 4
   OR ISNULL(@ApplyChanges, -1) NOT IN (0, 1)
   OR (@ApplyChanges = 1 AND ISNULL(@ExpectedDatabase, N'') <> DB_NAME())
BEGIN
    RAISERROR('Use a fresh autocommit connection and verify the database name and mode.', 16, 1);
    RETURN;
END;

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
SET ROWCOUNT 0;

IF OBJECT_ID(N'dbo.FiscalAttempt', N'U') IS NULL
   OR OBJECT_ID(N'dbo.FiscalAttemptRevision', N'U') IS NULL
   OR OBJECT_ID(N'dbo.FiscalDocumentLease', N'U') IS NULL
   OR OBJECT_ID(N'dbo.FiscalInvoiceWorkflow', N'U') IS NULL
   OR OBJECT_ID(N'dbo.FiscalDocumentWorkflow', N'U') IS NULL
BEGIN
    RAISERROR('The expected ASFuelControl fiscal journal and workflow tables are required.', 16, 1);
    RETURN;
END;

IF @ApplyChanges = 1 AND
   (ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION'), 0) <> 1
    OR EXISTS (SELECT 1 FROM sys.triggers WHERE is_disabled = 0 AND parent_id IN
               (OBJECT_ID(N'dbo.FiscalAttempt'), OBJECT_ID(N'dbo.FiscalAttemptRevision')))
    OR EXISTS (SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id IN
               (OBJECT_ID(N'dbo.FiscalAttempt'), OBJECT_ID(N'dbo.FiscalAttemptRevision'))
               AND (delete_referential_action <> 0 OR is_disabled = 1)))
BEGIN
    RAISERROR('Review metadata permissions, triggers and foreign keys before deletion.', 16, 1);
    RETURN;
END;

SELECT @@SERVERNAME AS ServerName, DB_NAME() AS DatabaseName, @ApplyChanges AS ApplyChanges,
       name AS DataFile, (size - FILEPROPERTY(name,'SpaceUsed')) / 128.0 AS FreeDataMB
FROM sys.database_files WHERE type = 0;

-- Report every family, including large unique jobs. Never output request contents.
;WITH Requests AS
(
    SELECT a.DocumentKind, a.DocumentId, a.Family, a.Operation, r.State,
           a.RequestSha256, DATALENGTH(a.RequestPayload) AS Bytes,
           COUNT_BIG(*) AS Copies
    FROM dbo.FiscalAttempt AS a
    LEFT JOIN dbo.FiscalAttemptRevision AS r ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
    GROUP BY a.DocumentKind, a.DocumentId, a.Family, a.Operation, r.State,
             a.RequestSha256, DATALENGTH(a.RequestPayload)
)
SELECT Family, Operation, State, SUM(Copies) AS Attempts,
       CAST(SUM(Bytes * Copies) / 1048576.0 AS decimal(19,2)) AS RequestMB,
       CAST(SUM(Bytes * (Copies - 1)) / 1048576.0 AS decimal(19,2)) AS RepeatedHashMB,
       CAST(MAX(Bytes) / 1048576.0 AS decimal(19,2)) AS LargestRequestMB
FROM Requests
GROUP BY Family, Operation, State
ORDER BY SUM(Bytes * Copies) DESC;

IF OBJECT_ID('tempdb..#FiscalPairs') IS NOT NULL DROP TABLE #FiscalPairs;
IF OBJECT_ID('tempdb..#FiscalMatches') IS NOT NULL DROP TABLE #FiscalMatches;
CREATE TABLE #FiscalPairs
(
    Seq bigint IDENTITY PRIMARY KEY,
    CandidateId uniqueidentifier NOT NULL,
    KeepSequence bigint NOT NULL
);
CREATE TABLE #FiscalMatches
(
    Seq bigint PRIMARY KEY,
    AttemptId uniqueidentifier NOT NULL,
    KeeperId uniqueidentifier NOT NULL,
    DocumentKind int NOT NULL,
    DocumentId uniqueidentifier NOT NULL,
    Family varchar(24) NOT NULL,
    Operation varchar(24) NOT NULL,
    CreatedUtc datetime2(7) NOT NULL,
    Bytes bigint NOT NULL
);

DECLARE @Start bigint, @End bigint, @Last bigint, @Locked uniqueidentifier,
        @BatchCount int, @Deleted bigint, @Error nvarchar(1800);
SET @Start = 0;
SET @Deleted = 0;

BEGIN TRY
    -- Narrow the search without sorting the large request payloads.
    ;WITH Ranked AS
    (
        SELECT a.AttemptId, a.AttemptSequence,
               MAX(a.AttemptSequence) OVER
               (PARTITION BY a.DocumentKind, a.DocumentId, a.Family, a.Operation,
                   a.OriginalAttemptId, CONVERT(varbinary(2048), a.Scope),
                   CONVERT(varbinary(256), a.PayloadFormat), a.RequestSha256,
                   DATALENGTH(a.RequestPayload), CONVERT(varbinary(max), p.SnapshotJson),
                   CONVERT(varbinary(max), f.SnapshotJson)) AS KeepSequence
        FROM dbo.FiscalAttempt AS a
        JOIN dbo.FiscalAttemptRevision AS p ON p.AttemptId = a.AttemptId AND p.Revision = 0
        JOIN dbo.FiscalAttemptRevision AS f ON f.AttemptId = a.AttemptId AND f.Revision = 1
        WHERE ((a.Family = 'Print' AND a.Operation IN ('Print', 'PrintTF2'))
               OR (a.Family = 'Signing' AND a.Operation = 'Sign' AND a.OriginalAttemptId IS NULL))
          AND a.BlocksNewAttempt = 0 AND a.CurrentRevision = 1
          AND p.State = N'Prepared' AND f.State = N'FailedBeforeDispatch'
          AND NOT EXISTS (SELECT 1 FROM dbo.FiscalAttemptRevision AS x
                          WHERE x.AttemptId = a.AttemptId AND x.Revision NOT IN (0, 1))
    )
    INSERT #FiscalPairs (CandidateId, KeepSequence)
    SELECT AttemptId, KeepSequence FROM Ranked WHERE AttemptSequence < KeepSequence;

    SELECT @Last = ISNULL(MAX(Seq), 0) FROM #FiscalPairs;
    WHILE @Start < @Last
    BEGIN
        SET @End = @Start + 32;
        IF @ApplyChanges = 1
        BEGIN
            BEGIN TRANSACTION;
            -- Maintenance window only. Hold both tables stable through both deletes.
            SELECT TOP (1) @Locked = AttemptId FROM dbo.FiscalAttempt WITH (TABLOCKX, HOLDLOCK);
            SELECT TOP (1) @Locked = AttemptId FROM dbo.FiscalAttemptRevision WITH (TABLOCKX, HOLDLOCK);
        END;

        -- Recheck the live pair, including actual bytes and every revision.
        INSERT #FiscalMatches (Seq, AttemptId, KeeperId, DocumentKind, DocumentId, Family, Operation, CreatedUtc, Bytes)
        SELECT q.Seq, a.AttemptId, k.AttemptId, a.DocumentKind, a.DocumentId, a.Family, a.Operation,
               a.CreatedUtc, DATALENGTH(a.RequestPayload)
        FROM #FiscalPairs AS q
        JOIN dbo.FiscalAttempt AS a ON a.AttemptId = q.CandidateId
        JOIN dbo.FiscalAttempt AS k ON k.AttemptSequence = q.KeepSequence
        JOIN dbo.FiscalDocumentLease AS d ON d.DocumentKind = a.DocumentKind AND d.DocumentId = a.DocumentId
        WHERE q.Seq > @Start AND q.Seq <= @End
          AND a.AttemptSequence < k.AttemptSequence
          AND a.DocumentKind = k.DocumentKind AND a.DocumentId = k.DocumentId
          AND ((a.Family = 'Print' AND a.Operation IN ('Print', 'PrintTF2'))
               OR (a.Family = 'Signing' AND a.Operation = 'Sign' AND a.OriginalAttemptId IS NULL))
          AND a.Family = k.Family AND a.Operation = k.Operation
          AND (a.OriginalAttemptId = k.OriginalAttemptId OR (a.OriginalAttemptId IS NULL AND k.OriginalAttemptId IS NULL))
          AND a.BlocksNewAttempt = 0 AND k.BlocksNewAttempt = 0
          AND a.CurrentRevision = 1 AND k.CurrentRevision = 1
          AND CONVERT(varbinary(2048), a.Scope) = CONVERT(varbinary(2048), k.Scope)
          AND CONVERT(varbinary(256), a.PayloadFormat) = CONVERT(varbinary(256), k.PayloadFormat)
          AND a.RequestSha256 = k.RequestSha256
          AND DATALENGTH(a.RequestPayload) > 0 AND DATALENGTH(a.RequestPayload) = DATALENGTH(k.RequestPayload)
          AND a.RequestPayload = k.RequestPayload
          AND NOT EXISTS (SELECT 1 FROM dbo.FiscalAttempt AS child WHERE child.OriginalAttemptId = a.AttemptId)
          AND (a.Family <> 'Print' OR EXISTS
              (SELECT 1 FROM dbo.FiscalAttempt AS earlier WHERE earlier.DocumentKind = a.DocumentKind
               AND earlier.DocumentId = a.DocumentId AND earlier.Family = 'Print' AND earlier.AttemptSequence < a.AttemptSequence))
          AND NOT EXISTS (SELECT 1 FROM dbo.FiscalAttemptRevision AS x
                          WHERE x.AttemptId IN (a.AttemptId, k.AttemptId) AND x.Revision NOT IN (0, 1))
          AND 2 = (SELECT COUNT(*) FROM dbo.FiscalAttemptRevision AS x
                   JOIN dbo.FiscalAttemptRevision AS y ON y.AttemptId = k.AttemptId AND y.Revision = x.Revision
                   WHERE x.AttemptId = a.AttemptId AND x.State = y.State
                     AND ((x.Revision = 0 AND x.State = N'Prepared') OR (x.Revision = 1 AND x.State = N'FailedBeforeDispatch'))
                     AND DATALENGTH(x.SnapshotJson) = DATALENGTH(y.SnapshotJson)
                     AND CONVERT(varbinary(max), x.SnapshotJson) = CONVERT(varbinary(max), y.SnapshotJson))
          -- Frozen workflow JSON is UTF-8. Retain IDs referenced by the document.
          AND NOT EXISTS (SELECT 1 FROM dbo.FiscalInvoiceWorkflow AS w WITH (HOLDLOCK)
                          WHERE a.DocumentKind = 1 AND w.InvoiceId = a.DocumentId
                            AND CHARINDEX(CONVERT(varchar(36), a.AttemptId), CONVERT(varchar(max), w.Payload) COLLATE Latin1_General_CI_AS) > 0)
          AND NOT EXISTS (SELECT 1 FROM dbo.FiscalDocumentWorkflow AS w WITH (HOLDLOCK)
                          WHERE w.DocumentKind = a.DocumentKind AND w.DocumentId = a.DocumentId
                            AND CHARINDEX(CONVERT(varchar(36), a.AttemptId), CONVERT(varchar(max), w.Payload) COLLATE Latin1_General_CI_AS) > 0)
        OPTION (RECOMPILE);

        SET @BatchCount = @@ROWCOUNT;
        IF @ApplyChanges = 1
        BEGIN
            DELETE r FROM dbo.FiscalAttemptRevision AS r
            JOIN #FiscalMatches AS m ON m.AttemptId = r.AttemptId
            WHERE m.Seq > @Start AND m.Seq <= @End;
            IF @@ROWCOUNT <> 2 * @BatchCount RAISERROR('Unexpected revision count.', 16, 1);

            DELETE a FROM dbo.FiscalAttempt AS a
            JOIN #FiscalMatches AS m ON m.AttemptId = a.AttemptId
            WHERE m.Seq > @Start AND m.Seq <= @End;
            IF @@ROWCOUNT <> @BatchCount RAISERROR('Unexpected attempt count.', 16, 1);
            COMMIT TRANSACTION;
            SET @Deleted = @Deleted + @BatchCount;
        END;
        SET @Start = @End;
    END;

    SELECT COUNT_BIG(*) AS EligibleAttempts, @Deleted AS DeletedAttempts,
           CAST(ISNULL(SUM(Bytes), 0) / 1048576.0 AS decimal(19,2)) AS EligibleRequestMB
    FROM #FiscalMatches;
    SELECT DocumentKind, DocumentId, Family, Operation, KeeperId, COUNT_BIG(*) AS CopiesRemovedInApplyMode,
           CAST(SUM(Bytes) / 1048576.0 AS decimal(19,2)) AS RequestMB, MIN(CreatedUtc) AS OldestDuplicateUtc
    FROM #FiscalMatches
    GROUP BY DocumentKind, DocumentId, Family, Operation, KeeperId ORDER BY SUM(Bytes) DESC;
    SELECT name AS DataFile, (size - FILEPROPERTY(name,'SpaceUsed')) / 128.0 AS FreeDataMB
    FROM sys.database_files WHERE type = 0;
    DROP TABLE #FiscalMatches;
    DROP TABLE #FiscalPairs;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    SET @Error = ERROR_MESSAGE();
    RAISERROR('Stopped. Earlier batches remain committed. Preview again before retrying. %s', 16, 1, @Error);
END CATCH;
