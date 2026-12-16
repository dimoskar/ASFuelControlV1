using System;
using System.Collections.Concurrent;
using ASFuelControl.Common.Enumerators;
using ASFuelControl.Common.Sales;

namespace ASFuelControl.Common
{
    // Installed dispenser plug-ins may implement IController directly. Keep their
    // wire protocol intact and journal their public sale, meter and status data.
    public sealed class JournaledDispenserController : IController, IPendingDeliveryRecovery, IDeliveryAuthorization, INozzleReviewAuthorization
    {
        private readonly IController driver;
        private IPendingDeliveryStore store;
        private readonly ConcurrentDictionary<Tuple<int, int>, FuelPoint> pumps = new ConcurrentDictionary<Tuple<int, int>, FuelPoint>();

        public JournaledDispenserController(IController driver)
        {
            this.driver = driver;
            driver.TotalsRecieved += ReceiveMeter;
        }

        public void ConfigureDeliveryJournal(IPendingDeliveryStore deliveryStore)
        {
            store = deliveryStore;
        }

        private FuelPoint FindPump(int channel, int address)
        {
            var key = Tuple.Create(channel, address);
            FuelPoint pump;
            pumps.TryGetValue(key, out pump);
            return pump;
        }

        private void AddPump(int channel, int address, int nozzleCount, int totalDecimalPlaces)
        {
            var pump = new FuelPoint { Channel = channel, Address = address, NozzleCount = nozzleCount, TotalDecimalPlaces = totalDecimalPlaces };
            pump.PendingDelivery = new PendingDeliverySession(pump, store);
            var key = Tuple.Create(channel, address);
            pumps[key] = pump;
        }

        public void AddFuelPoint(int channel, int address, int nozzleCount)
        {
            AddPump(channel, address, nozzleCount, 2);
            driver.AddFuelPoint(channel, address, nozzleCount);
        }

        public void AddFuelPoint(int channel, int address, int nozzleCount, int amountDecimalPlaces, int volumeDecimalPlaces, int unitPriceDecimalPlaces, int totalDecimalPlaces)
        {
            AddPump(channel, address, nozzleCount, totalDecimalPlaces);
            driver.AddFuelPoint(channel, address, nozzleCount, amountDecimalPlaces, volumeDecimalPlaces, unitPriceDecimalPlaces, totalDecimalPlaces);
        }

        public DeliveryAuthorizationState GetDeliveryAuthorizationState(int channel, int address)
        {
            var pump = FindPump(channel, address);
            return pump == null ? DeliveryAuthorizationState.Checking : pump.PendingDelivery.AuthorizationState;
        }

        public void SetNozzleReviewCheck(int channel, int address, Func<int, bool> blocked)
        {
            var pump = FindPump(channel, address);
            pump.NozzleReviewCheck = blocked;
        }

        public void SetSavedMeterCheck(int channel, int address, Func<bool> missingMeter)
        {
            var pump = FindPump(channel, address);
            pump.MissingSavedMeter = missingMeter;
        }

        public bool CanRetryClose(int channel, int address)
        {
            var pump = FindPump(channel, address);
            return pump != null && pump.PendingDelivery.CanRetry;
        }

        public void RetryClose(int channel, int address)
        {
            var pump = FindPump(channel, address);
            if (pump != null)
                pump.PendingDelivery.Retry();
        }

        private bool CanAuthorize(int channel, int address)
        {
            var pump = FindPump(channel, address);
            return pump != null && pump.TryRequestAuthorization();
        }

        public bool AuthorizeDispenser(int channel, int address)
        {
            return CanAuthorize(channel, address) && driver.AuthorizeDispenser(channel, address);
        }

        public bool AuthorizeDispenserAmountPreset(int channel, int address, decimal amount)
        {
            return CanAuthorize(channel, address) && driver.AuthorizeDispenserAmountPreset(channel, address, amount);
        }

