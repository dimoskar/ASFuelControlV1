using System;
using System.Collections.Generic;
using System.Threading;
using ASFuelControl.Common.Sales;
using ASFuelControl.Tank;
using ASFuelControl.VirtualDevices;

internal static class Program
{
    private static readonly List<TankFillingOperation> SavedOperations = new List<TankFillingOperation>();
    private static volatile TankFillingData completedFilling;
    private static bool failNextOperationSave;

    private static int Main(string[] args)
    {
        try
        {
            VerifyInitializationWaitsForDatabase();
            VerifyDeliveryAllocation();
            VerifyIdleEligibility();
            VerifyAvailableDeliveryVolume();
            VerifyDurableLifecycle();
            VerifyRestartRecovery();
            VerifyErrorRecoveryWithoutRestart();
            VerifyConcurrentCompletions();
            if (Array.IndexOf(args, "--database") >= 0)
                RecoveryDatabaseTests.Run();
            Console.WriteLine("Tank filling workflow tests passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void VerifyIdleEligibility()
    {
        var tank = CreateTank();
        foreach (ASFuelControl.Common.Enumerators.TankStatusEnum status in Enum.GetValues(typeof(ASFuelControl.Common.Enumerators.TankStatusEnum)))
        {
            tank.TankStatus = status;
            Assert(tank.CanStartWizardOperation == (status == ASFuelControl.Common.Enumerators.TankStatusEnum.Idle), "Unexpected eligibility for " + status);
        }
        tank.TankStatus = ASFuelControl.Common.Enumerators.TankStatusEnum.Idle;
        tank.FillingOperationId = Guid.NewGuid();
        Assert(!tank.CanStartWizardOperation, "An idle tank awaiting commit was available.");
    }

    private static void VerifyAvailableDeliveryVolume()
    {
        var tank = CreateTank();
        tank.TotalVolume = 10000m;
        tank.TitrimetryLevels = new[]
        {
            new VirtualTitrimetryLevel(4000m, 50m, 0m, 0m),
            new VirtualTitrimetryLevel(10000m, 100m, 0m, 0m)
        };
        tank.CurrentFuelLevel = 50m;
        tank.MaxHeight = 100m;
        Assert(tank.AvailableDeliveryVolume == 5500m, "Capacity must respect the 95% limit.");
        tank.MaxHeight = 90m;
        Assert(tank.AvailableDeliveryVolume == 4800m, "A lower calibrated fill height must take precedence.");
        tank.CurrentFuelLevel = 60m;
        Assert(tank.AvailableDeliveryVolume == 3600m, "Capacity must follow live fuel height.");
        tank.CurrentFuelLevel = 95m;
        Assert(tank.AvailableDeliveryVolume == 0m, "An overfull tank cannot provide negative space.");
        tank.TitrimetryLevels = null;
        Assert(tank.AvailableDeliveryVolume == 0m, "Missing calibration cannot provide space.");
    }

    private static void VerifyDeliveryAllocation()
    {
        decimal[] ambient = { 1495, 2501, 998 };
        decimal[] corrected = { 1502, 2508, 1000 };
        var shares = ASFuelControl.Data.Implementation.DeliveryAllocation.Split(5000, ambient);
        var normalized = ASFuelControl.Data.Implementation.DeliveryAllocation.Split(5010, corrected);
        Assert(shares[0] == 1496.80m && shares[0] + shares[1] + shares[2] == 5000m, "Ambient shares must reconcile.");
        Assert(normalized[0] == 1502 && normalized[1] == 2508 && normalized[2] == 1000, "15°C uses its own weights.");
        decimal[] equal = { 1, 0, 1, 1 };
        var residual = ASFuelControl.Data.Implementation.DeliveryAllocation.Split(1, equal);
        Assert(residual[1] == 0 && residual[0] + residual[2] + residual[3] == 1, "Rounding lost a centilitre.");
    }

    private static void VerifyInitializationWaitsForDatabase()
    {
        SavedOperations.Clear();
        completedFilling = null;
        VirtualTank tank = CreateTank();
        TankWorkFlow workflow = CreateWorkflow(tank);
        tank.InitializeFilling = true;
        failNextOperationSave = true;

        workflow.ValidateTransitions();
        Assert(tank.TankStatus == ASFuelControl.Common.Enumerators.TankStatusEnum.Idle, "The workflow advanced even though the operation could not be persisted.");
        Guid firstOperationId = workflow.CurrentFillingData.OperationId;

        workflow.ValidateTransitions();
        Assert(tank.TankStatus == ASFuelControl.Common.Enumerators.TankStatusEnum.FillingInit, "The initialization was not retried after the database recovered.");
        Assert(SavedOperations.Count == 1, "The retried operation was not persisted.");
        Assert(SavedOperations[0].OperationId == firstOperationId, "A retry changed the stable operation id.");
    }

    private static void VerifyDurableLifecycle()
    {
        SavedOperations.Clear();
        completedFilling = null;
        VirtualTank tank = CreateTank();
        TankWorkFlow workflow = CreateWorkflow(tank);

        tank.InitializeFilling = true;
        workflow.ValidateTransitions();
        Assert(tank.TankStatus == ASFuelControl.Common.Enumerators.TankStatusEnum.FillingInit, "The filling was not initialized.");
        Assert(SavedOperations.Count == 1, "The initialized operation was not persisted.");
        Guid operationId = SavedOperations[0].OperationId;
        Assert(operationId != Guid.Empty, "The filling operation id was not assigned.");
        Assert(SavedOperations[0].StartValues.FuelHeight == 100, "The immutable start level was not captured.");

        failNextOperationSave = true;
        workflow.ValidateTransitions();
        Assert(tank.TankStatus == ASFuelControl.Common.Enumerators.TankStatusEnum.Filling, "The filling did not become active.");
        TankFillingOperation operationBeforeRetry = LastOperation();
        Assert(operationBeforeRetry.State == TankFillingOperationState.Initialized, "A failed active-state write was reported as successful.");

        workflow.ValidateTransitions();
        TankFillingOperation activeOperation = LastOperation();
        Assert(activeOperation.State == TankFillingOperationState.Active, "The active state was not persisted.");

        tank.CurrentFuelLevel = 125;
        tank.ManualCompletionRequested = true;
        workflow.ValidateTransitions();
        Assert(tank.TankStatus == ASFuelControl.Common.Enumerators.TankStatusEnum.Waiting, "Manual completion did not enter waiting.");
        TankFillingOperation waitingOperation = LastOperation();
        Assert(waitingOperation.State == TankFillingOperationState.Waiting, "The waiting state was not persisted.");

        workflow.ValidateTransitions();
        Assert(tank.TankStatus == ASFuelControl.Common.Enumerators.TankStatusEnum.Idle, "The filling did not complete.");
        TankFillingOperation readyOperation = LastOperation();
        Assert(readyOperation.State == TankFillingOperationState.ReadyToComplete, "The ready state was not persisted before completion.");
        Assert(completedFilling != null, "The completed filling was not emitted.");
        Assert(completedFilling.OperationId == operationId, "The stable operation id changed during the workflow.");
        Assert(completedFilling.EndValues.FuelHeight == 125, "The completion snapshot was not captured.");
    }

    private static void VerifyRestartRecovery()
    {
        SavedOperations.Clear();
        completedFilling = null;
        Guid operationId = Guid.NewGuid();
        Guid tankId = Guid.NewGuid();
        TankFillingOperation operation = new TankFillingOperation();
        operation.OperationId = operationId;
        operation.TankId = tankId;
        operation.Mode = TankFillingData.DataModeEnum.Extraction;
        operation.State = TankFillingOperationState.Active;
        operation.Started = DateTime.Now.AddMinutes(-5);
        operation.DeliveryStarted = DateTime.Now.AddMinutes(-4);
        operation.StartValues = new ASFuelControl.Common.TankValues();
        operation.StartValues.FuelHeight = 80;
        operation.StartValues.CurrentTemperatur = 15;

        VirtualTank tank = CreateTank();
        tank.TankId = tankId;
        tank.CurrentFuelLevel = 95;
        TankWorkFlow workflow = CreateWorkflow(tank);
        workflow.RestoreOperation(operation);

        Assert(tank.FillingOperationRecoveryPending, "The restored operation was not exposed for recovery.");
        Assert(tank.TankStatus == ASFuelControl.Common.Enumerators.TankStatusEnum.FuelExtraction, "The active extraction state was not restored.");
        Assert(tank.LastFuelHeight == 80, "The persisted start level was not restored as the comparison baseline.");

        tank.ManualCompletionRequested = true;
        WaitForCompletedFilling();
        Assert(completedFilling != null, "The restored operation could not be completed manually.");
        Assert(completedFilling.OperationId == operationId, "Recovery did not preserve the stable operation id.");
    }

    private static void VerifyErrorRecoveryWithoutRestart()
    {
        SavedOperations.Clear();
        completedFilling = null;
        Guid operationId = Guid.NewGuid();
        Guid tankId = Guid.NewGuid();
        TankFillingOperation operation = new TankFillingOperation();
        operation.OperationId = operationId;
        operation.TankId = tankId;
        operation.Mode = TankFillingData.DataModeEnum.Filling;
        operation.State = TankFillingOperationState.NeedsOperatorAction;
        operation.Started = DateTime.Now.AddMinutes(-10);
        operation.DeliveryStarted = DateTime.Now.AddMinutes(-9);
        operation.StartValues = new ASFuelControl.Common.TankValues();
        operation.StartValues.FuelHeight = 100;
        operation.EndValues = new ASFuelControl.Common.TankValues();
        operation.EndValues.FuelHeight = 120;
        var exhausted = new OutOfMemoryException();
        var wrapped = new System.Reflection.TargetInvocationException(exhausted);
        bool memoryFailure = TankFillingOperation.IsMemoryFailure(wrapped);
        Assert(memoryFailure, "A wrapped allocation failure was not recognized.");
        operation.LastError = TankFillingOperation.MemoryFailureMessage;
        Assert(operation.RequiresManualMemoryRetry, "A stored allocation failure did not pause automatic completion.");

        VirtualTank tank = CreateTank();
        tank.TankId = tankId;
        tank.CurrentFuelLevel = 121;
        tank.ManualCompletionRequested = true;
        TankWorkFlow workflow = CreateWorkflow(tank);
        workflow.RestoreOperation(operation);

        Assert(tank.FillingOperationRecoveryPending, "The errored operation was not exposed for manual completion.");
        Assert(tank.FillingOperationHasError, "The errored operation was not marked as requiring operator action.");
        Assert(tank.TankStatus == ASFuelControl.Common.Enumerators.TankStatusEnum.Waiting, "The errored operation was not restored to a closable state.");
        Assert(!tank.ManualCompletionRequested, "The errored operation completed without an explicit operator action.");

        workflow.RestoreOperation(operation);
        Assert(!tank.ManualCompletionRequested, "A repeated error notification requested completion without an operator action.");
        tank.FillingOperationRecoveryPending = false;
        Assert(tank.FillingOperationHasError, "The simulated recovery flag divergence removed the operator-visible error state.");
        tank.ManualCompletionRequested = true;
        WaitForCompletedFilling();
        Assert(completedFilling != null, "The errored operation could not be completed without restarting.");
        Assert(completedFilling.OperationId == operationId, "Manual error recovery changed the stable operation id.");
        Assert(completedFilling.EndValues.FuelHeight == 120, "Manual error recovery did not preserve the stored end snapshot.");
        TankFillingOperation ready = LastOperation();
        Assert(ready.State == TankFillingOperationState.ReadyToComplete && !ready.RequiresManualMemoryRetry, "Manual recovery did not rearm the delivery.");
    }

    private static VirtualTank CreateTank()
    {
        VirtualTank tank = new VirtualTank();
        tank.TankId = Guid.NewGuid();
        tank.TankStatus = ASFuelControl.Common.Enumerators.TankStatusEnum.Idle;
        tank.ConnectedNozzles = new VirtualNozzle[0];
        tank.CurrentFuelLevel = 100;
        tank.CurrentWaterLevel = 2;
        tank.CurrentTemperature = 15;
        tank.LastFuelHeight = 100;
        tank.LastWaterHeight = 2;
        tank.LastTemperature = 15;
        tank.DeliveryTime = 60000;
        tank.LiterCheckTime = 60000;
        tank.IsLiterCheck = true;
        tank.TankValues = new ASFuelControl.Common.TankValues();
        tank.TankValues.FuelHeight = 100;
        tank.TankValues.WaterHeight = 2;
        tank.TankValues.CurrentTemperatur = 15;
        return tank;
    }

    private static void VerifyConcurrentCompletions()
    {
        var firstTank = CreateTank();
        var secondTank = CreateTank();
        var first = CreateWorkflow(firstTank);
        var second = CreateWorkflow(secondTank);
        using (var reachedPersistence = new Barrier(2))
        using (var finished = new CountdownEvent(2))
        {
            int failed = 0;
            void Persist(object sender, TankFillingEventArgs args)
            {
                var other = sender == first ? second : first;
                bool holdsWorkflow = Monitor.IsEntered(sender);
                bool bothArrived = reachedPersistence.SignalAndWait(5000);
                bool acquired = Monitor.TryEnter(other, 1000);
                if (acquired)
                    Monitor.Exit(other);
                if (holdsWorkflow || !bothArrived || !acquired)
                    Interlocked.Increment(ref failed);
                finished.Signal();
            }
            void RequestCompletion(TankWorkFlow workflow)
            {
                workflow.FillingCompleted += Persist;
                var operation = new TankFillingOperation
                {
                    OperationId = Guid.NewGuid(), TankId = workflow.Tank.TankId,
                    State = TankFillingOperationState.NeedsOperatorAction,
                    Mode = TankFillingData.DataModeEnum.Filling,
                    StartValues = new ASFuelControl.Common.TankValues { FuelHeight = 100 },
                    EndValues = new ASFuelControl.Common.TankValues { FuelHeight = 120 }
                };
                workflow.RestoreOperation(operation);
                workflow.Tank.ManualCompletionRequested = true;
            }
            RequestCompletion(first);
            RequestCompletion(second);
            bool bothFinished = finished.Wait(10000);
            Assert(bothFinished && failed == 0, "Concurrent completions retained a workflow lock during persistence.");
        }
    }

    private static TankWorkFlow CreateWorkflow(VirtualTank tank)
    {
        TankWorkFlow workflow = new TankWorkFlow(tank);
        workflow.FillingOperationChanged += WorkflowFillingOperationChanged;
        workflow.FillingCompleted += WorkflowFillingCompleted;
        workflow.Process.IsInitialized = true;
        return workflow;
    }

    private static void WorkflowFillingOperationChanged(object sender, TankFillingOperationEventArgs e)
    {
        if (failNextOperationSave)
        {
            failNextOperationSave = false;
            throw new InvalidOperationException("Simulated database timeout.");
        }
        if (e.ChangeType == TankFillingOperationChangeType.Save)
        {
            lock (SavedOperations)
                SavedOperations.Add(e.Operation);
        }
    }

    private static void WorkflowFillingCompleted(object sender, TankFillingEventArgs e)
    {
        completedFilling = e.Data;
    }

    private static TankFillingOperation LastOperation()
    {
        return SavedOperations[SavedOperations.Count - 1];
    }

    private static void WaitForCompletedFilling()
    {
        DateTime timeoutUtc = DateTime.UtcNow.AddSeconds(5);
        while (completedFilling == null && DateTime.UtcNow < timeoutUtc)
        {
            System.Threading.Thread.Sleep(10);
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
