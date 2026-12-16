using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ASFuelControl.Common.Enumerators;

namespace ASFuelControl.Common.Sales
{
    // One session per physical pump. Protocol callbacks and the Windows consumer
    // run on different threads. Never call either one while holding this lock.
    public sealed class PendingDeliverySession
    {
        private sealed class Entry
        {
            public PendingDelivery Delivery;
            public bool OpenSaved;
            public bool Restored;
            public bool Published;
            public bool SaleSaved;
            public bool ManualRead;
            public DateTime NextMeterRequest;
            public DateTime MeterWarningAfter;
            public bool SawWork;
            public decimal ObservedVolume;
            public decimal ObservedAmount;
            public DateTime NextCheck;
            public DateTime NextPublish;
            public FuelPointValues Values;
        }

        private readonly object sync = new object();
        private readonly FuelPoint pump;
        private readonly IPendingDeliveryStore store;
        private readonly List<Entry> entries = new List<Entry>();
        private readonly Dictionary<int, PendingDelivery> lastClosed = new Dictionary<int, PendingDelivery>();
        private readonly Queue<FuelPointValues> captures = new Queue<FuelPointValues>();
        private readonly HashSet<Nozzle> deferredMeterReads = new HashSet<Nozzle>();
        private readonly object restoreSync = new object();
        private Task<PendingDelivery> restoreTask;
        private DateTime retryRestoreAfter;
        private Task<PendingDelivery[]> initialRead;
        private int? startupIdleNozzle;
        private bool loaded;
        private volatile bool lastCanRetry;
        private DateTime retryAfter;

        public PendingDeliverySession(FuelPoint pump, IPendingDeliveryStore store)
        {
            this.pump = pump;
            this.store = store;
        }

        private void Load()
        {
            if (!loaded)
            {
                PendingDelivery[] rows;
                try
                {
                    rows = initialRead == null ? ReadRows() : initialRead.GetAwaiter().GetResult();
                }
                finally
                {
                    initialRead = null;
                }
                foreach (var row in rows)
                    entries.Add(new Entry { Delivery = row, OpenSaved = true, Restored = true });
                loaded = true;
            }
            if (startupIdleNozzle.HasValue)
            {
                ObserveCompletion(startupIdleNozzle.Value, 0, 0);
                startupIdleNozzle = null;
            }
        }

        private PendingDelivery[] ReadRows()
        {
            return store.Load(pump);
        }

        // Meter and status polling share a serial thread across multiple pumps.
        // Start one lookup per pump and let subsequent passes collect its result.
        private bool TryLoad()
        {
            if (!loaded)
            {
                if (pump.ProtocolTracksOpening)
                    return false;
                if (initialRead == null)
                {
                    Func<PendingDelivery[]> readRows = ReadRows;
                    initialRead = Task.Run(readRows);
                }
                if (!initialRead.IsCompleted)
                    return false;
            }
            Load();
            return true;
        }

        private Entry OpenEntry(int nozzle)
        {
            return entries.Find(e => e.Delivery.Nozzle == nozzle && !e.Delivery.EndTotal.HasValue);
        }

        public bool TryRestoreForProtocol(out PendingDelivery delivery)
        {
            lock (restoreSync)
            {
                delivery = null;
                if (restoreTask == null)
                {
                    if (DateTime.UtcNow >= retryRestoreAfter)
                    {
                        Func<PendingDelivery> restore = RestoreForProtocol;
                        restoreTask = Task.Run(restore);
                    }
                    return false;
                }
                if (!restoreTask.IsCompleted)
                    return false;
                try
                {
                    delivery = restoreTask.GetAwaiter().GetResult();
                    return true;
                }
                catch (Exception ex)
                {
                    retryRestoreAfter = DateTime.UtcNow.AddSeconds(3);
                    System.Diagnostics.Trace.TraceError("Pending delivery restore on channel {0}, address {1}: {2}", pump.Channel, pump.Address, ex);
                    return false;
                }
                finally
                {
                    restoreTask = null;
                }
            }
        }

