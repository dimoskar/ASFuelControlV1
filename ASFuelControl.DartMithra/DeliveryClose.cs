using System;
using System.Collections.Concurrent;
using System.Threading;
using ASFuelControl.Common;
using ASFuelControl.Common.Sales;
using ASFuelControl.Common.Enumerators;

namespace ASFuelControl.DartMithra
{
    public partial class DartMithraProtocol
    {
        private sealed class PumpDelivery
        {
            public bool Loaded;
            public byte[] RecoveryStatus;
            public bool RecoveryFramePending;
            public bool OpeningSaved;
            public byte DeferredNozzle;
            public byte? ReportedPumpStatus;
            public byte NozzleWaitingForReset;
            public DateTime NextResetAttempt;
            public bool Restored;
            public PendingDelivery Pending;
            public decimal? PreviousMeter;
            public bool CheckingMeter;
            public bool StableDisplay;
            public DateTime NextCheck;
            public volatile bool OperatorCanRetry;
            public int RetryRequested;
        }

        private readonly ConcurrentDictionary<FuelPoint, PumpDelivery> deliveries = new ConcurrentDictionary<FuelPoint, PumpDelivery>();

        private PumpDelivery Delivery(FuelPoint pump)
        {
            return deliveries.GetOrAdd(pump, CreatePumpDelivery);
        }

        private static PumpDelivery CreatePumpDelivery(FuelPoint pump)
        {
            return new PumpDelivery();
        }

        public bool CanRetryClose(int channel, int address)
        {
            foreach (var entry in deliveries)
            {
                if (entry.Key.Channel == channel && entry.Key.Address == address)
                    return entry.Value.OperatorCanRetry;
            }
            return false;
        }

        public void RetryClose(int channel, int address)
        {
            foreach (var entry in deliveries)
            {
                if (entry.Key.Channel == channel && entry.Key.Address == address && entry.Value.OperatorCanRetry)
                    Interlocked.Exchange(ref entry.Value.RetryRequested, 1);
            }
        }

        private bool LoadDelivery(FuelPoint pump)
        {
            PumpDelivery state = Delivery(pump);
            if (state.Loaded)
                return true;
            PendingDelivery restored;
            if (pump.PendingDelivery == null || !pump.PendingDelivery.TryRestoreForProtocol(out restored))
                return false;
            state.Loaded = true;
            if (restored == null && state.Pending != null)
            {
                // The close committed even though the previous SaveClose response was lost.
                FinishClose(pump, state);
            }
            state.Pending = restored;
            state.OpeningSaved = state.Pending != null;
            state.Restored = state.Pending != null;
            if (state.Pending != null)
            {
                PendingDelivery pending = state.Pending;
                pump.SetExtendedProperty(SaleNozzleIndexProperty, pending.Nozzle - 1);
                pump.SetExtendedProperty(PreSaleTotalizerProperty, pending.Opening ?? -1M);
                pump.SetExtendedProperty(PreSaleTotalizerReadyProperty, true);
                if (pending.Closing)
                {
                    pump.SetExtendedProperty(FinalizationPreviousVolumeProperty, -1M);
                    pump.SetExtendedProperty(FinalizationPreviousAmountProperty, -1M);
                    pump.SetExtendedProperty(FinalizationStableResponsesProperty, 0);
                    pump.SetExtendedProperty(FinalizationPendingProperty, true);
                    state.CheckingMeter = true;
                    state.OperatorCanRetry = true;
                }
            }
            if (state.RecoveryStatus != null && pump.Status != FuelPointStatusEnum.Offline)
            {
                HandleStatusTransaction(pump, state.RecoveryStatus);
                PublishDispenserStatus(pump, "delivery-restored");
            }
            state.RecoveryStatus = null;
            state.RecoveryFramePending = false;
            state.NextCheck = DateTime.MinValue;
            return true;
        }

