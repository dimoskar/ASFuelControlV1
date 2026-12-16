using System;
using System.Data.SqlClient;
using System.Linq;
using System.Threading;
using ASFuelControl.Common;
using ASFuelControl.Common.Enumerators;
using ASFuelControl.Common.Sales;
using ASFuelControl.Data.Implementation;

namespace ASFuelControl.DartMithra
{
    internal sealed class DelayedJournal : IPendingDeliveryStore
    {
        private readonly IPendingDeliveryStore store;
        public readonly ManualResetEventSlim Started = new ManualResetEventSlim();
        public readonly ManualResetEventSlim Resume = new ManualResetEventSlim();
        public bool FailNextLoad;
        public bool LoseClosingResponse;

        public DelayedJournal(IPendingDeliveryStore store)
        {
            this.store = store;
        }

        public PendingDelivery[] Load(FuelPoint pump)
        {
            Started.Set();
            if (!Resume.Wait(5000))
                throw new TimeoutException("Test journal remained blocked");
            if (FailNextLoad)
            {
                FailNextLoad = false;
                throw new TimeoutException("Simulated database timeout");
            }
            return store.Load(pump);
        }

        public void Open(FuelPoint pump, PendingDelivery delivery)
        {
            store.Open(pump, delivery);
        }

        public void SaveClose(PendingDelivery delivery, decimal volume, decimal amount, decimal? end, bool review)
        {
            store.SaveClose(delivery, volume, amount, end, review);
            if (end.HasValue && LoseClosingResponse)
            {
                LoseClosingResponse = false;
                throw new TimeoutException("Simulated lost closing commit response");
            }
        }

        public bool Release(Guid id, bool emptyLift)
        {
            return store.Release(id, emptyLift);
        }

        public bool IsSaleSaved(Guid id, decimal closingMeter)
        {
            return store.IsSaleSaved(id, closingMeter);
        }
    }

    internal static class SharedCloseTests
    {
        private sealed class PolledDriver : DartFalcon.Controller, IController
        {
            public FuelPointValues NextValues;
            public int Authorizations;
            public int RequestedNozzle;
            public new event EventHandler<TotalsEventArgs> TotalsRecieved;

            public void SendMeter(decimal reading)
            {
                var args = new TotalsEventArgs(Controller.FuelPoints[0], 1, reading, 0);
                TotalsRecieved(this, args);
            }

            public override FuelPointValues GetDispenserValues(int channel, int address)
            {
                var result = NextValues;
                NextValues = null;
                return result;
            }

            public override void GetNozzleTotalValues(int channel, int address, int nozzleId)
            {
                RequestedNozzle = nozzleId;
            }

            public override bool AuthorizeDispenser(int channel, int address)
            {
                Authorizations++;
                return true;
            }
        }

        private sealed class Falcon : DartFalcon.Controller
        {
            public void Meter(FuelPoint pump, decimal reading)
            {
                MeterSample(pump, reading);
                MeterSample(pump, reading);
            }

            public void MeterSample(FuelPoint pump, decimal reading)
            {
                var nozzle = pump.Nozzles[0];
                var args = new TotalsEventArgs(pump, nozzle.Index, reading, 0);
                OnTransactionCompleted(args);
            }

            public void Report(FuelPoint pump, FuelPointStatusEnum status)
            {
                pump.Status = status;
                pump.DispenserStatus = status;
                var args = new FuelPointValuesArgs { CurrentFuelPoint = pump, CurrentNozzleId = 1 };
                OnStatusChanged(args);
            }
        }

        private sealed class TeosisPump : Teosis.Controller
        {
            public void Complete(FuelPoint pump, decimal end)
            {
                var args = new SaleEventArgs(pump, 1, end, 0, 20, 10);
                OnSaleRecieved(args);
            }
        }

