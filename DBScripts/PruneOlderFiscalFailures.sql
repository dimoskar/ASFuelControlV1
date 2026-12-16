/*
  ASFuelControl / SQL Server 2008 R2+. Use a new SSMS window.
  Cancel earlier cleanup work and close any open cleanup transaction first.
  This removes old failures even when the requests or errors were different.
  The attempt IDs, diagnostics and revision histories will be lost.

  Run the whole script in preview. Review EligibleRows and FreeDataMB.
  Before applying, verify a restorable backup, stop ASFuelControl, PrintAgent
  and all other writers, check transaction log space, and set both fields.
  Each batch commits separately. For emergency relief set @MaxRows = 128.
  Check Messages for progress. To continue, preview and rerun.

  Retain the newest attempt per document/family/operation, the first print,
  referenced attempts, blocked work, submission and POS history and myDiesel.
  A signing rejection can be reinterpreted. Only consider it after a later
  successful signature in the same scope. Never infer failure from a timeout.
*/
DECLARE @MaxRows int, @BatchSize int;
SET @MaxRows = 0;    -- 0 = all eligible failures, positive = cap this run
SET @BatchSize = 128;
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
SET LOCK_TIMEOUT 5000;
IF ISNULL(@MaxRows, -1) < 0 OR ISNULL(@BatchSize, 0) NOT BETWEEN 1 AND 500
BEGIN
    RAISERROR('Use a nonnegative row limit and a batch size of 1 to 500.', 16, 1);
    RETURN;
END;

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
    OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.FiscalAttempt')
                   AND name = N'FK_FiscalAttempt_Original' AND is_not_trusted = 0)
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

IF OBJECT_ID('tempdb..#AFJournal') IS NOT NULL DROP TABLE #AFJournal;
IF OBJECT_ID('tempdb..#AFOld') IS NOT NULL DROP TABLE #AFOld;
IF OBJECT_ID('tempdb..#AFBatch') IS NOT NULL DROP TABLE #AFBatch;

-- One pass over narrow columns. Rank ALL attempts before filtering by result.
-- Never fetch RequestPayload or SnapshotJson, or compare the rendered files.
SELECT a.AttemptId, a.AttemptSequence, a.DocumentKind, a.DocumentId, a.Family, a.Operation,
       a.CurrentRevision, a.OriginalAttemptId, a.BlocksNewAttempt, r.State,
       MAX(a.AttemptSequence) OVER
         (PARTITION BY a.DocumentKind, a.DocumentId, a.Family, a.Operation) AS LastSeq,
       MIN(a.AttemptSequence) OVER
         (PARTITION BY a.DocumentKind, a.DocumentId, a.Family) AS FirstSeq
INTO #AFJournal
FROM dbo.FiscalAttempt AS a
LEFT JOIN dbo.FiscalAttemptRevision AS r ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision;

CREATE UNIQUE CLUSTERED INDEX IX_AFSeq ON #AFJournal(AttemptSequence);
CREATE INDEX IX_AFOriginal ON #AFJournal(OriginalAttemptId);

-- Print jobs copy the first saved rendering. Later failed copies can be removed
-- regardless of size, printer or diagnostic. Cancellation keeps its source.
SELECT j.AttemptSequence, j.AttemptId, j.DocumentKind, j.DocumentId, j.Family, j.Operation,
       j.CurrentRevision, j.State, j.LastSeq, j.FirstSeq, j.OriginalAttemptId