        private void RememberOpening(Nozzle nozzle, decimal opening)
        {
            FuelPoint pump = nozzle.ParentFuelPoint;
            PumpDelivery state = Delivery(pump);
            state.Pending = pump.PendingDelivery.Start(nozzle, opening);
            state.OpeningSaved = true;
        }

        private bool CloseInProgress(FuelPoint pump)
        {
            return (bool)pump.GetExtendedProperty(FinalizationPendingProperty, false);
        }

        private void RememberClosingNozzleReports(FuelPoint pump, byte[] response)
        {
            if (!CloseInProgress(pump))
                return;
            PumpDelivery state = Delivery(pump);
            var frames = GetCompleteDataFrames(response, pump.Address);
            foreach (byte[] frame in frames)
            {
                int end = frame.Length - 4;
                for (int offset = 2; offset + 2 <= end;)
                {
                    int length = frame[offset + 1];
                    int next = offset + 2 + length;
                    if (next > end)
                        break;
                    if (frame[offset] == 3 && length >= 4)
                        state.DeferredNozzle = frame[offset + 5];
                    offset = next;
                }
            }
        }

        private void CheckClosingMeter(FuelPoint pump, decimal meter)
        {
            PumpDelivery state = Delivery(pump);
            PendingDelivery pending = state.Pending;
            if (state.PreviousMeter != meter)
            {
                state.PreviousMeter = meter;
                if (state.StableDisplay && meter > pending.Opening)
                    state.NextCheck = DateTime.MinValue;
                return;
            }

            var nozzle = pump.Nozzles[pending.Nozzle - 1];
            nozzle.TotalVolume = meter;
            nozzle.LastTotalVolume = pending.Opening ?? meter;
            decimal scale = (decimal)Math.Pow(10, pump.TotalDecimalPlaces);
            bool knownOpening = pending.Opening.HasValue;
            decimal litres = knownOpening ? (meter - pending.Opening.Value) / scale : 0;
            decimal displayScale = (decimal)Math.Pow(10, pump.VolumeDecimalPlaces);
            decimal tolerance = Math.Max(1 / scale, 1 / displayScale);
            if (pump.PendingDelivery.TryReleaseEmptyDelivery(pending, meter))
            {
                FinishClose(pump, state);
                return;
            }
            // A late first display may arrive on the same pass as the matching
            // closing meter. Give that display one confirmation before sending it for review.
            int displaySamples = (int)pump.GetExtendedProperty(FinalizationStableResponsesProperty, 0);
            if (!state.StableDisplay && displaySamples == 1)
                ReadClosingDisplay(pump, state);
            decimal difference = Math.Abs(litres - pending.Volume);
            decimal amountScale = (decimal)Math.Pow(10, pump.AmountDecimalPlaces);
            decimal amountTolerance = 1 / amountScale + pending.UnitPrice / displayScale;
            decimal amountDifference = Math.Abs(pending.Amount - pending.Volume * pending.UnitPrice);
            bool verified = state.StableDisplay && litres > 0 && pending.Volume > 0 && pending.Amount > 0 &&
                pending.UnitPrice > 0 && difference <= tolerance && amountDifference <= amountTolerance;
            // A disagreement goes to the existing invalid-sale review. Only the operator
            // chooses the billing basis there. A missing display is retained as zero.
            try
            {
                pump.PendingDelivery.Record(pending, pending.Volume, pending.Amount, meter, !verified);
            }
            catch
            {
                // A timeout may follow a successful commit. Read the immutable close
                // back before taking another display or meter sample.
                state.Loaded = false;
                throw;
            }
            FinishClose(pump, state);
        }