        private static FuelPoint Attach(FuelPumpControllerBase controller, IPendingDeliveryStore store)
        {
            controller.ConfigureDeliveryJournal(store);
            controller.AddFuelPoint(1, 1, 1);
            var pump = controller.Controller.FuelPoints[0];
            pump.ActiveNozzleIndex = 0;
            pump.Nozzles[0].UnitPrice = 2;
            pump.Nozzles[0].TotalVolume = 10000;
            return pump;
        }

        private static void Check(bool success, string message)
        {
            if (!success)
                throw new Exception(message);
        }

        public static void Run(string connection)
        {
            ExerciseAuthorizationAcrossNozzles(connection);
            ExercisePolledDriver(connection);
            ExerciseSavedMissingMeter(connection);
            NuovoPignoneMeterTests.Run();
            ExerciseMeterWithoutJournal();
            ExerciseDisputedMeter(connection);
            ExerciseStatusQueue();
            ExerciseZeroMovement(connection);
            ExerciseFailedMeterLookup(connection);
            Guid falconId = Guid.NewGuid();
            var store = new PendingDeliveryStore(falconId, connection);
            var falcon = new Falcon();
            var pump = Attach(falcon, store);
            bool authorized = falcon.AuthorizeDispenser(1, 1);
            var opened = store.Load(pump).Single();
            Check(authorized && pump.QueryAuthorize && opened.Opening == 10000, "Authorization escaped the shared journal");
            falcon.Report(pump, FuelPointStatusEnum.Work);
            pump.DispensedVolume = 10;
            pump.DispensedAmount = 20;
            falcon.Report(pump, FuelPointStatusEnum.TransactionCompleted);
            falcon.Meter(pump, 11000);
            var closed = store.Load(pump).Single();
            Check(closed.Id == opened.Id && closed.EndTotal == 11000, "Totals close was not durable before dequeue");
            var restarted = new Falcon();
            var restoredPump = Attach(restarted, store);
            FuelPointValues replay = null;
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (replay == null && DateTime.UtcNow < deadline)
            {
                replay = restarted.GetDispenserValues(1, 1);
                if (replay == null)
                    Thread.Sleep(10);
            }
            Check(replay != null, "Pending sale was never replayed");
            Check(replay.Sale.SalesId == opened.Id && replay.Sale.TotalPrice == 20 && replay.Sale.TotalVolume == 10, "Shared replay lost sale evidence");
            // A second sale is independent while the first is waiting for its invoice.
            restoredPump.Nozzles[0].TotalVolume = 11000;
            restarted.Report(restoredPump, FuelPointStatusEnum.Work);
            var backlog = store.Load(restoredPump);
            Check(backlog.Length == 2, "Uncommitted handoff swallowed the next externally started sale");
            var interrupted = new Falcon();
            var idle = Attach(interrupted, store);
            interrupted.Report(idle, FuelPointStatusEnum.Idle);
            interrupted.RetryClose(1, 1);
            interrupted.Meter(idle, 11300);
            var reviewed = store.Load(idle).Single(r => r.Id != opened.Id);
            Check(reviewed.NeedsReview && reviewed.EndTotal == 11300, "Restart did not preserve the operator meter-recovery path");

            Guid teosisId = Guid.NewGuid();
            var directStore = new PendingDeliveryStore(teosisId, connection);
            var direct = new TeosisPump();
            var directPump = Attach(direct, directStore);
            direct.AuthorizeDispenserAmountPreset(1, 1, 20);
            var directOpen = directStore.Load(directPump).Single();
            direct.Complete(directPump, 11000); // Completion arrived without Work.
            direct.Complete(directPump, 11000);
            var directClose = directStore.Load(directPump).Single();
            Check(directClose.Id == directOpen.Id && directClose.Amount == 20 && directClose.EndTotal == 11000, "Sale event lost or duplicated the pending delivery");
            bool beforeSave = direct.AuthorizeDispenser(1, 1);
            Check(!beforeSave, "Direct-sale driver authorized before the previous sale was durably saved");
            Program.CommitSale(directClose.Id, true, directClose.EndTotal.Value);
            direct.GetDispenserValues(1, 1);
            direct.RetryClose(1, 1);
            direct.GetDispenserValues(1, 1);
            bool afterSave = direct.AuthorizeDispenser(1, 1);
            Check(afterSave, "Saved sale waiting for invoice review blocked a new direct sale");
            var nextOpen = directStore.Load(directPump).Single(r => r.Id != directOpen.Id);
            direct.Complete(directPump, 11000);
            var afterDuplicate = directStore.Load(directPump).Single(r => r.Id == nextOpen.Id);
            Check(!afterDuplicate.EndTotal.HasValue, "A repeated completion closed the next sale");
            using (var sql = new SqlConnection(connection))
            {
                sql.Open();
                using (var transaction = sql.BeginTransaction())
                using (var command = new SqlCommand("SELECT DeliveryId FROM dbo.PendingDelivery WITH (TABLOCKX,HOLDLOCK)", sql, transaction))
                {
                    command.ExecuteScalar();
                    direct.Complete(directPump, 12000);
                    transaction.Rollback();
                }
            }
            var afterTimeout = directStore.Load(directPump).Single(r => r.Id == nextOpen.Id);
            Check(!afterTimeout.EndTotal.HasValue, "Expected the locked close to time out");
            direct.RetryClose(1, 1);
            direct.GetDispenserValues(1, 1);
            var afterRetry = directStore.Load(directPump).Single(r => r.Id == nextOpen.Id);
            Check(afterRetry.EndTotal == 12000 && afterRetry.Amount == 20, "SQL timeout lost the completed sale callback");
            Console.WriteLine("Passed shared Falcon totals, Teosis sale event, authorization, restart, manual recovery, duplicate completion, SQL timeout and backlog checks.");
        }

