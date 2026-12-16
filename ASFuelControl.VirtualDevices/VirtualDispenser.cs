using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ASFuelControl.VirtualDevices
{
    public class VirtualDispenser : VirtualDevice
    {
        public event EventHandler QueryStart;
        public event EventHandler QueryStop;

        #region Private Variables

        private VirtualNozzle activeNozzle = null;
        
        private Guid nextSaleVehicleId = Guid.Empty;
        private Guid nextSaleTraderId = Guid.Empty;
        private int odometer = 0;
        private Guid invoiceTypeId = Guid.Empty;
        private Common.Enumerators.FuelPointStatusEnum status = Common.Enumerators.FuelPointStatusEnum.Offline;
        private Common.Enumerators.FuelPointStatusEnum targetStatus = Common.Enumerators.FuelPointStatusEnum.Offline;
        private VirtualNozzle[] nozzles = null;
        private Queue<DispenserSale> lastSales = new Queue<DispenserSale>();
        private bool fleetSales = false;
        private bool reset = false;
        #endregion

        #region Public Properties

        public VirtualNozzle[] Nozzles 
        {
            set 
            { 
                this.nozzles = value;
                if (nozzles != null)
                {
                    foreach(VirtualNozzle nozzle in nozzles)
                        nozzle.PropertyChanged += new System.ComponentModel.PropertyChangedEventHandler(nozzle_PropertyChanged);
                }
            }
            get { return this.nozzles.OrderBy(n=>n.NozzleNumber).ToArray(); }
        }
        public VirtualFleetDispenser[] FleetDispensers { set; get; }
        
        public bool IsValid { set; get; }
        private sealed class SaleReview
        {
            public Guid SaleId;
            public int NozzleNumber;
            public bool MissingMeter;
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, SaleReview> reviewSales = new System.Collections.Concurrent.ConcurrentDictionary<int, SaleReview>();
        public bool HasInvalidSale { get { return !reviewSales.IsEmpty; } }
        public Guid[] InvalidSales { get { return reviewSales.Values.Select(review => review.SaleId).ToArray(); } }

        public bool HasNozzleReview(int nozzleNumber)
        {
            return reviewSales.ContainsKey(nozzleNumber);
        }

        public void RegisterReviewSale(Guid id, int nozzleNumber, bool missingMeter)
        {
            reviewSales[nozzleNumber] = new SaleReview { SaleId = id, NozzleNumber = nozzleNumber, MissingMeter = missingMeter };
        }

        public void ResolveReviewSale(Guid id)
        {
            var items = (ICollection<KeyValuePair<int, SaleReview>>)reviewSales;
            foreach (var item in reviewSales)
            {
                if (item.Value.SaleId == id)
                    items.Remove(item);
            }
        }

        public void ClearNozzleReview(int nozzleNumber)
        {
            SaleReview removed;
            reviewSales.TryRemove(nozzleNumber, out removed);
        }

        private Common.DeliveryAuthorizationState ReviewState(int nozzleNumber)
        {
            bool waiting = false;
            foreach (var review in reviewSales.Values)
            {
                if (nozzleNumber > 0 && review.NozzleNumber != nozzleNumber)
                    continue;
                if (review.MissingMeter)
                    return Common.DeliveryAuthorizationState.MeterUnavailable;
                waiting = true;
            }
            if (waiting)
                return Common.DeliveryAuthorizationState.WaitingForSaleReview;
            if (nozzles != null && nozzles.Any(n => (nozzleNumber == 0 || n.NozzleNumber == nozzleNumber) && n.SavingInvalidSale))
                return Common.DeliveryAuthorizationState.WaitingForSaleSave;
            return Common.DeliveryAuthorizationState.Available;
        }

        public bool BlocksNozzleAuthorization(int protocolPosition)
        {
            var ordered = Nozzles;
            int nozzleNumber = protocolPosition > 0 && protocolPosition <= ordered.Length ? ordered[protocolPosition - 1].NozzleNumber : 0;
            return ReviewState(nozzleNumber) != Common.DeliveryAuthorizationState.Available;
        }

        public VirtualNozzle GetProtocolNozzle(int position)
        {
            var ordered = Nozzles;
            return position > 0 && position <= ordered.Length ? ordered[position - 1] : null;
        }

        public Dictionary<Guid, decimal> GetReportedMeters(decimal[] totals)
        {
            var readings = new Dictionary<Guid, decimal>();
            if (totals == null)
                return readings;
            var ordered = Nozzles;
            int count = Math.Min(ordered.Length, totals.Length);
            for (int i = 0; i < count; i++)
            {
                if (totals[i] > 0)
                    readings.Add(ordered[i].NozzleId, totals[i]);
            }
            return readings;
        }

        public Common.DeliveryAuthorizationState DeliveryAuthorization
        {
            get
            {
                var nozzle = ActiveNozzle;
                int number = nozzle == null ? 0 : nozzle.NozzleNumber;
                var review = ReviewState(number);
                var authorization = Controller as Common.IDeliveryAuthorization;
                if (authorization == null)
                    return review;
                var state = authorization.GetDeliveryAuthorizationState(ChannelId, AddressId);
                if (state == Common.DeliveryAuthorizationState.MeterUnavailable || review == Common.DeliveryAuthorizationState.Available)
                    return state;
                return review;
            }
        }
        public bool Initialized { set; get; }
        public bool TotalsMisfunction { set; get; }
        public VirtualNozzle ActiveNozzle 
        {
            set 
            {
                if (activeNozzle == value)
                    return;
                this.LastActiveNozzle = this.activeNozzle;
                this.activeNozzle = value; 
            }
            get { return this.activeNozzle; }
        }
        public VirtualNozzle LastActiveNozzle { set; get; }
        public string SerialNumber { set; get; }
        public int SaleTimeOut { set; get; }
        public Guid DispenserId { set; get; }
        public Guid LastValuesId { set; get; }
        public ASFuelControl.Common.IController Controller
        {
            get;
            set;
        }
        public int DispenserNumber { set; get; }
        public int OfficialNumber { set; get; }
        public int EuromatNumber { set; get; }
        public string EuromatServerIp { set; get; }
        public int EuromatServerPort { set; get; }
        public int AddressId { set; get; }
        public int ChannelId { set; get; }
        public int DecimalPlaces { set; get; }
        public int VolumeDecimalPlaces { set; get; }
        public int UnitPriceDecimalPlaces { set; get; }
        public int TotalDecimalPlaces { set; get; }
        public bool Reset 
        {
            set 
            {
                if (reset == value)
                    return;
                reset = value;
                this.OnPropertyChanged(this, "Reset");
            }
            get
            {
                return reset;
            }
        }
        public Common.FuelPointValues LastValues { set; get; }
        public Guid NextSaleVehicle
        {
            set
            {
                if (this.nextSaleVehicleId == value)
                    return;
                this.nextSaleVehicleId = value;
                this.OnPropertyChanged(this, "NextSaleVehicle");
            }
            get { return this.nextSaleVehicleId; }
        }
        public Guid NextSaleTrader
        {
            set
            {
                if (this.nextSaleTraderId == value)
                    return;
                this.nextSaleTraderId = value;
                this.OnPropertyChanged(this, "NextSaleTrader");
            }
            get { return this.nextSaleTraderId; }
        }

        public int Odometer
        {
            set
            {
                if (this.odometer == value)
                    return;
                this.odometer = value;
                this.OnPropertyChanged(this, "Odometer");
            }
            get { return this.odometer; }
        }

        public Guid InvoiceTypeId
        {
            set
            {
                if (this.invoiceTypeId == value)
                    return;
                this.invoiceTypeId = value;
                this.OnPropertyChanged(this, "InvoiceTypeId");
            }
            get { return this.invoiceTypeId; }
        }
        public Common.Enumerators.FuelPointStatusEnum Status
        {
            set
            {
                if (this.status == value)
                    return;
                this.status = value;
                this.OnPropertyChanged(this, "Status");
            }
            get { return this.status; }
        }
        public bool ManualyStart { set; get; }
        public bool FleetSales
        {
            set
            {
                if (this.fleetSales == value)
                    return;
                this.fleetSales = value;
                this.OnPropertyChanged(this, "FleetSales");
            }
            get { return this.fleetSales; }
        }

        public Common.Enumerators.FuelPointStatusEnum TargetStatus
        {
            set
            {
                if (this.targetStatus == value)
                    return;
                this.targetStatus = value;
                this.OnPropertyChanged(this, "TargetStatus");
            }
            get { return this.targetStatus; }
        }

        public List<DispenserSale> LastSales
        {
            get { return this.lastSales.OrderByDescending(ds=>ds.SaleDate).ToList(); }
        }

        public ASFuel.AutoPay.Common.OpenSale CurrentVendingMachineSale { set; get; }

        #endregion

        public VirtualDispenser()
        {
            this.nozzles = new VirtualNozzle[] { };

        }

        public void Start()
        {
            if (this.QueryStart != null)
                this.QueryStart(this, new EventArgs());
        }

        public void Stop()
        {
            if (this.QueryStop != null)
                this.QueryStop(this, new EventArgs());
        }

        public void AddSale(VirtualNozzle nozzle, decimal totalVolume, decimal totalPrice)
        {
            lock (this.lastSales)
            {
                DispenserSale ds = new DispenserSale();
                ds.SaleDate = DateTime.Now;
                ds.FuelDescription = nozzle.NozzleOfficialNumber.ToString() + " - " + nozzle.FuelTypeDescription;
                ds.TotalPrice = totalPrice;
                ds.TotalVolume = totalVolume;
                if (lastSales.Count >= 3)
                    lastSales.Dequeue();
                this.lastSales.Enqueue(ds);
                this.OnPropertyChanged(this, "LastSales");
            }
        }

        protected override void OnPropertyChanged(object sender, string propertyName)
        {
            base.OnPropertyChanged(sender, propertyName);
            if (propertyName == "DeviceLocked")
            {
                this.SetRegistryKey(this.DispenserId, this.DeviceLocked);
            }
        }

        void nozzle_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            this.HasChanges = true;
        }
    }

    public class DispenserSale
    {
        public string FuelDescription { set; get; }
        public decimal TotalVolume { set; get; }
        public decimal TotalPrice { set; get; }
        public DateTime SaleDate { set; get; }
    }
}