        private void ProcessClosingDelivery(FuelPoint pump)
        {
            PumpDelivery state = Delivery(pump);
            PendingDelivery pending = state.Pending;
            if (Interlocked.Exchange(ref state.RetryRequested, 0) != 0)
                state.NextCheck = DateTime.MinValue;
            if (pending == null || !state.CheckingMeter || DateTime.UtcNow < state.NextCheck)
                return;
            state.NextCheck = DateTime.UtcNow.AddSeconds(1);
            // A late final display can still resolve a timeout on subsequent meter checks.
            if (!state.StableDisplay)
                ReadClosingDisplay(pump, state);
            if (pending.Nozzle > 0 && pending.Nozzle <= pump.Nozzles.Length)
                GetTotals(pump.Nozzles[pending.Nozzle - 1]);
        }

        private void ReadClosingDisplay(FuelPoint pump, PumpDelivery state)
        {
            byte[] command = Commands.GetDisplay(pump.Address);
            byte[] response = ExecuteAndReadResponse(command, pump, 60);
            bool received = false;
            decimal previousVolume = (decimal)pump.GetExtendedProperty(FinalizationPreviousVolumeProperty, -1M);
            decimal previousAmount = (decimal)pump.GetExtendedProperty(FinalizationPreviousAmountProperty, -1M);
            int matches = (int)pump.GetExtendedProperty(FinalizationStableResponsesProperty, 0);
            CaptureFinalDeliveryResponse(pump, response, ref received, ref previousVolume, ref previousAmount, ref matches);
            if (!received)
                return;
            PendingDelivery pending = state.Pending;
            if ((previousVolume == 0 && pending.Volume > 0) || (previousAmount == 0 && pending.Amount > 0))
                return;
            if (previousVolume != pending.Volume || previousAmount != pending.Amount)
            {
                pump.PendingDelivery.Record(pending, previousVolume, previousAmount, null, false);
            }
            pump.SetExtendedProperty(FinalizationPreviousVolumeProperty, previousVolume);
            pump.SetExtendedProperty(FinalizationPreviousAmountProperty, previousAmount);
            pump.SetExtendedProperty(FinalizationStableResponsesProperty, matches);
            state.StableDisplay = matches >= 2;
        }

        private void FinishClose(FuelPoint pump, PumpDelivery state)
        {
            state.Pending = null;
            state.Restored = false;
            state.OpeningSaved = false;
            state.CheckingMeter = false;
            state.PreviousMeter = null;
            state.StableDisplay = false;
            state.OperatorCanRetry = false;
            Interlocked.Exchange(ref state.RetryRequested, 0);
            pump.SetExtendedProperty(FinalizationPendingProperty, false);
            pump.SetExtendedProperty(PreSaleTotalizerReadyProperty, false);
            pump.SetExtendedProperty(SaleStartedProperty, false);
            pump.SetExtendedProperty(SaleNozzleIndexProperty, -1);
            pump.SetExtendedProperty("Work", false);
            pump.SetExtendedProperty(PumpAuthorizedProperty, false);
            pump.SetExtendedProperty(AuthorizationPendingProperty, false);
            pump.DispensedVolume = 0;
            pump.DispensedAmount = 0;
            pump.NeedsInvoice = false;
            pump.QueryAuthorize = false;
            pump.ActiveNozzleIndex = -1;
            if (pump.Status != FuelPointStatusEnum.Offline)
                pump.Status = state.ReportedPumpStatus == 0x07 || pump.Status == FuelPointStatusEnum.Close ? FuelPointStatusEnum.Close : FuelPointStatusEnum.Idle;
            pump.DispenserStatus = pump.Status;
            pump.SetExtendedProperty("dtGetStatus_" + pump.Address, DateTime.MinValue);
            PublishStatusData(pump, 0, -1);
            PublishDispenserStatus(pump, "delivery-resolved");
            byte deferred = state.DeferredNozzle;
            state.DeferredNozzle = 0;
            if (pump.Status == FuelPointStatusEnum.Idle && deferred >= 0x11 && deferred <= 0x18)
            {
                byte[] lift = { 0, 0, 0, deferred };
                HandleNozzleStatusTransaction(pump, lift);
            }
        }
    }
}
