using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ASFuelControl.WorkFlow;

namespace ASFuelControl.Tank
{
    public class TankWorkFlow : WorkFlow.IWorkFlow, ITankWorkFlow
    {
        public event EventHandler<AlarmRaisedEventArgs> AlarmRaised;
        public event EventHandler<QueryAlarmResolvedArgs> QueryAlarmResolved;
        public delegate bool StatusCheckDelegate(ASFuelControl.Common.Enumerators.TankStatusEnum status);

        #region Event Definitions

        public event EventHandler<TankFillingEventArgs> FillingCompleted;
        public event EventHandler<Common.Sales.TankFillingOperationEventArgs> FillingOperationChanged;
        public event EventHandler ProcessStateChanged;

        #endregion

        #region private variables

        private int errorCheckIndex = 0;
        private bool initialized = false;
        private DateTime lastSaleEnded;
        private ProcessState errorState = null;
        private ProcessState lowLevelState = null;
        private ProcessState highWaterState = null;
        private ProcessState offlineState = null;
        private ProcessState idleState = null;
        private ProcessState sallingState = null;
        private ProcessState levelDecreaseState = null;
        private ProcessState levelIncreaseState = null;
        private ProcessState extractionInitializedState = null;
        private ProcessState fillingInitializedState = null;
        private ProcessState extractionState = null;
        private ProcessState fillingState = null;
        private ProcessState waitingState = null;
        private System.Threading.Timer waitingTimer;
        private bool waitingElapsed = false;
        private DateTime deliveryStarted;
        private bool operationSyncPending;
        private Common.Sales.TankFillingOperationState pendingOperationState;

        #endregion

        #region public properties

        public Guid CurrentShiftId { set; get; }

        public bool IsInitialized
        {
            set
            {
                if (this.initialized == value)
                    return;
                this.initialized = value;

            }
            get { return this.initialized; }
        }

        public int LiterCheckTime { set; get; }

        public WorkFlow.WorkFlowProcess Process { set; get; }

        public VirtualDevices.VirtualTank Tank { set; get; }

        public Common.IController Controller { set; get; }

        public Common.Sales.TankFillingData CurrentFillingData { set; get; }

        public TimeSpan CurrentWaitingTime { set; get; }

        #endregion