        private static void ExerciseAuthorizationAcrossNozzles(string connection)
        {
            var controllerId = Guid.NewGuid();
            var store = new PendingDeliveryStore(controllerId, connection);
            var driver = new Falcon();
            driver.ConfigureDeliveryJournal(store);
            driver.AddFuelPoint(1, 1, 2);
            var pump = driver.Controller.FuelPoints[0];
            pump.ActiveNozzleIndex = 0;
            pump.Nozzles[0].UnitPrice = 2;
            pump.Nozzles[0].TotalVolume = 10000;
            driver.AuthorizeDispenser(1, 1);
            driver.Report(pump, FuelPointStatusEnum.Work);
            driver.Report(pump, FuelPointStatusEnum.TransactionCompleted);
            var row = store.Load(pump).Single();
            pump.ActiveNozzleIndex = 1;
            bool otherAuthorized = driver.AuthorizeDispenser(1, 1);
            Check(otherAuthorized && store.Load(pump).Length == 2, "Nozzle 1's missing meter blocked nozzle 2");
            pump.ActiveNozzleIndex = 0;
            pump.Nozzles[0].QueryTotals = false;
            bool authorized = driver.AuthorizeDispenserAmountPreset(1, 1, 25);
            var state = driver.GetDeliveryAuthorizationState(1, 1);
            Check(!authorized && !pump.QueryAuthorize && pump.Nozzles[0].QueryTotals && state == DeliveryAuthorizationState.MeterUnavailable,
                "The nozzle with the unknown closing meter escaped its block or requested the wrong meter");
            driver.MeterSample(pump, 10100);
            state = driver.GetDeliveryAuthorizationState(1, 1);
            Check(state == DeliveryAuthorizationState.MeterUnavailable, "A single sample cleared the missing meter indication");
            driver.MeterSample(pump, 10100);
            authorized = driver.AuthorizeDispenserVolumePreset(1, 1, 5);
            state = driver.GetDeliveryAuthorizationState(1, 1);
            Check(!authorized && state == DeliveryAuthorizationState.WaitingForSaleSave, "Confirmed but unsaved sale allowed a preset");
            var otherId = Guid.NewGuid();
            Program.CommitSale(otherId, true, 10100);
            driver.GetDispenserValues(1, 1);
            driver.RetryClose(1, 1);
            driver.GetDispenserValues(1, 1);
            authorized = driver.AuthorizeDispenser(1, 1);
            Check(!authorized, "A different sale ID released authorization");
            var dispenser = new ASFuelControl.VirtualDevices.VirtualDispenser();
            dispenser.Nozzles = new[] { new ASFuelControl.VirtualDevices.VirtualNozzle { NozzleNumber = 4 }, new ASFuelControl.VirtualDevices.VirtualNozzle { NozzleNumber = 7 } };
            var first = dispenser.Nozzles[0];
            var second = dispenser.Nozzles[1];
            first.NozzleId = Guid.NewGuid();
            second.NozzleId = Guid.NewGuid();
            first.NozzleOfficialNumber = 2;
            second.NozzleOfficialNumber = 1;
            var readings = dispenser.GetReportedMeters(new decimal[] { 3171661, 4684656 });
            Check(readings[first.NozzleId] == 3171661 && readings[second.NozzleId] == 4684656, "Official numbering swapped the two meter readings");
            var owner = dispenser.GetProtocolNozzle(2);
            Check(owner == second, "The recovered sale and the meter were mapped to different nozzles");
            driver.SetNozzleReviewCheck(1, 1, dispenser.BlocksNozzleAuthorization);
            dispenser.RegisterReviewSale(row.Id, 4, false);
            Program.CommitSale(row.Id, true, 10100);
            driver.RetryClose(1, 1);
            driver.GetDispenserValues(1, 1);
            authorized = driver.AuthorizeDispenser(1, 1);
            bool preset = driver.AuthorizeDispenserVolumePreset(1, 1, 5);
            Check(!authorized && !preset && dispenser.DeliveryAuthorization == DeliveryAuthorizationState.WaitingForSaleReview, "Nozzle 1 escaped its unresolved review");
            pump.ActiveNozzleIndex = 1;
            authorized = driver.AuthorizeDispenserAmountPreset(1, 1, 25);
            Check(authorized, "Nozzle 2 was blocked by the saved review on nozzle 1");
            pump.ActiveNozzleIndex = 0;
            dispenser.ResolveReviewSale(row.Id);
            authorized = driver.AuthorizeDispenser(1, 1);
            var next = store.Load(pump).Single(r => r.Nozzle == 1);
            Check(authorized && next.Id != row.Id, "Resolved review did not release nozzle 1 for a new sale");
        }