        public PendingDelivery RestoreForProtocol()
        {
            lock (sync)
            {
                // Recovery after an ambiguous write must see the actual committed
                // state, even if this session had already loaded the opening.
                var rows = store.Load(pump);
                entries.RemoveAll(e => !rows.Any(r => r.Id == e.Delivery.Id));
                foreach (var row in rows)
                {
                    var existing = entries.Find(e => e.Delivery.Id == row.Id);
                    if (existing == null)
                        entries.Add(new Entry { Delivery = row, OpenSaved = true, Restored = true });
                    else
                    {
                        existing.Delivery = row;
                        existing.Restored = true;
                    }
                }
                loaded = true;
                // Only an unfinished meter read belongs to the physical pump.
                // Completed rows stay in this session for Next() to deliver and acknowledge.
                var entry = entries.Find(e => !e.Delivery.EndTotal.HasValue);
                return entry == null ? null : entry.Delivery;
            }
        }

        public PendingDelivery Start(Nozzle nozzle, decimal opening)
        {
            lock (sync)
            {
                Load();
                FlushCaptures();
                var entry = OpenEntry(nozzle.Index);
                if (entry == null)
                {
                    var row = new PendingDelivery { Id = Guid.NewGuid(), Nozzle = nozzle.Index, UnitPrice = nozzle.UnitPrice };
                    row.Opening = opening < 0 ? (decimal?)null : opening;
                    entry = new Entry { Delivery = row };
                    entries.Add(entry);
                }
                EnsureOpening(entry);
                return entry.Delivery;
            }
        }

        private void EnsureOpening(Entry entry)
        {
            if (!entry.OpenSaved)
            {
                store.Open(pump, entry.Delivery);
                entry.OpenSaved = true;
            }
        }

        public void Record(PendingDelivery row, decimal volume, decimal amount, decimal? end, bool review)
        {
            lock (sync)
            {
                if (end < 0)
                    end = null;
                // A late Work/lift can assign a new ID to the previous display.
                // Only discard a repeat after the first close is durable. A changed
                // end, different opening or conflicting display still needs review.
                PendingDelivery previous;
                if (end.HasValue && !row.EndTotal.HasValue && !row.RecoveringSavedSale &&
                    lastClosed.TryGetValue(row.Nozzle, out previous) && previous.Id != row.Id &&
                    previous.EndTotal == end && (!row.Opening.HasValue || row.Opening == previous.Opening) &&
                    (volume == 0 || volume == previous.Volume) && (amount == 0 || amount == previous.Amount))
                {
                    if (!Release(row.Id, true))
                        throw new InvalidOperationException("Could not reconcile repeated delivery evidence.");
                    return;
                }
                store.SaveClose(row, volume, amount, end, review);
                if (!row.Closing && !end.HasValue && pump.ProtocolTracksOpening)
                {
                    var entry = OpenEntry(row.Nozzle);
                    if (entry != null)
                        entry.MeterWarningAfter = DateTime.UtcNow.AddSeconds(8);
                }
                row.Volume = volume;
                row.Amount = amount;
                row.EndTotal = end;
                row.NeedsReview = review;
                row.Closing = true;
                if (end.HasValue)
                    lastClosed[row.Nozzle] = row;
            }
        }

        public bool Release(Guid id, bool emptyLift)
        {
            lock (sync)
            {
                if (!store.Release(id, emptyLift))
                    return false;
                entries.RemoveAll(e => e.Delivery.Id == id);
                return true;
            }
        }

        public bool TryReleaseEmptyDelivery(PendingDelivery row, decimal? closingReading)
        {
            if (!SaleData.AreMeterReadingsUnchanged(row.Opening, closingReading))
                return false;
            if (row.RecoveringSavedSale && !row.EndTotal.HasValue)
                Record(row, row.Volume, row.Amount, closingReading, true);
            if (!Release(row.Id, true))
                throw new InvalidOperationException("The empty delivery could not be released.");
            return true;
        }