        public bool AuthorizeDispenserVolumePreset(int channel, int address, decimal volume)
        {
            return CanAuthorize(channel, address) && driver.AuthorizeDispenserVolumePreset(channel, address, volume);
        }

        private void ReceiveMeter(object sender, TotalsEventArgs args)
        {
            if (args.CurrentFuelPoint == null)
                return;
            var pump = FindPump(args.CurrentFuelPoint.Channel, args.CurrentFuelPoint.Address);
            if (pump == null || args.NozzleId < 1 || args.NozzleId > pump.NozzleCount)
                return;
            var nozzle = pump.Nozzles[args.NozzleId - 1];
            decimal confirmed;
            if (nozzle.TryConfirmMeter(args.TotalVolume, out confirmed))
                pump.PendingDelivery.ReconcileMeter(nozzle, confirmed);
            else
                nozzle.QueryTotals = true;
        }

        public FuelPointValues GetDispenserValues(int channel, int address)
        {
            var pump = FindPump(channel, address);
            if (pump == null)
                return driver.GetDispenserValues(channel, address);
            var delivery = pump.PendingDelivery.Next();
            if (delivery != null)
                return delivery;
            foreach (var nozzle in pump.Nozzles)
            {
                if (!nozzle.QueryTotals)
                    continue;
                nozzle.QueryTotals = false;
                try
                {
                    driver.GetNozzleTotalValues(channel, address, nozzle.Index);
                }
                catch (NotSupportedException)
                {
                    // This plug-in can still report a meter with its final sale.
                }
                catch (NotImplementedException)
                {
                    // Older plug-ins may expose only unsolicited meter reports.
                }
            }

            var values = driver.GetDispenserValues(channel, address);
            if (values == null)
                return null;
            if (values.Sale != null)
            {
                if (values.ActiveNozzle < 1 && pump.NozzleCount == 1)
                    values.ActiveNozzle = 1;
                values.Sale.RequiresDeliveryOpening = !pump.NeedsInvoice;
                pump.NeedsInvoice = false;
                pump.PendingDelivery.Capture(values);
                return pump.PendingDelivery.Next();
            }
            pump.Status = values.Status;
            if (values.Status == FuelPointStatusEnum.Idle || values.Status == FuelPointStatusEnum.Offline)
                pump.ActiveNozzleIndex = -1;
            else if (values.ActiveNozzle >= 0)
                pump.ActiveNozzleIndex = values.ActiveNozzle;
            pump.PendingDelivery.Observe(values);
            return values;
        }

        public bool SetNozzlePrice(int channel, int address, int nozzleId, decimal newPrice)
        {
            var pump = FindPump(channel, address);
            if (pump != null && nozzleId >= 1 && nozzleId <= pump.NozzleCount)
                pump.Nozzles[nozzleId - 1].UnitPrice = newPrice;
            return driver.SetNozzlePrice(channel, address, nozzleId, newPrice);
        }

        public string CommunicationPort
        {
            get { return driver.CommunicationPort; }
            set { driver.CommunicationPort = value; }
        }

        public Common.Enumerators.CommunicationTypeEnum CommunicationType
        {
            get { return driver.CommunicationType; }
            set { driver.CommunicationType = value; }
        }

        public bool IsConnected
        {
            get { return driver.IsConnected; }
        }

        public event EventHandler<TotalsEventArgs> TotalsRecieved
        {
            add { driver.TotalsRecieved += value; }
            remove { driver.TotalsRecieved -= value; }
        }

        public event EventHandler<FuelPointValuesArgs> ValuesRecieved
        {
            add { driver.ValuesRecieved += value; }
            remove { driver.ValuesRecieved -= value; }
        }

        public event EventHandler<SaleEventArgs> SaleRecieved
        {
            add { driver.SaleRecieved += value; }
            remove { driver.SaleRecieved -= value; }
        }

        public void Connect()
        {
            driver.Connect();
        }

