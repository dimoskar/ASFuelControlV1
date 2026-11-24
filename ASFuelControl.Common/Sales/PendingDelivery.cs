using System;

namespace ASFuelControl.Common.Sales
{
    public sealed class PendingDelivery
    {
        public Guid Id;
        public int Nozzle;
        public decimal? Opening;
        public decimal UnitPrice;
        public bool Closing;
        public decimal Volume;
        public decimal Amount;
        public decimal? EndTotal;
        public bool NeedsReview;
        public bool RecoveringSavedSale;

        public SaleData CreateSale()
        {
            return new SaleData(Id)
            {
                TotalizerStart = Opening ?? -1, TotalizerEnd = EndTotal.Value, UnitPrice = UnitPrice,
                DisplayVolume = Volume, DisplayPrice = Amount, TotalVolume = Volume,
                TotalPrice = Amount, InvalidSale = NeedsReview
            };
        }
    }

    public interface IPendingDeliveryStore
    {
        PendingDelivery[] Load(FuelPoint pump);
        void Open(FuelPoint pump, PendingDelivery delivery);
        void SaveClose(PendingDelivery delivery, decimal volume, decimal amount, decimal? end, bool review);
        bool Release(Guid id, bool emptyLift);
        bool IsSaleSaved(Guid id, decimal closingMeter);
    }
}