INTO #AFOld
FROM #AFJournal AS j
JOIN #AFJournal AS lastJob ON lastJob.AttemptSequence = j.LastSeq
WHERE j.AttemptSequence < j.LastSeq AND lastJob.State IS NOT NULL
  AND j.BlocksNewAttempt = 0
  AND j.State IN (N'FailedBeforeDispatch', N'Rejected')
  AND NOT EXISTS (SELECT 1 FROM #AFJournal AS child WHERE child.OriginalAttemptId = j.AttemptId)
  AND
  (
      (j.Family = 'Print' AND j.Operation IN ('Print', 'PrintTF2') AND j.AttemptSequence > j.FirstSeq)
      OR (j.Family = 'Signing' AND j.Operation = 'Sign' AND j.OriginalAttemptId IS NULL
          AND (j.State = N'FailedBeforeDispatch' OR lastJob.State = N'Signed'))
      OR (j.Family = 'Cancellation' AND j.Operation = 'Cancellation'
          AND j.OriginalAttemptId = lastJob.OriginalAttemptId)
  );

CREATE UNIQUE CLUSTERED INDEX IX_AFOldSeq ON #AFOld(AttemptSequence);

-- Exclude incomplete histories and anything with successful evidence or a
-- recovery state outside the expected path. Group by key, never by JSON.
;WITH ValidHistory AS
(
    SELECT r.AttemptId FROM #AFOld AS o
    JOIN dbo.FiscalAttemptRevision AS r ON r.AttemptId = o.AttemptId
    GROUP BY r.AttemptId, o.CurrentRevision
    HAVING MIN(r.Revision) = 0 AND MAX(r.Revision) = o.CurrentRevision
       AND o.CurrentRevision > 0
       AND COUNT_BIG(*) - 1 = o.CurrentRevision
       AND MAX(CASE WHEN r.Revision = 0 AND r.State = N'Prepared' THEN 0
                    WHEN r.Revision = o.CurrentRevision AND r.State = o.State THEN 0
                    WHEN r.Revision > 0 AND o.State = N'Rejected' AND
                         ((o.Family = 'Print' AND r.State IN (N'Dispatching', N'Unknown'))
                          OR (o.Family = 'Signing' AND r.State = N'Signing')
                          OR (o.Family = 'Cancellation' AND r.State = N'Sending')) THEN 0
                    ELSE 1 END) = 0
)
DELETE o FROM #AFOld AS o
WHERE NOT EXISTS (SELECT 1 FROM ValidHistory AS h WHERE h.AttemptId = o.AttemptId);

-- The frozen workflow can hold a signing request ID. It predates print jobs.
-- Restrict workflow inspection to the signing candidates.
DELETE o FROM #AFOld AS o
JOIN dbo.FiscalAttempt AS a ON a.AttemptId = o.AttemptId
JOIN dbo.FiscalAttempt AS k ON k.AttemptSequence = o.LastSeq
WHERE o.Family = 'Signing' AND
  (CONVERT(varbinary(2048), a.Scope) <> CONVERT(varbinary(2048), k.Scope)
   OR EXISTS (SELECT 1 FROM dbo.FiscalInvoiceWorkflow AS w
              WHERE o.DocumentKind = 1 AND w.InvoiceId = o.DocumentId
                AND CHARINDEX(CONVERT(varchar(36), o.AttemptId), CONVERT(varchar(max), w.Payload) COLLATE Latin1_General_CI_AS) > 0)
   OR EXISTS (SELECT 1 FROM dbo.FiscalDocumentWorkflow AS w
              WHERE w.DocumentKind = o.DocumentKind AND w.DocumentId = o.DocumentId
                AND CHARINDEX(CONVERT(varchar(36), o.AttemptId), CONVERT(varchar(max), w.Payload) COLLATE Latin1_General_CI_AS) > 0));

SELECT j.Family, j.Operation, j.State, COUNT_BIG(*) AS Attempts, COUNT_BIG(o.AttemptId) AS EligibleRows
FROM #AFJournal AS j LEFT JOIN #AFOld AS o ON o.AttemptSequence = j.AttemptSequence
GROUP BY j.Family, j.Operation, j.State
ORDER BY EligibleRows DESC, Attempts DESC;

DECLARE @Limit int, @Done int, @Take int, @Count int, @Revisions bigint, @Error nvarchar(1800);
SELECT @Limit = COUNT(*) FROM #AFOld;
IF @MaxRows > 0 AND @MaxRows < @Limit SET @Limit = @MaxRows;
SET @Done = 0;
SELECT @Limit AS RowsThisRun, @ApplyChanges AS ApplyChanges;

CREATE TABLE #AFBatch (AttemptId uniqueidentifier PRIMARY KEY, ExpectedRevision bigint NOT NULL);
BEGIN TRY
    WHILE @ApplyChanges = 1 AND @Done < @Limit
    BEGIN
        SET @Take = @Limit - @Done;
        IF @Take > @BatchSize SET @Take = @BatchSize;
        TRUNCATE TABLE #AFBatch;
        BEGIN TRANSACTION;

        -- Lock only the selected attempts, their successor, and the original
        -- print if applicable. The trusted self-FK prevents orphaned retries.
        ;WITH NextBatch AS
        (
            SELECT TOP (@Take) * FROM #AFOld ORDER BY AttemptSequence
        )
        INSERT #AFBatch (AttemptId, ExpectedRevision)
        SELECT o.AttemptId, o.CurrentRevision
        FROM NextBatch AS o
        JOIN dbo.FiscalAttempt AS a WITH (UPDLOCK, HOLDLOCK) ON a.AttemptId = o.AttemptId
        JOIN dbo.FiscalAttemptRevision AS r WITH (UPDLOCK, HOLDLOCK)
          ON r.AttemptId = a.AttemptId AND r.Revision = a.CurrentRevision
        JOIN dbo.FiscalAttempt AS k WITH (HOLDLOCK) ON k.AttemptSequence = o.LastSeq
        JOIN dbo.FiscalAttemptRevision AS kr WITH (HOLDLOCK)
          ON kr.AttemptId = k.AttemptId AND kr.Revision = k.CurrentRevision
        JOIN dbo.FiscalDocumentLease AS d WITH (UPDLOCK, HOLDLOCK)
          ON d.DocumentKind = a.DocumentKind AND d.DocumentId = a.DocumentId
        WHERE a.AttemptSequence = o.AttemptSequence AND a.AttemptSequence < k.AttemptSequence
          AND a.DocumentKind = o.DocumentKind AND a.DocumentId = o.DocumentId
          AND a.Family = o.Family AND a.Operation = o.Operation
          AND k.DocumentKind = a.DocumentKind AND k.DocumentId = a.DocumentId
          AND k.Family = a.Family AND k.Operation = a.Operation
          AND a.BlocksNewAttempt = 0 AND a.CurrentRevision = o.CurrentRevision AND r.State = o.State
          AND (a.OriginalAttemptId = o.OriginalAttemptId OR (a.OriginalAttemptId IS NULL AND o.OriginalAttemptId IS NULL))
          AND (a.Family <> 'Cancellation' OR a.OriginalAttemptId = k.OriginalAttemptId)
          AND (a.Family <> 'Signing' OR o.State <> N'Rejected' OR kr.State = N'Signed')
          AND (a.Family <> 'Print' OR EXISTS
              (SELECT 1 FROM dbo.FiscalAttempt AS firstJob WITH (HOLDLOCK)
               WHERE firstJob.AttemptSequence = o.FirstSeq AND firstJob.AttemptSequence < a.AttemptSequence
                 AND firstJob.DocumentKind = a.DocumentKind AND firstJob.DocumentId = a.DocumentId
                 AND firstJob.Family = 'Print'));

        SET @Count = @@ROWCOUNT;
        IF @Count <> @Take RAISERROR('The journal changed or a required document is missing.', 16, 1);
        SELECT @Revisions = SUM(ExpectedRevision + 1) FROM #AFBatch;
        DELETE r FROM dbo.FiscalAttemptRevision AS r JOIN #AFBatch AS b ON b.AttemptId = r.AttemptId;
        IF @@ROWCOUNT <> @Revisions RAISERROR('Unexpected revision count.', 16, 1);
        DELETE a FROM dbo.FiscalAttempt AS a JOIN #AFBatch AS b ON b.AttemptId = a.AttemptId;
        IF @@ROWCOUNT <> @Count RAISERROR('Unexpected attempt count.', 16, 1);
        COMMIT TRANSACTION;

        SET @Done = @Done + @Count;
        RAISERROR('Committed %d of %d old failures.', 10, 1, @Done, @Limit) WITH NOWAIT;
        DELETE o FROM #AFOld AS o JOIN #AFBatch AS b ON b.AttemptId = o.AttemptId;
    END;
    SELECT @Done AS DeletedAttempts, name AS DataFile,
           (size - FILEPROPERTY(name,'SpaceUsed')) / 128.0 AS FreeDataMB
    FROM sys.database_files WHERE type = 0;
    DROP TABLE #AFBatch;
    DROP TABLE #AFOld;
    DROP TABLE #AFJournal;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    SET @Error = ERROR_MESSAGE();
    RAISERROR('Stopped. Earlier batches remain committed. Preview again. %s', 16, 1, @Error);
END CATCH;