        public void DisConnect()
        {
            driver.DisConnect();
        }

        public void AddAtg(int channel, int address)
        {
            driver.AddAtg(channel, address);
        }

        public void SetEuromatDispenserNumber(int channel, int address, int number, string ipAddress, int port)
        {
            driver.SetEuromatDispenserNumber(channel, address, number, ipAddress, port);
        }

        public bool SetPresetAmount(int channel, int address, decimal amount)
        {
            return driver.SetPresetAmount(channel, address, amount);
        }

        public bool SetPresetVolume(int channel, int address, decimal volume)
        {
            return driver.SetPresetVolume(channel, address, volume);
        }

        public void SetOtpEnabled(int channel, int address, bool flag)
        {
            driver.SetOtpEnabled(channel, address, flag);
        }

        public bool HaltDispenser(int channel, int address)
        {
            return driver.HaltDispenser(channel, address);
        }

        public bool ResumeDispenser(int channel, int address)
        {
            var pump = FindPump(channel, address);
            if (pump == null || pump.AuthorizationBlockedByReview() ||
                pump.PendingDelivery.AuthorizationState != DeliveryAuthorizationState.Available)
                return false;
            return driver.ResumeDispenser(channel, address);
        }

        public bool SetDispenserStatus(int channel, int address, Common.Enumerators.FuelPointStatusEnum status)
        {
            return driver.SetDispenserStatus(channel, address, status);
        }

        public bool SetDispenserSalesPrice(int channel, int address, decimal[] price)
        {
            return driver.SetDispenserSalesPrice(channel, address, price);
        }

        public bool SetNozzleIndex(int channel, int address, int nozzeId, int nozzleIndex)
        {
            return driver.SetNozzleIndex(channel, address, nozzeId, nozzleIndex);
        }

        public bool SetNozzleSocket(int channel, int address, int index, int nozzleSocket)
        {
            return driver.SetNozzleSocket(channel, address, index, nozzleSocket);
        }

        public void GetNozzleTotalValues(int channel, int address, int nozzleId)
        {
            driver.GetNozzleTotalValues(channel, address, nozzleId);
        }

        public decimal GetNozzleTotalVolume(int channel, int address, int nozzleId)
        {
            return driver.GetNozzleTotalVolume(channel, address, nozzleId);
        }

        public decimal GetNozzleTotalPrice(int channel, int address, int nozzleId)
        {
            return driver.GetNozzleTotalPrice(channel, address, nozzleId);
        }

        public decimal[] GetPrices(int channel, int address)
        {
            return driver.GetPrices(channel, address);
        }

        public decimal GetNozzlePrice(int channel, int address, int nozzleId)
        {
            return driver.GetNozzlePrice(channel, address, nozzleId);
        }

        public decimal GetNozzleTotalizer(int channel, int address, int nozzleId)
        {
            return driver.GetNozzleTotalizer(channel, address, nozzleId);
        }

        public string GetEuromatParameters(int channel, int address)
        {
            return driver.GetEuromatParameters(channel, address);
        }

        public Euromat.Transaction GetEuromatTransaction(int channel, int address)
        {
            return driver.GetEuromatTransaction(channel, address);
        }

        public bool EuromatEnabled
        {
            get { return driver.EuromatEnabled; }
            set { driver.EuromatEnabled = value; }
        }

        public string EuromatIp
        {
            get { return driver.EuromatIp; }
            set { driver.EuromatIp = value; }
        }

        public int EuromatPort
        {
            get { return driver.EuromatPort; }
            set { driver.EuromatPort = value; }
        }

        public TankValues GetTankValues(int channel, int address)
        {
            return driver.GetTankValues(channel, address);
        }

        public ASFuelControl.Common.Enumerators.ControllerTypeEnum ControllerType
        {
            get { return driver.ControllerType; }
            set { driver.ControllerType = value; }
        }
    }
}