        public bool PrepareAuthorization(Nozzle nozzle)
        {
            if (nozzle == null)
                return false;
            lock (sync)
            {
                try
                {
                    if (DateTime.UtcNow < retryAfter || (initialRead != null && !initialRead.IsCompleted))
                        return false;
                    if (pump.ProtocolTracksOpening && !loaded)
                        return false;
                    Load();
                    FlushCaptures();
                    foreach (var entry in entries)
                    {
                        if (entry.Delivery.Nozzle == nozzle.Index && !entry.Delivery.EndTotal.HasValue && (entry.Restored || entry.Delivery.Closing || entry.SawWork))
                        {
                            RequestClosingMeter(entry);
                            return false;
                        }
                    }
                    if (entries.Any(e => e.Delivery.Nozzle == nozzle.Index && e.Delivery.EndTotal.HasValue && !e.SaleSaved))
                        return false;
                    if (pump.ProtocolTracksOpening)
                        return true;
                    decimal opening = nozzle.HasTotalVolume ? nozzle.TotalVolume : -1;
                    Start(nozzle, opening);
                    return true;
                }
                catch (Exception ex)
                {
                    RecordFailure(ex);
                    return false;
                }
            }
        }

        public DeliveryAuthorizationState AuthorizationState
        {
            get
            {
                if (!Monitor.TryEnter(sync))
                    return DeliveryAuthorizationState.Checking;
                try
                {
                    if (!loaded)
                        return DeliveryAuthorizationState.Checking;
                    int number = pump.ActiveNozzleIndex + 1;
                    if (captures.Any(v => (number == 0 || v.ActiveNozzle == number) && !v.Sale.HasClosingMeter))
                        return DeliveryAuthorizationState.MeterUnavailable;
                    foreach (var entry in entries)
                    {
                        if ((number == 0 || entry.Delivery.Nozzle == number) && NeedsClosingMeter(entry))
                        {
                            if (DateTime.UtcNow < entry.MeterWarningAfter)
                                return DeliveryAuthorizationState.Checking;
                            return DeliveryAuthorizationState.MeterUnavailable;
                        }
                    }
                    if (captures.Any(v => number == 0 || v.ActiveNozzle == number) || entries.Any(e => (number == 0 || e.Delivery.Nozzle == number) && e.Delivery.EndTotal.HasValue && !e.SaleSaved))
                        return DeliveryAuthorizationState.WaitingForSaleSave;
                    if (DateTime.UtcNow < retryAfter)
                        return DeliveryAuthorizationState.Checking;
                    return DeliveryAuthorizationState.Available;
                }
                finally
                {
                    Monitor.Exit(sync);
                }
            }
        }

        private bool NeedsClosingMeter(Entry entry)
        {
            if (entry.Delivery.EndTotal.HasValue)
                return false;
            return entry.Delivery.Closing || ((entry.SawWork || entry.Restored) && !DeliveryCanStillDispense());
        }

        private bool DeliveryCanStillDispense()
        {
            return pump.Status == FuelPointStatusEnum.Work || pump.Status == FuelPointStatusEnum.Ready ||
                pump.Status == FuelPointStatusEnum.Auth || pump.Status == FuelPointStatusEnum.TransactionStopped;
        }

        private void RequestClosingMeter(Entry entry)
        {
            if (pump.ProtocolTracksOpening || DeliveryCanStillDispense() || DateTime.UtcNow < entry.NextMeterRequest)
                return;
            int nozzle = entry.Delivery.Nozzle;
            if (nozzle < 1 || nozzle > pump.NozzleCount)
                return;
            entry.NextMeterRequest = DateTime.UtcNow.AddSeconds(3);
            entry.ManualRead = true;
            pump.Nozzles[nozzle - 1].QueryTotals = true;
        }