        private static void ExercisePolledDriver(string connection)
        {
            var controllerId = Guid.NewGuid();
            var store = new PendingDeliveryStore(controllerId, connection);
            var driver = new PolledDriver();
            var adapter = new JournaledDispenserController(driver);
            adapter.ConfigureDeliveryJournal(store);
            adapter.AddFuelPoint(1, 1, 2);
            driver.NextValues = new FuelPointValues { ActiveNozzle = 0, Status = FuelPointStatusEnum.Nozzle };
            adapter.GetDispenserValues(1, 1);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (adapter.GetDeliveryAuthorizationState(1, 1) == DeliveryAuthorizationState.Checking && DateTime.UtcNow < deadline)
            {
                adapter.GetDispenserValues(1, 1);
                Thread.Sleep(10);
            }
            bool authorized = adapter.AuthorizeDispenser(1, 1);
            Check(authorized, "Plug-in could not authorize its first sale");
            driver.NextValues = new FuelPointValues { ActiveNozzle = 1, Sale = new SaleData { TotalizerStart = 10000, UnitPrice = 2,
                TotalPrice = 10, TotalVolume = 5, DisplayPrice = 10, DisplayVolume = 5 } };
            adapter.GetDispenserValues(1, 1);
            driver.NextValues = new FuelPointValues { ActiveNozzle = 0, Status = FuelPointStatusEnum.Nozzle };
            adapter.GetDispenserValues(1, 1);
            authorized = adapter.AuthorizeDispenser(1, 1);
            Check(!authorized && driver.RequestedNozzle == 1 && driver.Authorizations == 1, "Missing meter bypassed the plug-in gate");
            driver.SendMeter(10500);
            driver.SendMeter(10500);
            var close = adapter.GetDispenserValues(1, 1);
            Check(close != null && close.Sale != null && close.Sale.InvalidSale && close.Sale.TotalizerEnd == 10500,
                "The plug-in meter response did not recover the delivery");
            authorized = adapter.AuthorizeDispenser(1, 1);
            Check(!authorized, "Plug-in advanced before its sale was saved");
            var dispenser = new ASFuelControl.VirtualDevices.VirtualDispenser();
            dispenser.Nozzles = new[] { new ASFuelControl.VirtualDevices.VirtualNozzle { NozzleNumber = 1 }, new ASFuelControl.VirtualDevices.VirtualNozzle { NozzleNumber = 2 } };
            adapter.SetNozzleReviewCheck(1, 1, dispenser.BlocksNozzleAuthorization);
            dispenser.RegisterReviewSale(close.Sale.SalesId, 1, false);
            Program.CommitSale(close.Sale.SalesId, true, 10500);
            adapter.RetryClose(1, 1);
            adapter.GetDispenserValues(1, 1);
            authorized = adapter.AuthorizeDispenserAmountPreset(1, 1, 5);
            Check(!authorized && driver.Authorizations == 1, "Plug-in authorized another nozzle during review");
            driver.NextValues = new FuelPointValues { ActiveNozzle = 1, Status = FuelPointStatusEnum.Nozzle };
            adapter.GetDispenserValues(1, 1);
            authorized = adapter.AuthorizeDispenser(1, 1);
            Check(authorized && driver.Authorizations == 2, "Plug-in blocked nozzle 2 while nozzle 1 awaited review");
            dispenser.ResolveReviewSale(close.Sale.SalesId);
            driver.NextValues = new FuelPointValues { ActiveNozzle = 0, Status = FuelPointStatusEnum.Nozzle };
            adapter.GetDispenserValues(1, 1);
            authorized = adapter.AuthorizeDispenser(1, 1);
            Check(authorized && driver.Authorizations == 3, "Plug-in failed to authorize after review");
        }

