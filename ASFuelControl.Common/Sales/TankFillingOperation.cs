using System;

namespace ASFuelControl.Common.Sales
{
    public enum TankFillingOperationState
    {
        Initialized = 0,
        Active = 1,
        Waiting = 2,
        ReadyToComplete = 3,
        NeedsOperatorAction = 4
    }

    public enum TankFillingOperationChangeType
    {
        Save = 0,
        Delete = 1
    }

    public class TankFillingOperation
    {
        public Guid OperationId { set; get; }
        public Guid TankId { set; get; }
        public TankFillingData.DataModeEnum Mode { set; get; }
        public TankFillingOperationState State { set; get; }
        public bool IsLiterCheck { set; get; }
        public Guid InvoiceLineId { set; get; }
        public Guid InvoiceTypeId { set; get; }
        public Guid FuelTypeId { set; get; }
        public Guid VehicleId { set; get; }
        public TankValues StartValues { set; get; }
        public TankValues EndValues { set; get; }
        public DateTime Started { set; get; }
        public DateTime DeliveryStarted { set; get; }
        public DateTime WaitingStarted { set; get; }
        public DateTime WaitingShouldEnd { set; get; }
        public string LastError { set; get; }

        public TankFillingData ToFillingData()
        {
            TankFillingData data = new TankFillingData();
            data.OperationId = this.OperationId;
            data.TankId = this.TankId;
            data.Mode = this.Mode;
            data.InvoiceLineId = this.InvoiceLineId;
            data.InvoiceTypeId = this.InvoiceTypeId;
            data.FuelTypeId = this.FuelTypeId;
            data.VehicelId = this.VehicleId;
            data.StartValues = this.StartValues;
            data.EndValues = this.EndValues;
            data.DeliveryStarted = this.DeliveryStarted;
            return data;
        }
    }

    public class TankFillingOperationEventArgs : EventArgs
    {
        public TankFillingOperation Operation { set; get; }
        public TankFillingOperationChangeType ChangeType { set; get; }

        public TankFillingOperationEventArgs(TankFillingOperation operation, TankFillingOperationChangeType changeType)
        {
            this.Operation = operation;
            this.ChangeType = changeType;
        }
    }
}