        public void Observe(FuelPointValues values)
        {
            if (values.Status != FuelPointStatusEnum.Work && values.Status != FuelPointStatusEnum.Idle &&
                values.Status != FuelPointStatusEnum.TransactionCompleted)
                return;
            lock (sync)
            {
                if (!loaded && values.Status == FuelPointStatusEnum.Idle)
                {
                    var idleNozzle = pump.ActiveNozzle ?? pump.LastActiveNozzle;
                    startupIdleNozzle = idleNozzle == null ? 0 : idleNozzle.Index;
                    return;
                }
                if (DateTime.UtcNow < retryAfter)
                    return;
                try
                {
                    Load();
                    if (values.Status == FuelPointStatusEnum.Work)
                    {
                        var nozzle = pump.ActiveNozzle;
                        if (nozzle == null && values.TotalVolumes == null && values.ActiveNozzle >= 0 && values.ActiveNozzle < pump.NozzleCount)
                            nozzle = pump.Nozzles[values.ActiveNozzle];
                        if (nozzle == null)
                            return;
                        decimal opening = nozzle.HasTotalVolume ? nozzle.TotalVolume : -1;
                        var row = Start(nozzle, opening);
                        var entry = OpenEntry(row.Nozzle);
                        entry.SawWork = true;
                        entry.ObservedVolume = Math.Max(entry.ObservedVolume, values.CurrentVolume);
                        entry.ObservedAmount = Math.Max(entry.ObservedAmount, values.CurrentPriceTotal);
                    }
                    else if (values.Status == FuelPointStatusEnum.Idle || values.Status == FuelPointStatusEnum.TransactionCompleted)
                    {
                        var nozzle = pump.ActiveNozzle ?? pump.LastActiveNozzle;
                        int nozzleIndex = nozzle == null ? 0 : nozzle.Index;
                        decimal volume = values.TotalVolumes == null ? values.CurrentVolume : 0;
                        decimal amount = values.TotalVolumes == null ? values.CurrentPriceTotal : 0;
                        ObserveCompletion(nozzleIndex, volume, amount);
                    }
                }
                catch (Exception ex)
                {
                    RecordFailure(ex);
                }
            }
        }

        private void ObserveCompletion(int nozzleIndex, decimal volume, decimal amount)
        {
            var open = entries.Where(e => !e.Delivery.EndTotal.HasValue).ToArray();
            var entry = nozzleIndex > 0 ? OpenEntry(nozzleIndex) : open.Length == 1 ? open[0] : null;
            if (entry == null || entry.Delivery.Closing)
                return;
            var row = entry.Delivery;
            if (entry.SawWork)
            {
                entry.ObservedVolume = Math.Max(entry.ObservedVolume, volume);
                entry.ObservedAmount = Math.Max(entry.ObservedAmount, amount);
            }
            EnsureOpening(entry);
            decimal observedVolume = Math.Max(row.Volume, entry.ObservedVolume);
            decimal observedAmount = Math.Max(row.Amount, entry.ObservedAmount);
            Record(row, observedVolume, observedAmount, null, false);
            if (row.Nozzle > 0 && row.Nozzle <= pump.NozzleCount)
                pump.Nozzles[row.Nozzle - 1].QueryTotals = true;
        }

        // A validated totals read can resolve a cancelled lift, or send an
        // interrupted delivery for operator review. Only compare the same nozzle.
        public bool ReconcileMeter(Nozzle nozzle, decimal end)
        {
            lock (sync)
            {
                if (DateTime.UtcNow < retryAfter)
                {
                    deferredMeterReads.Add(nozzle);
                    return false;
                }
                try
                {
                    if (!TryLoad())
                    {
                        deferredMeterReads.Add(nozzle);
                        return false;
                    }
                    deferredMeterReads.Remove(nozzle);
                    return ApplyMeter(nozzle, end);
                }
                catch (Exception ex)
                {
                    // Totals take priority over status polling in several protocols.
                    // Request a fresh reading once the journal is available again.
                    deferredMeterReads.Add(nozzle);
                    RecordFailure(ex);
                    return false;
                }
            }
        }

