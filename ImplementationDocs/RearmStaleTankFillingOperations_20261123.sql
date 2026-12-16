/*
    Re-arms the two known stale tank-filling operations for manual completion.

    Safety properties:
    - Dry-run by default. Set @ApplyChanges to 1 only after reviewing both result sets.
    - Requires both expected operation rows to exist.
    - Stops on a saved operation ID, legacy filling ID, linked invoice line,
      or an unidentified legacy filling near the start of the operation.
    - Refuses unexpected operation states.
    - Does not delete operations, invoices, invoice lines, or tank fillings.
    - Preserves LastError for diagnosis.

    Stop ASFuelControl before applying this script. After committing, start the
    corrected application and use Finish for each restored tank operation.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @ApplyChanges bit = 0;
DECLARE @ExpectedOperationCount int = 2;
DECLARE @NeedsOperatorAction int = 4;
DECLARE @UpdatedUtc datetime = GETUTCDATE();

DECLARE @TargetOperations TABLE
(
    OperationId uniqueidentifier NOT NULL PRIMARY KEY
);

INSERT INTO @TargetOperations (OperationId)
VALUES
    ('160DC458-7C40-4B18-895C-74E379305913'),
    ('FD94E29A-4810-445D-A77C-879EBA132D71');

IF OBJECT_ID(N'dbo.TankFillingOperation', N'U') IS NULL
BEGIN
    THROW 51000, 'dbo.TankFillingOperation does not exist.', 1;
END;

IF OBJECT_ID(N'dbo.TankFilling', N'U') IS NULL
BEGIN
    THROW 51001, 'dbo.TankFilling does not exist.', 1;
END;

BEGIN TRY
    BEGIN TRANSACTION;

    CREATE TABLE #LockedTankFillingOperations
    (
        OperationId uniqueidentifier NOT NULL PRIMARY KEY,
        TankId uniqueidentifier NOT NULL,
        InvoiceLineId uniqueidentifier NULL,
        DeliveryStarted datetime NULL,
        PreviousState int NOT NULL,
        LastError nvarchar(2000) NULL,
        PreviousUpdatedUtc datetime NULL
    );

    INSERT INTO #LockedTankFillingOperations
    (
        OperationId,
        TankId,
        InvoiceLineId,
        DeliveryStarted,
        PreviousState,
        LastError,
        PreviousUpdatedUtc
    )
    SELECT
        operation.OperationId,
        operation.TankId,
        operation.InvoiceLineId,
        operation.DeliveryStarted,
        operation.State,
        operation.LastError,
        operation.UpdatedUtc
    FROM dbo.TankFillingOperation AS operation WITH (UPDLOCK, HOLDLOCK)
    INNER JOIN @TargetOperations AS target ON target.OperationId = operation.OperationId;

    IF (SELECT COUNT(1) FROM #LockedTankFillingOperations) <> @ExpectedOperationCount
    BEGIN
        THROW 51002, 'One or more expected stale operations are missing. No changes were made.', 1;
    END;

    IF EXISTS
    (
        SELECT 1
        FROM #LockedTankFillingOperations
        WHERE PreviousState NOT IN (3, 4)
    )
    BEGIN
        THROW 51003, 'An operation has an unexpected state. No changes were made.', 1;
    END;

    IF EXISTS
    (
        SELECT 1 FROM #LockedTankFillingOperations AS op
        INNER JOIN dbo.InvoiceLine AS line WITH (UPDLOCK, HOLDLOCK) ON line.InvoiceLineId = op.InvoiceLineId
        WHERE line.TankFillingId IS NOT NULL OR line.TankId <> op.TankId
    )
    BEGIN
        THROW 51006, 'The invoice line is already linked to a filling or belongs to another tank. Review before retrying.', 1;
    END;

    IF EXISTS (SELECT 1 FROM #LockedTankFillingOperations WHERE DeliveryStarted IS NULL OR DeliveryStarted < '20000101')
    BEGIN
        THROW 51007, 'A delivery start is missing. Completion cannot be checked against legacy fillings.', 1;
    END;

    -- Older installations do not yet have OperationId on the final filling.
    -- Compile this query against the installed schema, inside the same transaction.
    DECLARE @identity nvarchar(32) = CASE WHEN COL_LENGTH(N'dbo.TankFilling', N'OperationId') IS NULL
                                          THEN N'CAST(NULL AS uniqueidentifier)' ELSE N'f.OperationId' END;
    DECLARE @hasCandidate bit = 0;
    DECLARE @check nvarchar(max) = N'
        SELECT @found = 1 FROM #LockedTankFillingOperations AS op
        INNER JOIN dbo.TankFilling AS f WITH (UPDLOCK, HOLDLOCK)
        ON ' + @identity + N' = op.OperationId OR (' + @identity + N' IS NULL AND f.TankId = op.TankId
            AND f.TransactionTime BETWEEN DATEADD(second,-1,op.DeliveryStarted) AND DATEADD(second,1,op.DeliveryStarted));';
    EXEC sp_executesql @check, N'@found bit OUTPUT', @found = @hasCandidate OUTPUT;
    IF @hasCandidate = 1
    BEGIN
        THROW 51008, 'A saved operation or a possible legacy filling exists. Review the records before rearming.', 1;
    END;

    IF EXISTS
    (
        SELECT 1
        FROM dbo.TankFilling AS filling WITH (UPDLOCK, HOLDLOCK)
        INNER JOIN @TargetOperations AS target ON target.OperationId = filling.TankFillingId
    )
    BEGIN
        THROW 51004, 'A final TankFilling already exists for a target operation. No changes were made.', 1;
    END;

    SELECT
        N'Before' AS Snapshot,
        locked.OperationId,
        locked.TankId,
        locked.PreviousState AS State,
        locked.PreviousUpdatedUtc AS UpdatedUtc,
        locked.LastError
    FROM #LockedTankFillingOperations AS locked
    ORDER BY locked.OperationId;

    UPDATE operation
    SET
        operation.State = @NeedsOperatorAction,
        operation.UpdatedUtc = @UpdatedUtc
    FROM dbo.TankFillingOperation AS operation
    INNER JOIN @TargetOperations AS target ON target.OperationId = operation.OperationId;

    IF @@ROWCOUNT <> @ExpectedOperationCount
    BEGIN
        THROW 51005, 'The expected number of operations was not updated. No changes were made.', 1;
    END;

    SELECT
        CASE WHEN @ApplyChanges = 1 THEN N'After - pending commit' ELSE N'After - dry run only' END AS Snapshot,
        operation.OperationId,
        operation.TankId,
        operation.State,
        operation.UpdatedUtc,
        operation.LastError
    FROM dbo.TankFillingOperation AS operation
    INNER JOIN @TargetOperations AS target ON target.OperationId = operation.OperationId
    ORDER BY operation.OperationId;

    IF @ApplyChanges = 1
    BEGIN
        COMMIT TRANSACTION;
        PRINT 'Committed. Both operations are ready for operator-controlled recovery.';
    END;
    ELSE
    BEGIN
        ROLLBACK TRANSACTION;
        PRINT 'Dry run completed. No database changes were committed.';
        PRINT 'Set @ApplyChanges = 1 only after reviewing the Before and After result sets.';
    END;
    IF OBJECT_ID(N'tempdb..#LockedTankFillingOperations') IS NOT NULL
        DROP TABLE #LockedTankFillingOperations;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0
    BEGIN
        ROLLBACK TRANSACTION;
    END;

    THROW;
END CATCH;
