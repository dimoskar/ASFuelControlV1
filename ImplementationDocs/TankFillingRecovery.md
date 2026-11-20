# Durable tank-filling workflow

Tank filling and extraction operations are persisted in `dbo.TankFillingOperation` from the moment the operator initializes them. The row contains a stable operation ID, tank and invoice references, immutable start measurements, end measurements when available, timestamps, and the current workflow state.

## State and commit rules

1. `Initialized` is saved before the workflow may leave the initialization transition.
2. `Active` and `Waiting` update the same row. One active operation per tank is enforced by a unique database constraint.
3. `ReadyToComplete` is saved with the end measurements before the workflow emits `FillingCompleted`.
4. The resulting `TankFilling` uses `OperationId` as `TankFillingId`. A retry therefore adopts the existing record instead of inserting a duplicate.
5. The operation row is deleted only after a fresh database context verifies the final `TankFilling`. Explicit cancellation also removes the initialized operation.

Each persistence attempt uses its own `DatabaseModel`; the controller's long-lived model is no longer shared with the background filling retry.

## Restart and operator recovery

At startup, the application loads the active operation for each tank and restores its workflow state and start-level baseline. The tank status is prefixed with `ΑΝΑΚΤΗΣΗ` and the end button is enabled. Pressing it asks for confirmation and records the current tank measurements as the end snapshot.

If the final insert previously failed, the row is marked `NeedsOperatorAction`. Automatic retries may still succeed from the disk queue, but the database row remains the authoritative recovery record. If no queue item remains after a crash, the restored operation can always be completed manually.

A final persistence error also reattaches the stored operation to the live workflow immediately. The tank is marked with `ΣΦΑΛΜΑ ΠΑΡΑΛΑΒΗΣ`, and the operator can retry manual completion without restarting the application. This path preserves the stored end snapshot and stable operation ID, so the retry cannot create a duplicate tank filling.

## Database migration

`UpdateDatabase69.sql` creates the operation table. Application workers do not start if this migration fails.