        private bool ApplyMeter(Nozzle nozzle, decimal end)
        {
            Load();
            FlushCaptures();
            var entry = OpenEntry(nozzle.Index);
            if (entry == null || (!entry.Delivery.Closing && !entry.Restored && !entry.ManualRead))
                return false;
            var row = entry.Delivery;
            if (DeliveryCanStillDispense() || end < 0)
                return false;
            if ((row.Closing || entry.ManualRead) && TryReleaseEmptyDelivery(row, end))
                return true;
            if (!row.Closing && !entry.ManualRead)
                return false;
            EnsureOpening(entry);
            decimal volume = Math.Max(row.Volume, entry.ObservedVolume);
            decimal amount = Math.Max(row.Amount, entry.ObservedAmount);
            Record(row, volume, amount, end, true);
            return true;
        }

        public void Capture(FuelPointValues values)
        {
            lock (sync)
            {
                captures.Enqueue(values);
                try
                {
                    Load();
                    FlushCaptures();
                }
                catch (Exception ex)
                {
                    // Retain the complete callback as well as the durable opening.
                    RecordFailure(ex);
                }
            }
        }

        private void FlushCaptures()
        {
            while (captures.Count > 0)
            {
                var values = captures.Peek();
                var sale = values.Sale;
                int nozzle = values.ActiveNozzle;
                var entry = sale.DeliveryId.HasValue ? entries.Find(e => e.Delivery.Id == sale.DeliveryId.Value) : OpenEntry(nozzle);
                // A last-sale response may be repeated after a restart or during the
                // next lift. Without Work it must match an opening and show movement.
                if (sale.RequiresDeliveryOpening && (entry == null || (sale.ClosingReading >= 0 && sale.TotalVolume > 0 &&
                    (sale.ClosingReading < entry.Delivery.Opening || (!entry.Delivery.Closing && sale.ClosingReading == entry.Delivery.Opening)))))
                {
                    captures.Dequeue();
                    continue;
                }
                if (entry == null)
                {
                    decimal? opening = sale.OpeningReading < 0 ? null : sale.OpeningReading;
                    var row = new PendingDelivery { Id = sale.SalesId, Nozzle = nozzle, Opening = opening, UnitPrice = sale.UnitPrice };
                    entry = new Entry { Delivery = row };
                    entries.Add(entry);
                }
                var pending = entry.Delivery;
                sale.BindDelivery(pending.Id);
                if (!pending.Opening.HasValue && !sale.RequiresDeliveryOpening && sale.OpeningReading >= 0)
                    pending.Opening = sale.OpeningReading;
                if (sale.UnitPrice > 0)
                    pending.UnitPrice = sale.UnitPrice;
                EnsureOpening(entry);
                if (!sale.ClosingReading.HasValue || sale.ClosingReading < 0)
                {
                    decimal volume = Math.Max(sale.DisplayVolume, sale.TotalVolume);
                    decimal amount = Math.Max(sale.DisplayPrice, sale.TotalPrice);
                    volume = Math.Max(volume, pending.Volume);
                    amount = Math.Max(amount, pending.Amount);
                    Record(pending, volume, amount, null, false);
                    if (nozzle > 0 && nozzle <= pump.NozzleCount)
                        pump.Nozzles[nozzle - 1].QueryTotals = true;
                    captures.Dequeue();
                    continue;
                }
                if (TryReleaseEmptyDelivery(pending, sale.ClosingReading))
                {
                    captures.Dequeue();
                    continue;
                }
                bool hasDriverOpening = sale.OpeningReading >= 0 && sale.TotalizerStart != sale.TotalizerEnd;
                if (hasDriverOpening && !sale.RequiresDeliveryOpening && !sale.SampledMeterDecimalPlaces.HasValue)
                    pending.Opening = sale.TotalizerStart;
                sale.TotalizerStart = pending.Opening ?? -1;
                if (sale.SampledMeterDecimalPlaces.HasValue)
                    sale.CheckSampledMeterVolume(sale.SampledMeterDecimalPlaces.Value);
                if (sale.TotalVolume <= 0)
                {
                    sale.TotalVolume = Math.Max(pending.Volume, entry.ObservedVolume);
                    sale.TotalPrice = Math.Max(pending.Amount, entry.ObservedAmount);
                    sale.InvalidSale = true;
                }
                Record(pending, sale.TotalVolume, sale.TotalPrice, sale.TotalizerEnd, sale.InvalidSale);
                entry.Values = values;
                captures.Dequeue();
            }
        }