        private static void ExerciseSavedMissingMeter(string connection)
        {
            var id = Guid.NewGuid();
            var controllerId = Guid.NewGuid();
            Program.CommitSale(id, true, -1);
            var store = new PendingDeliveryStore(controllerId, connection);
            bool restored = store.RestoreMissingReviewMeter(id, 1, 1, 1);
            Check(restored, "A saved sale with no closing meter was not queued for a fresh read");
            var falcon = new Falcon();
            var pump = Attach(falcon, store);
            bool authorized = falcon.AuthorizeDispenser(1, 1);
            Check(!authorized, "Restart bypassed a missing closing meter");
            falcon.Report(pump, FuelPointStatusEnum.Idle);
            falcon.Meter(pump, 10150);
            falcon.GetDispenserValues(1, 1);
            var saved = store.IsSaleSaved(id, 10150);
            Check(saved, "The confirmed reading was not saved on the original review sale");
            authorized = falcon.AuthorizeDispenser(1, 1);
            Check(authorized, "An already saved review sale kept the dispenser blocked");
            var oldId = Guid.NewGuid();
            var laterId = Guid.NewGuid();
            var nozzleId = Guid.NewGuid();
            Program.CommitSale(oldId, true, -1, nozzleId);
            Program.CommitSale(laterId, false, 12000, nozzleId);
            restored = store.RestoreMissingReviewMeter(oldId, 1, 1, 2);
            Check(!restored, "A later sale's meter could be assigned to a historical gap");
        }

