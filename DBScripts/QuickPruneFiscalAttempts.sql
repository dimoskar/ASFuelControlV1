/*
  Emergency partial cleanup. Run this whole batch in a fresh SSMS window.
  Preview first. If you have a KeeperId from PruneDuplicateFiscalAttempts.sql,
  paste it below to target that group. Otherwise inspect the latest 1024 rows.
  No full history report or sort of all snapshots. Only a subset may match.
  Before applying, verify a restorable backup, stop writers including PrintAgent,
  and confirm these retry IDs and timestamps can be discarded. Set the database
  name and @ApplyChanges. Use a fresh preview to repeat or resume.
  A completed batch stays committed. Check Messages for progress and FreeDataMB
  for usable space. Stop the cause of the retries before resuming normal work.
*/
DECLARE @KeeperId uniqueidentifier, @BeforeSequence bigint, @MaxRows int;
SET @KeeperId = NULL;       -- Optional example: '11111111-2222-3333-4444-555555555555'
SET @BeforeSequence = NULL; -- Optional NextBeforeSequence for an older window
SET @MaxRows = 128;         -- Hard cap per run. Commits up to 16 per batch.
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
SET LOCK_TIMEOUT 3000;
IF ISNULL(@MaxRows, 0) NOT BETWEEN 1 AND 512 OR @BeforeSequence <= 0
BEGIN
    RAISERROR('Use 1 to 512 rows and a positive optional sequence.', 16, 1);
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

DECLARE @Kind int, @Doc uniqueidentifier, @Family varchar(24), @Op varchar(24),
        @Hash char(64), @KeeperSeq bigint, @NextBefore bigint;
IF @KeeperId IS NOT NULL
BEGIN
    SELECT @Kind = DocumentKind, @Doc = DocumentId, @Family = Family,
           @Op = Operation, @Hash = RequestSha256, @KeeperSeq = AttemptSequence
    FROM dbo.FiscalAttempt WHERE AttemptId = @KeeperId;
    IF @KeeperSeq IS NULL
    BEGIN
        RAISERROR('Keeper not found. Check the database and KeeperId.', 16, 1);
        RETURN;
    END;
END;

IF OBJECT_ID('tempdb..#QuickWindow') IS NOT NULL DROP TABLE #QuickWindow;
IF OBJECT_ID('tempdb..#QuickPairs') IS NOT NULL DROP TABLE #QuickPairs;
IF OBJECT_ID('tempdb..#QuickMatches') IS NOT NULL DROP TABLE #QuickMatches;

-- Select the window before reading revisions. Do not fetch any payloads here.
SELECT TOP (1024) AttemptSequence, AttemptId, DocumentKind, DocumentId,
       Family, Operation, RequestSha256, OriginalAttemptId, CurrentRevision, BlocksNewAttempt
INTO #QuickWindow
FROM dbo.FiscalAttempt
WHERE (@BeforeSequence IS NULL OR AttemptSequence < @BeforeSequence)
  AND (@KeeperId IS NULL OR (DocumentKind = @Kind AND DocumentId = @Doc AND Family = @Family
       AND Operation = @Op AND RequestSha256 = @Hash AND AttemptSequence < @KeeperSeq))
ORDER BY AttemptSequence DESC
OPTION (RECOMPILE);

SELECT @NextBefore = MIN(AttemptSequence) FROM #QuickWindow;
-- Use the requested keeper or the latest locally failed job in each matching
-- group. Differences in scope, format, binary request or outcomes are checked
-- below. A mismatch is skipped, never used as permission to delete.
;WITH Candidates AS
(
    SELECT w.AttemptId, w.AttemptSequence,
           COALESCE(@KeeperSeq, MAX(w.AttemptSequence) OVER
             (PARTITION BY w.DocumentKind, w.DocumentId, w.Family, w.Operation,
                           w.RequestSha256, w.OriginalAttemptId)) AS KeepSequence
    FROM #QuickWindow AS w
    JOIN dbo.FiscalAttemptRevision AS f ON f.AttemptId = w.AttemptId AND f.Revision = 1
    WHERE w.BlocksNewAttempt = 0 AND w.CurrentRevision = 1
      AND f.State = N'FailedBeforeDispatch'
      AND ((w.Family = 'Print' AND w.Operation IN ('Print', 'PrintTF2'))
           OR (w.Family = 'Signing' AND w.Operation = 'Sign' AND w.OriginalAttemptId IS NULL))
)
SELECT ROW_NUMBER() OVER (ORDER BY AttemptSequence DESC) AS Seq, AttemptId AS CandidateId, KeepSequence
INTO #QuickPairs FROM Candidates WHERE AttemptSequence < KeepSequence;