        public FuelPointValues Next()
        {
            if (!Monitor.TryEnter(sync))
                return null;
            try
            {
                if (DateTime.UtcNow < retryAfter)
                    return null;
                try
                {
                    if (!TryLoad())
                        return null;
                    FlushCaptures();
                    foreach (var nozzle in deferredMeterReads)
                    {
                        var entry = OpenEntry(nozzle.Index);
                        if (entry != null && (entry.Restored || entry.ManualRead || entry.Delivery.Closing))
                            nozzle.QueryTotals = true;
                    }
                    deferredMeterReads.Clear();
                    foreach (var entry in entries.ToArray())
                    {
                        var row = entry.Delivery;
                        if (NeedsClosingMeter(entry))
                            RequestClosingMeter(entry);
                        if (!row.EndTotal.HasValue || DateTime.UtcNow < entry.NextCheck)
                            continue;
                        entry.NextCheck = DateTime.UtcNow.AddSeconds(1);
                        if (TryReleaseEmptyDelivery(row, row.EndTotal))
                            continue;
                        // A fresh close has never been offered for invoicing. Checking for
                        // a receipt before its first handoff only delays the controller.
                        if (entry.Restored || entry.Published)
                        {
                            if (Release(row.Id, false))
                                continue;
                            if (!entry.SaleSaved)
                                entry.SaleSaved = store.IsSaleSaved(row.Id, row.EndTotal.Value);
                        }
                        if (DateTime.UtcNow < entry.NextPublish)
                            continue;
                        entry.NextPublish = DateTime.UtcNow.AddSeconds(30);
                        if (entry.Values == null)
                        {
                            var sale = row.CreateSale();
                            entry.Values = new FuelPointValues { Sale = sale, ActiveNozzle = row.Nozzle, Status = FuelPointStatusEnum.TransactionCompleted,
                                CurrentVolume = sale.TotalVolume, CurrentPriceTotal = sale.TotalPrice, CurrentSalePrice = sale.UnitPrice };
                        }
                        entry.Published = true;
                        return entry.Values;
                    }
                }
                catch (Exception ex)
                {
                    RecordFailure(ex);
                }
                return null;
            }
            finally
            {
                Monitor.Exit(sync);
            }
        }

        public bool CanRetry
        {
            get
            {
                if (!System.Threading.Monitor.TryEnter(sync))
                    return lastCanRetry;
                try
                {
                    lastCanRetry = captures.Count > 0 || entries.Any(e => e.Restored || e.Delivery.Closing || (e.SawWork && pump.Status == FuelPointStatusEnum.Offline));
                    return lastCanRetry;
                }
                finally
                {
                    System.Threading.Monitor.Exit(sync);
                }
            }
        }

        public void Retry()
        {
            lock (sync)
            {
                retryAfter = DateTime.MinValue;
                try
                {
                    if (!pump.ProtocolTracksOpening)
                        Load();
                }
                catch (Exception ex)
                {
                    RecordFailure(ex);
                    return;
                }
                foreach (var entry in entries)
                {
                    entry.NextPublish = DateTime.MinValue;
                    entry.NextCheck = DateTime.MinValue;
                    var row = entry.Delivery;
                    if (row.EndTotal.HasValue || row.Nozzle < 1 || row.Nozzle > pump.NozzleCount)
                        continue;
                    if (!pump.ProtocolTracksOpening && pump.Status != FuelPointStatusEnum.Work)
                    {
                        entry.ManualRead = true;
                        pump.Nozzles[row.Nozzle - 1].QueryTotals = true;
                    }
                }
            }
        }

        private void RecordFailure(Exception error)
        {
            retryAfter = DateTime.UtcNow.AddSeconds(2);
            System.Diagnostics.Trace.TraceError("Pending delivery on channel {0}, address {1}: {2}", pump.Channel, pump.Address, error);
        }
    }
}
