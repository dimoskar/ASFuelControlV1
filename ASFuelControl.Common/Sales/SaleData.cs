using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ASFuelControl.Common.Sales
{
    /// <summary>
    /// class tha stores sale data 
    /// </summary>
    public class SaleData
    {
        public event EventHandler SaleCompeted;

        decimal totalVolume = 0;
        internal decimal? ClosingReading { get; private set; }
        internal decimal? OpeningReading { get; private set; }
        bool saleCompleted = false;

        public Guid NozzleId { set; get; }
        public int NozzleNumber { set; get; }
        public string FuelTypeDescription { set; get; }
        public DateTime SaleEndTime { set; get; }
        public decimal TotalPrice { set; get; }
        public decimal TotalVolume 
        {
            set { this.totalVolume = value; }
            get { return this.totalVolume; } 
        }

        public decimal DisplayPrice { set; get; }
        public decimal DisplayVolume { set; get; }

        public decimal UnitPrice { set; get; }
        public decimal TotalizerStart 
        {
            set 
            { 
                this.OpeningReading = value;
                if(value >= 0)
                    this.SaleInitialized = DateTime.Now;
            }
            get { return this.OpeningReading.GetValueOrDefault(); }
        }

        public bool IsReplacement { set; get; }
        public bool IsCancelation { set; get; }

        public decimal TotalizerEnd
        {
            set { this.ClosingReading = value; }
            get { return this.ClosingReading.GetValueOrDefault(); }
        }

        internal int? SampledMeterDecimalPlaces { get; private set; }

        internal void CheckSampledMeterVolume(int decimalPlaces)
        {
            SampledMeterDecimalPlaces = decimalPlaces;
            decimal scale = (decimal)Math.Pow(10, decimalPlaces);
            decimal meterVolume = (TotalizerEnd - TotalizerStart) / scale;
            InvalidSale = TotalizerStart < 0 || Math.Abs(meterVolume - TotalVolume) > 1;
        }

        public bool HasZeroMeterMovement
        {
            get { return AreMeterReadingsUnchanged(OpeningReading, ClosingReading); }
        }

        public bool HasClosingMeter { get { return ClosingReading >= 0; } }

        public static bool AreMeterReadingsUnchanged(decimal? opening, decimal? closing)
        {
            return opening >= 0 && opening == closing;
        }
        public Guid VehicleId { set; get; }
        public Guid TraderId { set; get; }
        public Guid InvoiceTypeId { set; get; }
        public int Odometer { set; get; }
        public bool LiterCheck { set; get; }
        public bool ErrorResolving { set; get; }
        public bool SaleCompleted 
        {
            set 
            {
                if (this.saleCompleted == value)
                    return;
                this.saleCompleted = value;
                if (this.SaleCompeted != null)
                    this.SaleCompeted(this, new EventArgs());
            }
            get { return this.saleCompleted; }
        }
        public bool SaleProcessed { set; get; }
        public bool ExistingSaleAcknowledged { set; get; }
        public bool IsManualRecovery { set; get; }
        public TankSaleData[] TankData { set; get; }
        public bool IsOnSale { set; get; }
        public Guid SalesId { private set; get; }
        public Guid? DeliveryId { private set; get; }
        internal bool RequiresDeliveryOpening { get; set; }
        internal bool EuromatCompletionSent { get; set; }
        public DateTime SaleInitialized { set; get; }
        public bool SaleStarted { set;get; }
        public string EuromatParameters { set; get; }
        public Euromat.Transaction EuromatTransaction { set; get; }
        public int EuromatPumpNumber { set; get; }
        public bool InvalidSale { set; get; }

        public SaleData()
        {
            this.SalesId = Guid.NewGuid();
        }

        public SaleData(Guid deliveryId)
        {
            this.DeliveryId = deliveryId;
            this.SalesId = deliveryId;
        }

        internal void BindDelivery(Guid deliveryId)
        {
            DeliveryId = deliveryId;
            SalesId = deliveryId;
        }

        //public void CheckSale(int totalsDecimalPlaces)
        //{
        //    decimal calcPrice = this.TotalVolume * this.UnitPrice;
        //    decimal totalDiff = (this.TotalizerEnd - this.TotalizerStart) / (decimal)Math.Pow(10, totalsDecimalPlaces);
        //    decimal volDiff = totalDiff - this.TotalVolume;
        //    if (Math.Abs(volDiff) > 1 && totalDiff > 0)
        //    {
        //        this.InvalidSale = true;
        //    }
        //    if (Math.Abs(calcPrice - this.TotalPrice) > 1)
        //    {
        //        this.InvalidSale = true;
        //    }

        //}
    }
}