        private static void ExerciseMeterWithoutJournal()
        {
            var falcon = new Falcon();
            falcon.AddFuelPoint(1, 1, 1);
            var pump = falcon.Controller.FuelPoints[0];
            var nozzle = pump.Nozzles[0];
            nozzle.TotalVolume = 10000;
            falcon.MeterSample(pump, 10010);
            falcon.MeterSample(pump, 10020);
            Check(nozzle.QueryTotals, "A cached meter was accepted instead of the two reported readings");
            falcon.MeterSample(pump, 10010);
            Check(!nozzle.QueryTotals && nozzle.TotalVolume == 10010 && nozzle.LastTotalVolume == 10000,
                "The meter did not preserve the opening before the disputed samples");
        }

        private static void ExerciseDisputedMeter(string connection)
        {
            var controllerId = Guid.NewGuid();
            var store = new PendingDeliveryStore(controllerId, connection);
            var falcon = new Falcon();
            var pump = Attach(falcon, store);
            falcon.AuthorizeDispenser(1, 1);
            var opened = store.Load(pump).Single();
            falcon.Report(pump, FuelPointStatusEnum.Work);
            pump.DispensedVolume = 10;
            pump.DispensedAmount = 20;
            falcon.Report(pump, FuelPointStatusEnum.TransactionCompleted);

            decimal[] disputed = { 10002, 10001, 10000, 10002, 11000, 10999 };
            foreach (decimal reading in disputed)
            {
                falcon.MeterSample(pump, reading);
                var pending = store.Load(pump).Single();
                Check(pump.Nozzles[0].QueryTotals && pending.Id == opened.Id && pending.Opening == 10000 && !pending.EndTotal.HasValue,
                    "Disputed closing meter released or changed the pending delivery");
            }
            falcon.MeterSample(pump, 11000);
            var closed = store.Load(pump).Single();
            Check(!pump.Nozzles[0].QueryTotals && closed.Id == opened.Id && closed.Opening == 10000 && closed.EndTotal == 11000 &&
                closed.Volume == 10 && closed.Amount == 20 && !closed.NeedsReview, "The confirmed reading did not close the original sale correctly");
        }

        private static void ExerciseStatusQueue()
        {
            var queue = new ValueHolder();
            var work = new FuelPointValues { Status = FuelPointStatusEnum.Work, ActiveNozzle = 0, CurrentVolume = 1 };
            var lastDisplay = new FuelPointValues { Status = FuelPointStatusEnum.Work, ActiveNozzle = 0, CurrentVolume = 2 };
            var idle = new FuelPointValues { Status = FuelPointStatusEnum.Idle };
            var lift = new FuelPointValues { Status = FuelPointStatusEnum.Nozzle, ActiveNozzle = 0 };
            queue.AddValues(idle);
            queue.AddValues(lift);
            queue.AddValues(work);
            queue.AddValues(lastDisplay);
            queue.AddValues(idle);
            queue.AddValues(lift);
            queue.AddValues(work);
            FuelPointValues[] expected = { idle, lift, lastDisplay, idle, lift, work };
            foreach (var transition in expected)
            {
                var next = queue.GetValues();
                Check(next == transition, "A display update displaced the idle or lift transition for the next sale");
            }
            var remaining = queue.GetValues();
            Check(remaining == null, "Consecutive live displays accumulated in the status queue");
        }