CREATE TABLE #QuickMatches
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
DECLARE @Matched int, @BatchBytes bigint, @Bytes bigint, @Started datetime, @ProgressMB int;
SET @Matched = 0;
SET @Bytes = 0;
SET @Started = GETDATE();
SET @Start = 0;
SET @Deleted = 0;

BEGIN TRY
    SELECT @Last = COUNT_BIG(*) FROM #QuickPairs;
    -- The time budget is checked between batches. A single query may take longer.
    WHILE @Start < @Last AND @Matched < @MaxRows AND @Bytes < 33554432
          AND DATEDIFF(second, @Started, GETDATE()) < 30
    BEGIN
        SET @End = @Start + CASE WHEN @MaxRows - @Matched < 16 THEN @MaxRows - @Matched ELSE 16 END;
        IF @ApplyChanges = 1
        BEGIN
            BEGIN TRANSACTION;
            -- Maintenance window only. Hold both tables stable through both deletes.
            SELECT TOP (1) @Locked = AttemptId FROM dbo.FiscalAttempt WITH (TABLOCKX, HOLDLOCK);
            SELECT TOP (1) @Locked = AttemptId FROM dbo.FiscalAttemptRevision WITH (TABLOCKX, HOLDLOCK);
        END;

        -- Recheck the live pair, including actual bytes and every revision.
        INSERT #QuickMatches (Seq, AttemptId, KeeperId, DocumentKind, DocumentId, Family, Operation, CreatedUtc, Bytes)
        SELECT q.Seq, a.AttemptId, k.AttemptId, a.DocumentKind, a.DocumentId, a.Family, a.Operation,
               a.CreatedUtc, DATALENGTH(a.RequestPayload)
        FROM #QuickPairs AS q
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
                          WHERE x.AttemptId = a.AttemptId AND x.Revision NOT IN (0, 1))
          AND NOT EXISTS (SELECT 1 FROM dbo.FiscalAttemptRevision AS x
                          WHERE x.AttemptId = k.AttemptId AND x.Revision NOT IN (0, 1))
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
            IF @BatchCount > 0
            BEGIN
                DELETE r FROM dbo.FiscalAttemptRevision AS r
                JOIN #QuickMatches AS m ON m.AttemptId = r.AttemptId
                WHERE m.Seq > @Start AND m.Seq <= @End;
                IF @@ROWCOUNT <> 2 * @BatchCount RAISERROR('Unexpected revision count.', 16, 1);

                DELETE a FROM dbo.FiscalAttempt AS a
                JOIN #QuickMatches AS m ON m.AttemptId = a.AttemptId
                WHERE m.Seq > @Start AND m.Seq <= @End;
                IF @@ROWCOUNT <> @BatchCount RAISERROR('Unexpected attempt count.', 16, 1);
            END;
            COMMIT TRANSACTION;
            SET @Deleted = @Deleted + @BatchCount;
        END;
        SET @Matched = @Matched + @BatchCount;
        SELECT @BatchBytes = ISNULL(SUM(Bytes), 0) FROM #QuickMatches WHERE Seq > @Start AND Seq <= @End;
        SET @Bytes = @Bytes + @BatchBytes;
        SET @ProgressMB = @Bytes / 1048576;
        RAISERROR('Matched %d attempts (%d whole MB of requests). Committed deletions %I64d.', 10, 1,
                  @Matched, @ProgressMB, @Deleted) WITH NOWAIT;
        SET @Start = @End;
    END;

    SELECT DB_NAME() AS DatabaseName, COUNT_BIG(*) AS EligibleAttempts, @Deleted AS DeletedAttempts,
           CASE WHEN @Start >= @Last THEN @NextBefore ELSE NULL END AS NextBeforeSequence,
           CASE WHEN @Start < @Last THEN 'Repeat this window' ELSE 'Window checked' END AS Progress,
           CAST(ISNULL(SUM(Bytes), 0) / 1048576.0 AS decimal(19,2)) AS EligibleRequestMB
    FROM #QuickMatches;
    SELECT DocumentKind, DocumentId, Family, Operation, KeeperId, COUNT_BIG(*) AS CopiesRemovedInApplyMode,
           CAST(SUM(Bytes) / 1048576.0 AS decimal(19,2)) AS RequestMB, MIN(CreatedUtc) AS OldestDuplicateUtc
    FROM #QuickMatches
    GROUP BY DocumentKind, DocumentId, Family, Operation, KeeperId ORDER BY SUM(Bytes) DESC;
    SELECT name AS DataFile, (size - FILEPROPERTY(name,'SpaceUsed')) / 128.0 AS FreeDataMB
    FROM sys.database_files WHERE type = 0;
    DROP TABLE #QuickMatches;
    DROP TABLE #QuickPairs;
    DROP TABLE #QuickWindow;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    SET @Error = ERROR_MESSAGE();
    RAISERROR('Stopped. Earlier batches remain committed. Preview again before retrying. %s', 16, 1, @Error);
END CATCH;