        public TankWorkFlow(VirtualDevices.VirtualTank tank)
        {
            this.Process = new WorkFlow.WorkFlowProcess();
            this.Tank = tank;

            this.errorState = this.Process.AddProcessState("Error");
            this.lowLevelState = this.Process.AddProcessState("LowLevel");
            this.highWaterState = this.Process.AddProcessState("HighWater");
            this.offlineState = this.Process.AddProcessState("Offline");
            this.idleState = this.Process.AddProcessState("Idle");
            this.sallingState = this.Process.AddProcessState("Selling");
            this.levelDecreaseState = this.Process.AddProcessState("LevelDecrease");
            this.levelIncreaseState = this.Process.AddProcessState("LevelIncrease");
            this.extractionInitializedState = this.Process.AddProcessState("ExtractionInitialized");
            this.fillingInitializedState = this.Process.AddProcessState("FillingInitialized");
            this.extractionState = this.Process.AddProcessState("Extraction");
            this.fillingState = this.Process.AddProcessState("Filling");
            this.waitingState = this.Process.AddProcessState("Waiting");

            //Source State is Offline
            this.Process.AddProcessTransition(this.offlineState, this.idleState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsIdle), Common.Enumerators.TankStatusEnum.Idle);
            //this.Process.AddProcessTransition(this.offlineState, this.fillingState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsFilling), null);
            //this.Process.AddProcessTransition(this.offlineState, this.extractionState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsDraining), null);
            this.Process.AddProcessTransition(this.offlineState, this.levelIncreaseState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.QueryFilling), null);
            this.Process.AddProcessTransition(this.offlineState, this.levelDecreaseState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.QueryExtraction), null);

            //Source State is Idle
            this.Process.AddProcessTransition(this.idleState, this.sallingState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsOnSale), null);
            this.Process.AddProcessTransition(this.idleState, this.offlineState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsOffline), null);
            this.Process.AddProcessTransition(this.idleState, this.fillingInitializedState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.QueryFilling), null);
            this.Process.AddProcessTransition(this.idleState, this.extractionInitializedState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.QueryExtraction), null);
            this.Process.AddProcessTransition(this.sallingState, this.fillingState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.QueryFilling), null);
            this.Process.AddProcessTransition(this.idleState, this.fillingState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsIncreasing), null);
            this.Process.AddProcessTransition(this.idleState, this.extractionState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsDecreasing), null);

            this.Process.AddProcessTransition(this.lowLevelState, this.fillingInitializedState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.QueryFilling), null);
            this.Process.AddProcessTransition(this.highWaterState, this.extractionInitializedState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.QueryExtraction), null);

            //this.Process.AddProcessTransition(this.idleState, this.levelIncreaseState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsIncreasing), null);
            //this.Process.AddProcessTransition(this.idleState, this.levelDecreaseState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsDecreasing), null);

            //Source State is Salling
            this.Process.AddProcessTransition(this.sallingState, this.idleState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsIdle), null);

            //this.Process.AddProcessTransition(this.sallingState, this.fillingInitializedState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsIdle), null);

            //Source State is FillingInitialized
            this.Process.AddProcessTransition(this.fillingInitializedState, this.fillingState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsIncreasing), null);
            this.Process.AddProcessTransition(this.fillingInitializedState, this.waitingState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsManualCompletionRequested), null);
            this.Process.AddProcessTransition(this.fillingInitializedState, this.idleState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.CancelFilling), null);

            //Source State is ExtractionInitialized
            this.Process.AddProcessTransition(this.extractionInitializedState, this.extractionState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsDecreasing), null);
            this.Process.AddProcessTransition(this.extractionInitializedState, this.waitingState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsManualCompletionRequested), null);
            this.Process.AddProcessTransition(this.extractionInitializedState, this.idleState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.CancelExtraction), null);

            //Source State is LevelIncrease
            this.Process.AddProcessTransition(this.levelIncreaseState, this.fillingInitializedState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.QueryFilling), null);
            this.Process.AddProcessTransition(this.levelIncreaseState, this.idleState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsCorrectLevel), null);

            //Source State is LevelDecreaser
            this.Process.AddProcessTransition(this.levelDecreaseState, this.extractionInitializedState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.QueryExtraction), null);
            this.Process.AddProcessTransition(this.levelDecreaseState, this.idleState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsCorrectLevel), null);

            //Source State is other
            this.Process.AddProcessTransition(this.fillingState, this.waitingState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsFillingFinished), null);
            this.Process.AddProcessTransition(this.extractionState, this.waitingState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsExtractionFinished), null);
            this.Process.AddProcessTransition(this.waitingState, this.idleState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.IsWaitingFinished), null);
            //this.Process.AddProcessTransition(this.errorState, this.idleState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.HasNoAlerts), Common.Enumerators.TankStatusEnum.Idle);

            this.Process.AddProcessTransition(this.idleState, this.errorState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.HasAlerts), null);
            this.Process.AddProcessTransition(this.sallingState, this.errorState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.HasAlerts), null);
            this.Process.AddProcessTransition(this.errorState, this.idleState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.HasNoAlertsOffline), null);
            this.Process.AddProcessTransition(this.errorState, this.fillingInitializedState, new ASFuelControl.WorkFlow.WorkFlowProcess.ValidationkDelegate(this.QueryFilling), null);

            switch(this.Tank.TankStatus)
            {
                case Common.Enumerators.TankStatusEnum.Offline:
                    this.Process.CurrentState = this.offlineState;
                    break;
                case Common.Enumerators.TankStatusEnum.Filling:
                    this.Process.CurrentState = this.fillingState;
                    break;
                case Common.Enumerators.TankStatusEnum.FuelExtraction:
                    this.Process.CurrentState = this.extractionState;
                    break;
                case Common.Enumerators.TankStatusEnum.FuelExtractionInit:
                    this.Process.CurrentState = this.extractionInitializedState;
                    break;
                case Common.Enumerators.TankStatusEnum.FillingInit:
                    this.Process.CurrentState = this.fillingInitializedState;
                    break;
                case Common.Enumerators.TankStatusEnum.Waiting:
                    this.Process.CurrentState = this.waitingState;
                    break;
                case Common.Enumerators.TankStatusEnum.Idle:
                    this.Process.CurrentState = this.idleState;
                    break;
                default:
                    this.Process.CurrentState = this.offlineState;
                    break;
            }

            switch (this.Tank.PreviousStatus)
            {
                case Common.Enumerators.TankStatusEnum.Offline:
                    this.Process.PreviousState = this.offlineState;
                    break;
                case Common.Enumerators.TankStatusEnum.Filling:
                    this.Process.PreviousState = this.fillingState;
                    break;
                case Common.Enumerators.TankStatusEnum.FuelExtraction:
                    this.Process.PreviousState = this.extractionState;
                    break;
                case Common.Enumerators.TankStatusEnum.FuelExtractionInit:
                    this.Process.PreviousState = this.extractionInitializedState;
                    break;
                case Common.Enumerators.TankStatusEnum.FillingInit:
                    this.Process.PreviousState = this.fillingInitializedState;
                    break;
                case Common.Enumerators.TankStatusEnum.Waiting:
                    this.Process.PreviousState = this.waitingState;
                    break;
                case Common.Enumerators.TankStatusEnum.Idle:
                    this.Process.PreviousState = this.idleState;
                    break;
                default:
                    this.Process.PreviousState = this.offlineState;
                    break;
            }

            this.Tank.PropertyChanged += new System.ComponentModel.PropertyChangedEventHandler(Tank_PropertyChanged);
            this.Process.StateChanged += new EventHandler(Process_StateChanged);
        }

        public void ValidateTransitions()
        {
            ValidateTransitions(null);
        }

        private bool ValidateTransitions(Guid? manualOperationId)
        {
            Common.Sales.TankFillingData completed = null;
            lock (this)
            {
                if (manualOperationId.HasValue && (!this.Process.IsInitialized || !IsCompletionRequested(manualOperationId.Value)))
                    return false;
                if (!this.SynchronizePendingOperation())
                {
                    return true;
                }
                this.RecoverWaitingState();
                foreach (StateTransition transition in this.Process.Transitions)
                {
                    if (transition.SourceState != this.Process.CurrentState)
                        continue;
                    // Validation raises StateChanged synchronously and clears CurrentFillingData.
                    var finishing = transition.SourceState == this.waitingState && transition.TargetState == this.idleState ? this.CurrentFillingData : null;
                    if (!transition.ValidateTransition())
                        continue;
                    completed = finishing;
                    this.Process.PreviousState = transition.SourceState;
                    this.Process.CurrentState = transition.TargetState;
                    break;
                }
                this.Tank.HasChanges = false;
            }
            // The subscriber drains a shared queue and can acquire another tank's lock.
            if (completed != null && this.FillingCompleted != null)
            {
                var args = new TankFillingEventArgs(completed);
                this.FillingCompleted(this, args);
            }
            return true;
        }

        #region private methods

        private bool StatusCheck(object _status)
        {
            if (_status == null)
                return false;
            if (_status.GetType() != typeof(Common.Enumerators.TankStatusEnum))
                return false;
            Common.Enumerators.TankStatusEnum status = (Common.Enumerators.TankStatusEnum)_status;
            if (this.Tank.TankStatus == status)
                return true;
            return false;
        }

        private bool IsOnSale(object foo)
        {
            if (this.Process.CurrentState != sallingState && this.Process.CurrentState != this.idleState)
            {
                //foreach (VirtualDevices.VirtualNozzle nozzle in this.Tank.ConnectedNozzles)
                //{
                //    if (nozzle.HasOpenSales)
                //        return true;
                //}
                return false;
            }
            //if (this.Tank.TankDeliverySensed)
            //    return false;

            foreach (VirtualDevices.VirtualNozzle nozzle in this.Tank.ConnectedNozzles)
            {

                if (
                    (
                        nozzle.ParentDispenser.Status != Common.Enumerators.FuelPointStatusEnum.Idle ||
                        nozzle.ParentDispenser.Status != Common.Enumerators.FuelPointStatusEnum.Offline
                    ) && 
                    nozzle.ParentDispenser.ActiveNozzle == nozzle)
                {
                    return true;
                }
                //if (nozzle.HasOpenSales)
                //    return true;
            }
            return false;
        }

        private bool IsIdle(object _status)
        {
            if (this.Process.CurrentState == this.sallingState)
            {
                return !this.IsOnSale(false);
            }
            //if (this.Tank.Alerts.Length > 0 && !this.Tank.IsVirtualTank)
            //    return false;
            bool isIdle = this.Tank.TankStatus != Common.Enumerators.TankStatusEnum.Offline;
            if (this.Tank.IsVirtualTank)
                isIdle = true;
            return isIdle;
        }

        public void RestorePendingFillingDataFromTank()
        {
            lock (this)
            {
                if (this.Process.CurrentState != this.waitingState &&
                    this.Process.CurrentState != this.fillingState &&
                    this.Process.CurrentState != this.extractionState)
                    return;

                Common.Sales.TankFillingData.DataModeEnum mode = Common.Sales.TankFillingData.DataModeEnum.Filling;
                if (this.Process.CurrentState == this.extractionState || this.Process.PreviousState == this.extractionState)
                    mode = Common.Sales.TankFillingData.DataModeEnum.Extraction;

                if (this.CurrentFillingData == null)
                    this.CurrentFillingData = this.CreateCurrentFillingData(mode);

                if (this.Process.CurrentState == this.waitingState)
                    this.RestoreWaitingTimer();
            }
        }

        public void RestoreOperation(Common.Sales.TankFillingOperation operation)
        {
            if (operation == null)
            {
                throw new ArgumentNullException("operation");
            }
            if (operation.TankId != this.Tank.TankId)
            {
                throw new InvalidOperationException("The tank filling operation belongs to a different tank.");
            }

            lock (this)
            {
                string error = operation.LastError ?? string.Empty;
                int firstLineEnd = error.IndexOfAny(new[] { '\r', '\n' });
                this.Tank.FillingOperationErrorSummary = firstLineEnd < 0 ? error : error.Substring(0, firstLineEnd);
                bool operationAlreadyAttached = this.CurrentFillingData != null && this.CurrentFillingData.OperationId == operation.OperationId && this.Tank.FillingOperationRecoveryPending && this.Process.CurrentState == this.waitingState && operation.State == Common.Sales.TankFillingOperationState.NeedsOperatorAction;
                if (operationAlreadyAttached)
                {
                    this.Tank.FillingOperationHasError = true;
                    return;
                }
                this.CurrentFillingData = operation.ToFillingData();
                this.Tank.FillingOperationId = operation.OperationId;
                this.Tank.FillingOperationRecoveryPending = true;
                this.Tank.InvoiceLineId = operation.InvoiceLineId;
                this.Tank.InvoiceTypeId = operation.InvoiceTypeId;
                this.Tank.FillingFuelTypeId = operation.FuelTypeId;
                this.Tank.VehicleId = operation.VehicleId;
                this.Tank.IsLiterCheck = operation.IsLiterCheck;
                this.Tank.DeliveryStarted = operation.DeliveryStarted;
                this.Tank.WaitingStarted = operation.WaitingStarted;
                this.Tank.WaitingShouldEnd = operation.WaitingShouldEnd;
                if (operation.StartValues != null)
                {
                    this.Tank.FillingStartTankLevel = operation.StartValues.FuelHeight;
                    this.Tank.LastFuelHeight = operation.StartValues.FuelHeight;
                }

                bool isReady = operation.State == Common.Sales.TankFillingOperationState.ReadyToComplete;
                bool needsOperator = operation.State == Common.Sales.TankFillingOperationState.NeedsOperatorAction;
                this.Tank.FillingOperationHasError = needsOperator;
                this.Tank.ManualCompletionRequested = false;
                if (isReady || needsOperator || operation.State == Common.Sales.TankFillingOperationState.Waiting)
                {
                    this.Process.PreviousState = operation.Mode == Common.Sales.TankFillingData.DataModeEnum.Filling ? this.fillingState : this.extractionState;
                    this.Process.CurrentState = this.waitingState;
                    this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.Waiting;
                    if (needsOperator)
                    {
                        this.Tank.WaitingShouldEnd = DateTime.MinValue;
                        this.waitingElapsed = false;
                        this.RestoreWaitingTimer();
                    }
                    else
                    {
                        this.RestoreWaitingTimer();
                    }
                    if (isReady)
                    {
                        this.Tank.ManualCompletionRequested = true;
                    }
                    return;
                }

                if (operation.State == Common.Sales.TankFillingOperationState.Active)
                {
                    this.Process.CurrentState = operation.Mode == Common.Sales.TankFillingData.DataModeEnum.Filling ? this.fillingState : this.extractionState;
                    this.Tank.TankStatus = operation.Mode == Common.Sales.TankFillingData.DataModeEnum.Filling ? Common.Enumerators.TankStatusEnum.Filling : Common.Enumerators.TankStatusEnum.FuelExtraction;
                    return;
                }

                this.Process.CurrentState = operation.Mode == Common.Sales.TankFillingData.DataModeEnum.Filling ? this.fillingInitializedState : this.extractionInitializedState;
                this.Tank.TankStatus = operation.Mode == Common.Sales.TankFillingData.DataModeEnum.Filling ? Common.Enumerators.TankStatusEnum.FillingInit : Common.Enumerators.TankStatusEnum.FuelExtractionInit;
                this.Tank.InitializeFilling = operation.Mode == Common.Sales.TankFillingData.DataModeEnum.Filling;
                this.Tank.InitializeExtraction = operation.Mode == Common.Sales.TankFillingData.DataModeEnum.Extraction;
            }
        }

        public void AdoptPersistedOperation(Guid operationId)
        {
            lock (this)
            {
                if (this.Tank.FillingOperationId != operationId || (this.CurrentFillingData != null && this.CurrentFillingData.OperationId != operationId))
                {
                    return;
                }
                this.Tank.FillingOperationId = Guid.Empty;
                this.Tank.FillingOperationRecoveryPending = false;
                this.Tank.FillingOperationHasError = false;
                this.Tank.FillingOperationErrorSummary = string.Empty;
                if (this.CurrentFillingData == null)
                    return;
                if (this.waitingTimer != null)
                {
                    this.waitingTimer.Dispose();
                    this.waitingTimer = null;
                }
                this.Process.PreviousState = this.Process.CurrentState;
                this.Process.CurrentState = this.idleState;
                this.CurrentFillingData = null;
                this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.Idle;
                this.Tank.ManualCompletionRequested = false;
                this.Tank.FillingFinished = false;
                this.Tank.ExtractionFinished = false;
                this.Tank.InitializeFilling = false;
                this.Tank.InitializeExtraction = false;
                this.Tank.InvoiceLineId = Guid.Empty;
                this.Tank.InvoiceTypeId = Guid.Empty;
                this.Tank.FillingFuelTypeId = Guid.Empty;
                this.Tank.VehicleId = Guid.Empty;
                this.Tank.WaitingStarted = DateTime.MinValue;
                this.Tank.WaitingShouldEnd = DateTime.MinValue;
                this.waitingElapsed = false;
                this.operationSyncPending = false;
            }
        }

        private Common.Sales.TankFillingData CreateCurrentFillingData(Common.Sales.TankFillingData.DataModeEnum mode)
        {
            DateTime deliveryStarted = this.Tank.DeliveryStarted;
            if (deliveryStarted.Year < 2000)
                deliveryStarted = this.Tank.WaitingStarted;
            if (deliveryStarted.Year < 2000)
                deliveryStarted = DateTime.Now;

            Common.Sales.TankFillingData data = new Common.Sales.TankFillingData();
            data.OperationId = Guid.NewGuid();
            data.TankId = this.Tank.TankId;
            data.Mode = mode;
            data.InvoiceLineId = this.Tank.InvoiceLineId;
            data.InvoiceTypeId = this.Tank.InvoiceTypeId;
            data.FuelTypeId = this.Tank.FillingFuelTypeId;
            data.VehicelId = this.Tank.VehicleId;
            data.DeliveryStarted = deliveryStarted;
            data.StartValues = this.CreateTankValuesSnapshot(this.Tank.FillingStartTankLevel);
            return data;
        }

        private Common.TankValues CreateTankValuesSnapshot(decimal fuelHeight)
        {
            Common.TankValues values = new Common.TankValues();
            values.FuelHeight = fuelHeight;
            values.WaterHeight = this.Tank.CurrentWaterLevel;
            values.CurrentTemperatur = this.Tank.CurrentTemperature;
            values.LastMeasureTime = DateTime.Now;
            return values;
        }

        private Common.Sales.TankFillingOperation CreateOperation(Common.Sales.TankFillingOperationState state)
        {
            if (this.CurrentFillingData == null)
            {
                throw new InvalidOperationException("Tank filling operation data has not been initialized.");
            }

            Common.Sales.TankFillingOperation operation = new Common.Sales.TankFillingOperation();
            operation.OperationId = this.CurrentFillingData.OperationId;
            operation.TankId = this.CurrentFillingData.TankId;
            operation.Mode = this.CurrentFillingData.Mode;
            operation.State = state;
            operation.IsLiterCheck = this.Tank.IsLiterCheck;
            operation.InvoiceLineId = this.CurrentFillingData.InvoiceLineId;
            operation.InvoiceTypeId = this.CurrentFillingData.InvoiceTypeId;
            operation.FuelTypeId = this.CurrentFillingData.FuelTypeId;
            operation.VehicleId = this.CurrentFillingData.VehicelId;
            operation.StartValues = this.CurrentFillingData.StartValues;
            operation.EndValues = this.CurrentFillingData.EndValues;
            operation.Started = this.CurrentFillingData.StartValues == null ? DateTime.Now : this.CurrentFillingData.StartValues.LastMeasureTime;
            operation.DeliveryStarted = this.CurrentFillingData.DeliveryStarted;
            operation.WaitingStarted = this.Tank.WaitingStarted;
            operation.WaitingShouldEnd = this.Tank.WaitingShouldEnd;
            return operation;
        }

        private void PersistOperation(Common.Sales.TankFillingOperationState state)
        {
            Common.Sales.TankFillingOperation operation = this.CreateOperation(state);
            if (this.FillingOperationChanged == null)
            {
                throw new InvalidOperationException("No durable tank filling operation store is configured.");
            }
            Common.Sales.TankFillingOperationEventArgs eventArgs = new Common.Sales.TankFillingOperationEventArgs(operation, Common.Sales.TankFillingOperationChangeType.Save);
            this.FillingOperationChanged(this, eventArgs);
            this.Tank.FillingOperationId = operation.OperationId;
            this.operationSyncPending = false;
        }

        private void DeleteOperation()
        {
            if (this.CurrentFillingData == null || this.CurrentFillingData.OperationId == Guid.Empty)
            {
                return;
            }
            Common.Sales.TankFillingOperation operation = this.CreateOperation(Common.Sales.TankFillingOperationState.Initialized);
            if (this.FillingOperationChanged == null)
            {
                throw new InvalidOperationException("No durable tank filling operation store is configured.");
            }
            Common.Sales.TankFillingOperationEventArgs eventArgs = new Common.Sales.TankFillingOperationEventArgs(operation, Common.Sales.TankFillingOperationChangeType.Delete);
            this.FillingOperationChanged(this, eventArgs);
            this.Tank.FillingOperationId = Guid.Empty;
            this.Tank.FillingOperationRecoveryPending = false;
            this.Tank.FillingOperationHasError = false;
            this.CurrentFillingData = null;
        }

        private bool SynchronizePendingOperation()
        {
            if (!this.operationSyncPending)
            {
                return true;
            }
            try
            {
                this.PersistOperation(this.pendingOperationState);
                return true;
            }
            catch (Exception ex)
            {
                this.LogOperationFailure("Tank filling operation synchronization failed.", ex);
                return false;
            }
        }

        private void QueueOperationSynchronization(Common.Sales.TankFillingOperationState state)
        {
            this.pendingOperationState = state;
            this.operationSyncPending = true;
            try
            {
                this.PersistOperation(state);
            }
            catch (Exception ex)
            {
                this.LogOperationFailure("Tank filling operation state will be retried on the next workflow validation.", ex);
            }
        }

        private void LogOperationFailure(string message, Exception ex)
        {
            try
            {
                Common.Logger.Instance.Error(message);
                Common.Logger.Instance.Error(ex);
            }
            catch
            {
            }
        }

        private void RecoverWaitingState()
        {
            if (this.Process.CurrentState != this.waitingState)
                return;

            if (this.CurrentFillingData == null)
                this.RestorePendingFillingDataFromTank();

            if (this.Tank.WaitingShouldEnd.Year >= 2000 && this.Tank.WaitingShouldEnd <= DateTime.Now)
                this.waitingElapsed = true;
        }

        private void RestoreWaitingTimer()
        {
            if (this.waitingTimer != null)
            {
                this.waitingTimer.Dispose();
                this.waitingTimer = null;
            }

            if (this.Tank.WaitingShouldEnd.Year < 2000)
                return;

            TimeSpan remaining = this.Tank.WaitingShouldEnd.Subtract(DateTime.Now);
            if (remaining.TotalMilliseconds <= 0)
            {
                this.waitingElapsed = true;
                Common.Logger.Instance.Trace(string.Format("Tank {0} waiting period already elapsed; pending filling will complete on next validation.", this.Tank.TankNumber));
                return;
            }

            this.waitingElapsed = false;
            this.CurrentWaitingTime = remaining;
            int dueTime = remaining.TotalMilliseconds > int.MaxValue ? int.MaxValue : (int)remaining.TotalMilliseconds;
            this.waitingTimer = new System.Threading.Timer(new System.Threading.TimerCallback(this.WaitingElapsed), null, dueTime, System.Threading.Timeout.Infinite);
        }
        private bool IsOffline(object _status)
        {
            return this.Tank.TankStatus == Common.Enumerators.TankStatusEnum.Offline;
        }

        private bool IsFilling(object foo)
        {
            if (this.Tank.TankStatus == Common.Enumerators.TankStatusEnum.Filling)
                return true;
            return false;
        }

        private bool IsDraining(object foo)
        {
            if (this.Tank.TankStatus == Common.Enumerators.TankStatusEnum.FuelExtraction)
                return true;
            return false;
        }

        private bool IsDecreasing(object foo)
        {
            if (this.Process.CurrentState == this.idleState && this.Tank.ExtractingByError)
                return true;
            if (this.Process.CurrentState == this.idleState)
                return false;

            decimal currentVolume = this.Tank.GetTankVolume(this.Tank.CurrentFuelLevel);
            decimal lastVolume = this.Tank.GetTankVolume(this.Tank.LastFuelHeight);
            decimal currentNormalizedVol = this.Tank.NormalizeVolume(currentVolume, this.Tank.CurrentTemperature, this.Tank.CurrentDensity);
            decimal lastNormalizedVol = this.Tank.NormalizeVolume(lastVolume, this.Tank.LastTemperature, this.Tank.CurrentDensity);

            if (this.Tank.Alerts.Where(ta => ta.AlertType == Common.Enumerators.AlarmEnum.FuelDecrease).Count() > 0 && this.Process.CurrentState == this.extractionInitializedState)
            {
                return true;
            }

            if (currentNormalizedVol < lastNormalizedVol && lastNormalizedVol - currentNormalizedVol > 10)
                return true;
            return false;

            //decimal errorThreshhold = this.Tank.CalculateStatisticalErrors(this.Tank.CurrentFuelLevel);
            //if (Math.Abs(currentNormalizedVol - lastNormalizedVol) > errorThreshhold &&
            //    currentNormalizedVol < lastNormalizedVol &&
            //    (this.Process.CurrentState == this.idleState || this.Process.CurrentState == this.levelDecreaseState || this.Process.CurrentState == this.levelIncreaseState || this.Process.CurrentState == this.extractionInitializedState || 
            //    this.Process.CurrentState == this.lowLevelState))
            //    return true;

            //return false;
        }

        private bool IsIncreasing(object foo)
        {
            if (this.Process.CurrentState == this.idleState && this.Tank.FillingByError)
                return true;
            if (this.Process.CurrentState == this.idleState)
                return false;

            decimal currentVolume = this.Tank.GetTankVolume(this.Tank.CurrentFuelLevel);
            decimal lastVolume = this.Tank.GetTankVolume(this.Tank.LastFuelHeight);
            decimal currentNormalizedVol = this.Tank.NormalizeVolume(currentVolume, this.Tank.CurrentTemperature, this.Tank.CurrentDensity);
            decimal lastNormalizedVol = this.Tank.NormalizeVolume(lastVolume, this.Tank.LastTemperature, this.Tank.CurrentDensity);

            decimal errorThreshhold = this.Tank.CalculateStatisticalErrors(this.Tank.CurrentFuelLevel);

            if (this.Tank.IsLiterCheck && this.Process.CurrentState == this.fillingInitializedState)
            {
                return true;
            }

            //if (this.Tank.Alerts.Where(ta => ta.AlertType == Common.Enumerators.AlarmEnum.FuelIncrease).Count() > 0 && this.Process.CurrentState == this.fillingInitializedState)
            //{
            //    return true;
            //}

            if (currentNormalizedVol > lastNormalizedVol && currentNormalizedVol - lastNormalizedVol > 10)
                return true;

            
            return false;

            //if (Math.Abs(currentNormalizedVol - lastNormalizedVol) > errorThreshhold &&
            //    currentNormalizedVol > lastNormalizedVol &&
            //    (this.Process.CurrentState == this.idleState || this.Process.CurrentState == this.levelDecreaseState || this.Process.CurrentState == this.levelIncreaseState || this.Process.CurrentState == this.fillingInitializedState ||
            //    (this.Process.CurrentState == this.errorState && this.Tank.MinHeight < this.Tank.CurrentFuelLevel) || this.Process.CurrentState == this.lowLevelState))
            //    return true;

            ////if (this.Process.CurrentState == this.errorState && this.Tank.MinHeight >= this.Tank.CurrentFuelLevel)
            ////    return true;

            //return false;
        }

        private bool QueryFilling(object foo)
        {
            bool currentState = (this.Process.CurrentState == this.idleState || 
                this.Process.CurrentState == this.levelIncreaseState || 
                this.Process.CurrentState == this.lowLevelState ||
                (
                    this.Process.CurrentState == this.sallingState && this.Tank.IsLiterCheck
                ) || 
                this.Process.CurrentState == this.errorState || 
                this.Process.CurrentState == this.levelIncreaseState || 
                this.Process.CurrentState == this.offlineState);

            bool ret = this.Tank.InitializeFilling && currentState;
            if (ret)
            {
                this.Tank.FillingStartTankLevel = this.Tank.CurrentFuelLevel;
                if (this.CurrentFillingData == null)
                {
                    this.CurrentFillingData = this.CreateCurrentFillingData(Common.Sales.TankFillingData.DataModeEnum.Filling);
                }
                this.PersistOperation(Common.Sales.TankFillingOperationState.Initialized);
            }
            return ret;
        }

        private bool CancelFilling(object foo)
        {
            bool cancel = !this.Tank.InitializeFilling;
            if (cancel)
            {
                this.DeleteOperation();
            }
            return cancel;
        }

        private bool QueryExtraction(object foo)
        {
            bool correntState = (this.Process.CurrentState == this.idleState || this.Process.CurrentState == this.levelDecreaseState || this.Process.CurrentState == this.highWaterState);
            bool ret = this.Tank.InitializeExtraction && correntState;
            if (ret)
            {
                this.Tank.FillingStartTankLevel = this.Tank.CurrentFuelLevel;
                if (this.CurrentFillingData == null)
                {
                    this.CurrentFillingData = this.CreateCurrentFillingData(Common.Sales.TankFillingData.DataModeEnum.Extraction);
                }
                this.PersistOperation(Common.Sales.TankFillingOperationState.Initialized);
            }
            return ret;
        }

        private bool CancelExtraction(object foo)
        {
            bool cancel = !this.Tank.InitializeExtraction;
            if (cancel)
            {
                this.DeleteOperation();
            }
            return cancel;
        }

        private bool IsFillingFinished(object foo)
        {
            return this.Tank.FillingFinished || this.Tank.ManualCompletionRequested;
        }

        private bool IsExtractionFinished(object foo)
        {
            return this.Tank.ExtractionFinished || this.Tank.ManualCompletionRequested;
        }

        private bool IsManualCompletionRequested(object foo)
        {
            return this.Tank.ManualCompletionRequested;
        }

        private bool IsCorrectLevel(object foo)
        {
            if (this.Tank.IsVirtualTank)
                return true;
            if (this.IsIncreasing(null) || this.IsDecreasing(null))
                return false;
            return true;
        }

        private bool IsWaitingFinished(object foo)
        {
            if (this.Process.CurrentState == this.waitingState &&
                this.Tank.WaitingShouldEnd.Year >= 2000 &&
                this.Tank.WaitingShouldEnd <= DateTime.Now)
                this.waitingElapsed = true;
            bool shouldComplete = this.waitingElapsed || this.Tank.ManualCompletionRequested;
            if (!shouldComplete)
            {
                return false;
            }
            if (this.CurrentFillingData.EndValues == null)
            {
                this.CurrentFillingData.EndValues = this.CreateTankValuesSnapshot(this.Tank.CurrentFuelLevel);
            }
            this.PersistOperation(Common.Sales.TankFillingOperationState.ReadyToComplete);
            return true;
        }

        private bool HasNoAlerts(object foo)
        {
            return !this.HasAlerts();
        }

        private bool HasAlerts(object foo)
        {
            return this.HasAlerts();
        }

        private bool HasNoAlertsOffline(object foo)
        {
            return !this.HasAlerts() && this.Tank.TankStatus != Common.Enumerators.TankStatusEnum.Offline;
        }

        private bool HasAlerts()
        {
            if (Tank.Alerts.Length > 0)
                return true;
            return false;
            //if (this.Tank.IsVirtualTank)
            //    return false;
            //if (this.Tank.TankStatus == Common.Enumerators.TankStatusEnum.Offline)
            //{
            //    VirtualDevices.VirtualTankAlarm alarm = new VirtualDevices.VirtualTankAlarm();
            //    alarm.AlarmTime = DateTime.Now;
            //    alarm.AlarmType = VirtualDevices.VirtualTankAlarm.TankAlarmEnum.TankOffline;
            //    alarm.DeviceId = this.Tank.TankId;
            //    alarm.MessageText = "Δεξαμενή Εκτός Λειτουργίας";

            //    if (this.AlarmRaised != null)
            //        this.AlarmRaised(this, new AlarmRaisedEventArgs(alarm));
                
                
            //    return false;
            //}

            //if (this.Tank.TankStatus == Common.Enumerators.TankStatusEnum.FuelExtraction || this.Tank.TankStatus == Common.Enumerators.TankStatusEnum.Filling || this.Tank.TankStatus == Common.Enumerators.TankStatusEnum.Waiting)
            //{
            //    return false;
            //}

            //bool alarmSuspected = false;
            //ProcessState nextState = null;
            //if (this.Tank.TankStatus == Common.Enumerators.TankStatusEnum.Idle || this.Tank.TankStatus == Common.Enumerators.TankStatusEnum.Error)
            //{
            //    decimal errorThreshhold = this.Tank.CalculateStatisticalErrors(this.Tank.CurrentFuelLevel);
            //    errorThreshhold = (errorThreshhold * 3);/// this.Tank.AlarmThreshold) * 2;
            //    //if (this.Tank.LastSalesVolumeDifference > Math.Abs(errorThreshhold) && Math.Abs(errorThreshhold) > 0)
            //    //{
            //    //    //VirtualDevices.VirtualTankAlarm alarm = new VirtualDevices.VirtualTankAlarm();
            //    //    //alarm.AlarmTime = DateTime.Now;
            //    //    //alarm.AlarmType = VirtualDevices.VirtualTankAlarm.TankAlarmEnum.GaugeStuck;
            //    //    //alarm.DeviceId = this.Tank.TankId;
            //    //    //alarm.MessageText = "Κολλημένη βέργα δεξαμενής";
            //    //    //alarm.AddData("Error Allowed", Math.Abs(errorThreshhold).ToString());
            //    //    //alarm.AddData("Volume Diference", this.Tank.LastSalesVolumeDifference.ToString());

            //    //    //if (this.AlarmRaised != null)
            //    //    //    this.AlarmRaised(this, new AlarmRaisedEventArgs(alarm));
            //    //    //nextState = this.errorState;

            //    //    VirtualDevices.VirtualTankAlarm alarm = new VirtualDevices.VirtualTankAlarm();
            //    //    alarm.AlarmTime = DateTime.Now;
            //    //    alarm.AlarmType = VirtualDevices.VirtualTankAlarm.TankAlarmEnum.LeavelIncrease;
            //    //    alarm.DeviceId = this.Tank.TankId;
            //    //    alarm.MessageText = "Αδικαιολόγητη αύξηση καυσίμου (Πιθανώς κολλημένη βέργα)";
            //    //    alarm.AddData("CurrentFuelLevel", this.Tank.CurrentFuelLevel.ToString("N2"));
            //    //    alarm.AddData("LastFuelLevel", this.Tank.LastFuelHeight.ToString("N2"));
            //    //    alarm.AddData("CurrentTemperature", this.Tank.CurrentTemperature.ToString("N1"));
            //    //    alarm.AddData("LastTemperature", this.Tank.LastTemperature.ToString("N1"));

            //    //    if (this.AlarmRaised != null)
            //    //        this.AlarmRaised(this, new AlarmRaisedEventArgs(alarm));
            //    //    nextState = this.levelIncreaseState;
            //    //    this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.LevelIncrease;

            //    //}
            //}
            //if (this.Tank.CurrentFuelLevel > this.Tank.MaxHeight)
            //{   
            //    VirtualDevices.VirtualTankAlarm alarm = new VirtualDevices.VirtualTankAlarm();
            //    alarm.AlarmTime = DateTime.Now;
            //    alarm.AlarmType = VirtualDevices.VirtualTankAlarm.TankAlarmEnum.MaxHeight;
            //    alarm.DeviceId = this.Tank.TankId;
            //    alarm.MessageText = "Υψηλή Στάθμη Καυσίμου";
            //    alarm.AddData("CurrentFuelLevel", this.Tank.CurrentFuelLevel.ToString());
            //    alarm.AddData("MaxHeight", this.Tank.MaxHeight.ToString());

            //    if(this.AlarmRaised != null)
            //        this.AlarmRaised(this, new AlarmRaisedEventArgs(alarm));
            //    nextState = this.errorState;
            //    this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.Error;
            //}
            //else if (this.Tank.CurrentFuelLevel < this.Tank.MinHeight && (this.Process.CurrentState == this.idleState || this.Process.CurrentState == this.sallingState || this.Process.CurrentState == this.lowLevelState))
            //{
            //    VirtualDevices.VirtualTankAlarm alarm = new VirtualDevices.VirtualTankAlarm();
            //    alarm.AlarmTime = DateTime.Now;
            //    alarm.AlarmType = VirtualDevices.VirtualTankAlarm.TankAlarmEnum.MinHeight;
            //    alarm.DeviceId = this.Tank.TankId;
            //    alarm.MessageText = "Χαμηλή Στάθμη Καυσίμου";

            //    alarm.AddData("CurrentFuelLevel", this.Tank.CurrentFuelLevel.ToString());
            //    alarm.AddData("MinHeight", this.Tank.MinHeight.ToString());
            //    if(this.AlarmRaised != null)
            //        this.AlarmRaised(this, new AlarmRaisedEventArgs(alarm));
            //    nextState = this.lowLevelState;
            //    this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.LowLevel;
            //}
            //else if(this.Tank.CurrentWaterLevel > this.Tank.MaxWaterHeight)
            //{
            //    VirtualDevices.VirtualTankAlarm alarm = new VirtualDevices.VirtualTankAlarm();
            //    alarm.AlarmTime = DateTime.Now;
            //    alarm.AlarmType = VirtualDevices.VirtualTankAlarm.TankAlarmEnum.WaterTooHeight;
            //    alarm.DeviceId = this.Tank.TankId;
            //    alarm.MessageText = "Υψηλή Στάθμη Νερού";
            //    alarm.AddData("CurrentWaterLevel", this.Tank.CurrentWaterLevel.ToString());
            //    alarm.AddData("MaxWaterHeight", this.Tank.MaxWaterHeight.ToString());
            //    if(this.AlarmRaised != null)
            //        this.AlarmRaised(this, new AlarmRaisedEventArgs(alarm));
            //    nextState = this.highWaterState;
            //    this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.HighWaterLevel;
            //}
            //if (this.IsIncreasing(null) && this.Process.CurrentState != this.fillingInitializedState && this.Process.CurrentState != this.fillingState)
            //{
            //    if (errorCheckIndex < 3)
            //    {
            //        errorCheckIndex++;
            //        alarmSuspected = true;
            //    }
            //    else
            //    {
            //        errorCheckIndex = 0;
            //        VirtualDevices.VirtualTankAlarm alarm = new VirtualDevices.VirtualTankAlarm();
            //        alarm.AlarmTime = DateTime.Now;
            //        alarm.AlarmType = VirtualDevices.VirtualTankAlarm.TankAlarmEnum.LeavelIncrease;
            //        alarm.DeviceId = this.Tank.TankId;
            //        alarm.MessageText = "Αδικαιολόγητη αύξηση καυσίμου";
            //        alarm.AddData("CurrentFuelLevel", this.Tank.CurrentFuelLevel.ToString("N2"));
            //        alarm.AddData("LastFuelLevel", this.Tank.LastFuelHeight.ToString("N2"));
            //        alarm.AddData("CurrentTemperature", this.Tank.CurrentTemperature.ToString("N1"));
            //        alarm.AddData("LastTemperature", this.Tank.LastTemperature.ToString("N1"));
            //        if (this.AlarmRaised != null)
            //            this.AlarmRaised(this, new AlarmRaisedEventArgs(alarm));
            //        nextState = this.levelIncreaseState;
            //        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.LevelIncrease;
            //    }
            //}
            //if (this.IsDecreasing(null) && this.Process.CurrentState != this.extractionInitializedState && this.Process.CurrentState != this.extractionState
            //    && this.Process.CurrentState != sallingState)
            //{
            //    if (errorCheckIndex < 3)
            //    {
            //        errorCheckIndex++;
            //        alarmSuspected = true;
            //    }
            //    else
            //    {
            //        errorCheckIndex = 0;
            //        VirtualDevices.VirtualTankAlarm alarm = new VirtualDevices.VirtualTankAlarm();
            //        alarm.AlarmTime = DateTime.Now;
            //        alarm.AlarmType = VirtualDevices.VirtualTankAlarm.TankAlarmEnum.LevelDecrease;
            //        alarm.DeviceId = this.Tank.TankId;
            //        alarm.MessageText = "Αδικαιολόγητη μείωση καυσίμου";
            //        alarm.AddData("CurrentFuelLevel", this.Tank.CurrentFuelLevel.ToString("N2"));
            //        alarm.AddData("LastFuelLevel", this.Tank.LastFuelHeight.ToString("N2"));
            //        alarm.AddData("CurrentTemperature", this.Tank.CurrentTemperature.ToString("N1"));
            //        alarm.AddData("LastTemperature", this.Tank.LastTemperature.ToString("N1"));

            //        if (this.AlarmRaised != null)
            //            this.AlarmRaised(this, new AlarmRaisedEventArgs(alarm));
            //        nextState = this.levelDecreaseState;
            //        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.LevelDecrease;
            //    }
            //}
            //if (!alarmSuspected)
            //    errorCheckIndex = 0;

            //if (nextState != null || (nextState == errorState || nextState == lowLevelState || nextState == levelDecreaseState || nextState == levelIncreaseState || nextState == highWaterState))
            //{
            //    this.Process.PreviousState = Process.CurrentState;
            //    this.Process.CurrentState = nextState;
            //    switch (nextState.Name)
            //    {
            //        case "LevelDecrease":
            //            this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.LevelDecrease;
            //            break;
            //        case "LevelIncrease":
            //            this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.LevelIncrease;
            //            break;
            //        case "Error":
            //            this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.Error;
            //            break;
            //        case "LowLevel":
            //            this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.LowLevel;
            //            break;
            //        case "HighWater":
            //            this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.HighWaterLevel;
            //            break;

            //    }
            //    return true;
            //}
            //if (this.Tank.TankStatus == Common.Enumerators.TankStatusEnum.Offline && this.Tank.PreviousStatus != Common.Enumerators.TankStatusEnum.Offline)
            //{
            //    VirtualDevices.VirtualTankAlarm alarm = new VirtualDevices.VirtualTankAlarm();
            //    alarm.AlarmTime = DateTime.Now;
            //    alarm.AlarmType = VirtualDevices.VirtualTankAlarm.TankAlarmEnum.TankOffline;
            //    alarm.DeviceId = this.Tank.TankId;
            //    alarm.MessageText = "Αποσύνδεση Δεξαμενής";
                
            //    if (this.AlarmRaised != null)
            //        this.AlarmRaised(this, new AlarmRaisedEventArgs(alarm));
            //}
            //if (this.Tank.TankStatus == Common.Enumerators.TankStatusEnum.Error)
            //{
            //    if (this.IsOnSale(null))
            //        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.Selling;
            //    else
            //        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.Idle;
            //}
            //return false;
        }

        private void WaitingElapsed(object foo)
        {
            lock (this)
            {
                this.waitingElapsed = true;
            }
        }

        #endregion

        #region public Methods

        public void SetValues(object _values)
        {
            Common.TankValues values = _values as Common.TankValues;
            
            if (values.CurrentTemperatur != Tank.CurrentTemperature)
                this.Tank.CurrentTemperature = values.CurrentTemperatur;
            //if (Math.Abs(values.FuelHeight + this.Tank.FuelOffset - Tank.CurrentFuelLevel) > (decimal)0.01)
            //    this.Tank.CurrentFuelLevel = values.FuelHeight + this.Tank.FuelOffset;
            //if (Math.Abs(values.FuelHeight - Tank.CurrentFuelLevel) > 0)
            this.Tank.CurrentFuelLevel = values.FuelHeight + this.Tank.FuelOffset;
            if (values.WaterHeight != Tank.CurrentWaterLevel)
                this.Tank.CurrentWaterLevel = values.WaterHeight + this.Tank.WaterOffset;
        }

        #endregion

        #region Events

        void Process_StateChanged(object sender, EventArgs e)
        {
            try
            {
                if (this.Process.CurrentState == this.idleState)
                {
                    if (this.Process.PreviousState == this.sallingState)
                    {
                        lastSaleEnded = DateTime.Now;
                    }
                    bool hasChanges = this.Tank.HasChanges;
                    this.Tank.ExtractionFinished = false;
                    this.Tank.FillingFinished = false;
                    this.Tank.InitializeExtraction = false;
                    this.Tank.InitializeFilling = false;
                    this.Tank.FillingByError = false;
                    this.Tank.ExtractingByError = false;
                    this.Tank.HasChanges = hasChanges;
                    this.Tank.IsLiterCheck = false;
                    if (this.Tank.CurrentFuelLevel > 0)
                        this.Tank.LastCalculatedStart = this.Tank.CurrentFuelLevel;
                    if (this.Process.PreviousState == this.waitingState)
                    {
                        try
                        {
                            if (this.FillingCompleted != null)
                            {
                                if (this.CurrentFillingData.StartValues == null)
                                {
                                    this.CurrentFillingData.StartValues = new Common.TankValues() { FuelHeight = this.Tank.FillingStartTankLevel };
                                }
                                if (this.CurrentFillingData.EndValues == null)
                                {
                                    this.CurrentFillingData.EndValues = this.CreateTankValuesSnapshot(this.Tank.CurrentFuelLevel);
                                }
                            }
                            this.CurrentFillingData = null;
                            this.Tank.InvoiceTypeId = Guid.Empty;
                            this.Tank.VehicleId = Guid.Empty;
                            this.Tank.FillingFuelTypeId = Guid.Empty;
                            this.Tank.InvoiceLineId = Guid.Empty;
                        }
                        catch (Exception ex)
                        {
                            string processDesc = this.Process.PreviousState.Name + " -> " + this.Process.CurrentState.Name;
                            try
                            {
                                var json = Newtonsoft.Json.JsonConvert.SerializeObject(this.CurrentFillingData);
                                Common.Logger.Instance.Error("CurrentFillingData : " + json);
                            }
                            catch (Exception exi)
                            {
                                Common.Logger.Instance.Error("CurrentFillingData Serialization Failed: " + exi.Message);
                            }
                            Common.Logger.Instance.Error("Exception on Transition: " + processDesc);
                            Common.Logger.Instance.Error(ex);
                            Common.Logger.Instance.Error(ex.StackTrace);
                            if (ex.InnerException != null)
                            {
                                Common.Logger.Instance.Error(ex.InnerException);
                                Common.Logger.Instance.Error(ex.InnerException.StackTrace);
                            }
                        }
                    }
                    this.Tank.WaitingStarted = DateTime.MinValue;
                    this.Tank.WaitingShouldEnd = DateTime.MinValue;
                    this.Tank.ManualCompletionRequested = false;

                }
                else if (this.Process.CurrentState == this.waitingState && (this.Process.PreviousState == this.fillingState || this.Process.PreviousState == this.fillingInitializedState))
                {
                    this.waitingElapsed = false;
                    if (this.CurrentFillingData == null)
                    {
                        this.CurrentFillingData = this.CreateCurrentFillingData(Common.Sales.TankFillingData.DataModeEnum.Filling);
                    }
                    this.Tank.WaitingStarted = DateTime.Now;
                    if (this.Tank.IsLiterCheck)
                    {
                        TimeSpan literCheckWaitingTime = TimeSpan.FromMilliseconds(this.Tank.LiterCheckTime);
                        this.CurrentWaitingTime = literCheckWaitingTime;
                        this.waitingTimer = new System.Threading.Timer(new System.Threading.TimerCallback(this.WaitingElapsed), null, this.Tank.LiterCheckTime, System.Threading.Timeout.Infinite);
                        this.Tank.WaitingShouldEnd = this.Tank.WaitingStarted.Add(literCheckWaitingTime);
                    }
                    else
                    {
                        TimeSpan deliveryWaitingTime = TimeSpan.FromMilliseconds(this.Tank.DeliveryTime);
                        this.CurrentWaitingTime = deliveryWaitingTime;
                        this.waitingTimer = new System.Threading.Timer(new System.Threading.TimerCallback(this.WaitingElapsed), null, this.Tank.DeliveryTime, System.Threading.Timeout.Infinite);
                        this.Tank.WaitingShouldEnd = this.Tank.WaitingStarted.Add(deliveryWaitingTime);
                    }

                }
                else if (this.Process.CurrentState == this.waitingState && (this.Process.PreviousState == this.extractionState || this.Process.PreviousState == this.extractionInitializedState))
                {
                    this.waitingElapsed = false;
                    if (this.CurrentFillingData == null)
                    {
                        this.CurrentFillingData = this.CreateCurrentFillingData(Common.Sales.TankFillingData.DataModeEnum.Extraction);
                    }
                    this.Tank.WaitingStarted = DateTime.Now;
                    TimeSpan deliveryWaitingTime = TimeSpan.FromMilliseconds(this.Tank.DeliveryTime);
                    this.CurrentWaitingTime = deliveryWaitingTime;
                    this.waitingTimer = new System.Threading.Timer(new System.Threading.TimerCallback(this.WaitingElapsed), null, this.Tank.DeliveryTime, System.Threading.Timeout.Infinite);
                    this.Tank.WaitingShouldEnd = this.Tank.WaitingStarted.Add(deliveryWaitingTime);
                }
                else if (this.Process.CurrentState == this.errorState)
                {
                    this.Tank.TankStatus = this.Tank.ErrorStatus;
                }
                switch (this.Process.CurrentState.Name)
                {
                    case "Offline":
                        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.Offline;
                        break;
                    case "Idle":
                        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.Idle;
                        break;
                    case "Selling":
                        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.Selling;
                        break;
                    case "FillingInitialized":
                        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.FillingInit;

                        break;
                    case "Filling":
                        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.Filling;
                        this.deliveryStarted = DateTime.Now;
                        this.Tank.DeliveryStarted = this.deliveryStarted;
                        if (this.CurrentFillingData != null)
                        {
                            this.CurrentFillingData.DeliveryStarted = this.deliveryStarted;
                        }
                        break;
                    case "Waiting":
                        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.Waiting;
                        break;
                    case "ExtractionInitialized":
                        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.FuelExtractionInit;
                        break;
                    case "Extraction":
                        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.FuelExtraction;
                        this.deliveryStarted = DateTime.Now;
                        this.Tank.DeliveryStarted = this.deliveryStarted;
                        if (this.CurrentFillingData != null)
                        {
                            this.CurrentFillingData.DeliveryStarted = this.deliveryStarted;
                        }
                        break;
                    case "LevelIncrease":
                        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.LevelIncrease;
                        break;
                    case "LevelDecrease":
                        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.LevelDecrease;
                        break;
                    case "WaitingEllapsed":
                        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.WaitingEllapsed;
                        break;
                        //case "Error":
                        //    if(this.Tank.Alerts.Where(a=>((VirtualDevices.VirtualTankAlarm)a).AlertType == Common.Enumerators.AlarmEnum.FuelIncrease).Count() > 0)
                        //        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.LevelIncrease;
                        //    else if (this.Tank.Alerts.Where(a => ((VirtualDevices.VirtualTankAlarm)a).AlertType == Common.Enumerators.AlarmEnum.FuelDecrease).Count() > 0)
                        //        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.LevelDecrease;
                        //    else if (this.Tank.Alerts.Where(a => ((VirtualDevices.VirtualTankAlarm)a).AlertType == Common.Enumerators.AlarmEnum.FuelTooHigh).Count() > 0)
                        //        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.HighLevel;
                        //    else if (this.Tank.Alerts.Where(a => ((VirtualDevices.VirtualTankAlarm)a).AlertType == Common.Enumerators.AlarmEnum.FuelTooLow).Count() > 0)
                        //        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.LowLevel;
                        //    else if (this.Tank.Alerts.Where(a => ((VirtualDevices.VirtualTankAlarm)a).AlertType == Common.Enumerators.AlarmEnum.WaterTooHigh).Count() > 0)
                        //        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.HighWaterLevel;
                        //    else
                        //        this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.Error;
                        //    break;
                        //case "LowLevel":
                        //    this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.LowLevel;
                        //    break;
                        //case "HighWater":
                        //    this.Tank.TankStatus = Common.Enumerators.TankStatusEnum.HighWaterLevel;
                        //    break; 
                }
                if (this.Process.CurrentState == this.fillingState || this.Process.CurrentState == this.extractionState)
                {
                    this.QueueOperationSynchronization(Common.Sales.TankFillingOperationState.Active);
                }
                else if (this.Process.CurrentState == this.waitingState)
                {
                    this.QueueOperationSynchronization(Common.Sales.TankFillingOperationState.Waiting);
                }
                System.Console.WriteLine(string.Format("Tank : {0}  State : {1}", this.Tank.TankNumber, this.Process.CurrentState));

                if (this.ProcessStateChanged != null)
                    this.ProcessStateChanged(this, new EventArgs());
            }
            catch(Exception oex)
            {
                Common.Logger.Instance.Error("------------- OUTER EXCEPTION ------------------");
                string processDesc = this.Process.PreviousState.Name + " -> " + this.Process.CurrentState.Name;
                try
                {
                    var json = Newtonsoft.Json.JsonConvert.SerializeObject(this.CurrentFillingData);
                    Common.Logger.Instance.Error("CurrentFillingData : " + json);
                }
                catch (Exception exi)
                {
                    Common.Logger.Instance.Error("CurrentFillingData Serialization Failed: " + exi.Message);
                }
                Common.Logger.Instance.Error("Outer Exception on Transition: " + processDesc);
                Common.Logger.Instance.Error(oex);
                Common.Logger.Instance.Error(oex.StackTrace);
                if (oex.InnerException != null)
                {
                    Common.Logger.Instance.Error(oex.InnerException);
                    Common.Logger.Instance.Error(oex.InnerException.StackTrace);
                }
            }
        }

        void Tank_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e == null || e.PropertyName != "ManualCompletionRequested")
            {
                return;
            }
            Guid operationId = this.Tank.FillingOperationId;
            if (!this.Tank.ManualCompletionRequested || operationId == Guid.Empty || (!this.Tank.FillingOperationRecoveryPending && !this.Tank.FillingOperationHasError))
            {
                return;
            }

            System.Threading.WaitCallback callback = new System.Threading.WaitCallback(this.CompleteRecoveredOperation);
            System.Threading.ThreadPool.QueueUserWorkItem(callback, operationId);
        }

        private void CompleteRecoveredOperation(object state)
        {
            const int maximumValidationAttempts = 3;
            Guid operationId = (Guid)state;
            try
            {
                for (int attempt = 0; attempt < maximumValidationAttempts; attempt++)
                {
                    if (!ValidateTransitions(operationId))
                        return;
                }

                lock (this)
                {
                    if (!IsCompletionRequested(operationId))
                        return;
                    this.Tank.ManualCompletionRequested = false;
                    string message = "Manual tank filling recovery did not complete after the bounded validation attempts.";
                    InvalidOperationException exception = new InvalidOperationException(message);
                    this.LogOperationFailure(message, exception);
                }
            }
            catch (Exception ex)
            {
                lock (this)
                {
                    if (IsCompletionRequested(operationId))
                        this.Tank.ManualCompletionRequested = false;
                }
                this.LogOperationFailure("Manual tank filling recovery failed.", ex);
            }
        }

        private bool IsCompletionRequested(Guid operationId)
        {
            if (!this.Tank.ManualCompletionRequested || this.CurrentFillingData == null || this.CurrentFillingData.OperationId != operationId)
            {
                return false;
            }
            if (this.Tank.FillingOperationId != operationId)
            {
                return false;
            }
            return this.Tank.FillingOperationRecoveryPending || this.Tank.FillingOperationHasError;
        }

        #endregion
    }

    public class TankFillingEventArgs : EventArgs
    {
        public Common.Sales.TankFillingData Data { set; get; }

        public TankFillingEventArgs(Common.Sales.TankFillingData data)
        {
            this.Data = data;
        }
    }
    
}