        private static void ExerciseZeroMovement(string connection)
        {
            var optionalReadings = new SaleData();
            optionalReadings.TotalizerEnd = 0;
            Check(!optionalReadings.HasZeroMeterMovement, "A missing opening was treated as a measured zero");
            optionalReadings.TotalizerStart = 0;
            Check(optionalReadings.HasZeroMeterMovement, "Two measured zeroes should close an empty lift");

            var controllerId = Guid.NewGuid();
            var store = new PendingDeliveryStore(controllerId, connection);
            var falcon = new Falcon();
            var pump = Attach(falcon, store);
            falcon.AuthorizeDispenser(1, 1);
            falcon.Report(pump, FuelPointStatusEnum.Work);
            pump.DispensedVolume = 10;
            pump.DispensedAmount = 20;
            falcon.Report(pump, FuelPointStatusEnum.TransactionCompleted);
            falcon.Meter(pump, 10000);
            var remaining = store.Load(pump);
            Check(remaining.Length == 0, "A stale display persisted a shared totals sale");
            FuelPointValues values;
            while ((values = falcon.GetDispenserValues(1, 1)) != null)
                Check(values.Sale == null, "The empty lift was published as a sale");

            var row = new PendingDelivery { Id = Guid.NewGuid(), Nozzle = 1, Opening = 10000, UnitPrice = 2 };
            store.Open(pump, row);
            store.SaveClose(row, 10, 20, 10000, true);
            var restarted = new Falcon();
            var restoredPump = Attach(restarted, store);
            var restored = restoredPump.PendingDelivery.RestoreForProtocol();
            Check(restored == null, "A saved close was returned as the active physical delivery");
            var replay = restoredPump.PendingDelivery.Next();
            remaining = store.Load(restoredPump);
            Check(replay == null && remaining.Length == 0, "Restart replayed a closed zero-movement delivery");

            row = new PendingDelivery { Id = Guid.NewGuid(), Nozzle = 1, UnitPrice = 2 };
            store.Open(pump, row);
            store.SaveClose(row, 10, 20, 10000, true);
            restoredPump.PendingDelivery.RestoreForProtocol();
            replay = restoredPump.PendingDelivery.Next();
            Check(replay != null && replay.Sale.InvalidSale && !replay.Sale.HasZeroMeterMovement && replay.Sale.TotalizerStart < 0,
                "A missing opening was turned into an empty lift on replay");
        }

        private static void ExerciseFailedMeterLookup(string connection)
        {
            var controllerId = Guid.NewGuid();
            var store = new PendingDeliveryStore(controllerId, connection);
            var slowStore = new DelayedJournal(store) { FailNextLoad = true };
            var falcon = new Falcon();
            var pump = Attach(falcon, slowStore);
            var row = new PendingDelivery { Id = Guid.NewGuid(), Nozzle = 1, Opening = 10000, UnitPrice = 2 };
            store.Open(pump, row);
            var nozzle = pump.Nozzles[0];
            nozzle.QueryTotals = true;
            try
            {
                falcon.Meter(pump, 10020);
                bool loading = slowStore.Started.Wait(2000);
                Check(loading && !nozzle.QueryTotals, "A blocked journal requeued validated startup totals");
                bool authorized = falcon.AuthorizeDispenser(1, 1);
                Check(!authorized && !pump.QueryAuthorize, "A blocked journal allowed authorization");
                pump.ActiveNozzleIndex = -1;
                falcon.Report(pump, FuelPointStatusEnum.Idle);
                FuelPointValues values;
                bool sawIdle = false;
                while ((values = falcon.GetDispenserValues(1, 1)) != null)
                    sawIdle |= values.Status == FuelPointStatusEnum.Idle;
                Check(sawIdle, "The shared status queue stalled while the journal was blocked");
            }
            finally
            {
                slowStore.Resume.Set();
            }
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (!nozzle.QueryTotals && DateTime.UtcNow < deadline)
            {
                falcon.GetDispenserValues(1, 1);
                Thread.Sleep(10);
            }
            Check(nozzle.QueryTotals, "A recovered journal did not request fresh totals for its pending sale");
            falcon.RetryClose(1, 1);
            falcon.Meter(pump, 10100);
            var retained = store.Load(pump).Single();
            Check(retained.Id == row.Id && retained.NeedsReview && retained.EndTotal == 10100, "Retry lost the pending delivery or reused an old meter reading");
        }
    }
}
