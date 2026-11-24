using System;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Threading;
using ASFuelControl.Common;
using ASFuelControl.Common.Enumerators;
using ASFuelControl.Common.Sales;
using ASFuelControl.Data.Implementation;

namespace ASFuelControl.DartMithra
{
    // Only the serial exchange and elapsed time are simulated. The production protocol,
    // common controller queue, migration and SQL journal run in this test.
    public partial class DartMithraProtocol
    {
        internal void Tick(FuelPoint pump)
        {
            PumpDelivery state = Delivery(pump);
            state.NextCheck = DateTime.MinValue;
            DateTime expired = DateTime.Now.AddSeconds(-4);
            pump.SetExtendedProperty(FinalizationNextAttemptProperty, DateTime.MinValue);
            pump.SetExtendedProperty(FinalizationStartProperty, expired);
            pump.SetExtendedProperty("LastValidResponse", DateTime.Now);
            ProcessPump(pump);
        }

        internal void Receive(FuelPoint pump, byte[] frame)
        {
            AnalyzeDart(frame, pump);
        }

        internal void InitializeForReplay(FuelPoint pump)
        {
            BeginInitialization(pump, "test");
        }

        internal void ExpireResetRetry(FuelPoint pump)
        {
            PumpDelivery state = Delivery(pump);
            state.NextResetAttempt = DateTime.MinValue;
        }

        internal void ScheduleLiveRead(FuelPoint pump, bool statusDue)
        {
            string statusTimeKey = "dtGetStatus_" + pump.Address;
            DateTime lastStatusRequest = statusDue ? DateTime.MinValue : DateTime.Now;
            pump.SetExtendedProperty(statusTimeKey, lastStatusRequest);
            pump.SetExtendedProperty(LastLiveDisplayRequestProperty, DateTime.MinValue);
        }

        internal void ExpireCommunication(FuelPoint pump)
        {
            DateTime lastResponse = DateTime.Now.AddSeconds(-10);
            pump.SetExtendedProperty("LastValidResponse", lastResponse);
            ProcessPump(pump);
        }

        internal void WaitForRestore(FuelPoint pump)
        {
            var state = Delivery(pump);
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            do
            {
                Tick(pump);
                if (state.Loaded)
                    return;
                Thread.Sleep(10);
            } while (DateTime.UtcNow < deadline);
            throw new TimeoutException("The protocol did not restore its pending delivery.");
        }
    }

    internal sealed class ReplayProtocol : DartMithraProtocol
    {
        public int Meter;
        public int Volume;
        public int Amount;
        public bool DisplayAvailable;
        public bool MeterAvailable = true;
        public int Authorizations;
        public int Resets;
        public byte? PollStatus;
        public byte[] NextStatusOnPoll;
        private byte[] pendingStatusReply;

        public static byte[] Frame(int type, params byte[] data)
        {
            byte[] header = { 80, 48, (byte)type, (byte)data.Length };
            byte[] trailer = { 0, 0, 3, 250 };
            return header.Concat(data).Concat(trailer).ToArray();
        }

        private static byte[] Bcd(int value, int length)
        {
            byte[] bytes = new byte[length];
            for (int i = length - 1; i >= 0; i--)
            {
                bytes[i] = (byte)(((value / 10 % 10) << 4) + value % 10);
                value /= 100;
            }
            return bytes;
        }

        internal override byte[] ExecuteAndReadResponse(byte[] command, FuelPoint fp, int wait, bool retry, bool waitForData)
        {
            byte[] poll = Commands.Poll(1);
            if (NextStatusOnPoll != null)
            {
                byte[] statusCommand = Commands.GetStatus(1);
                if (command.SequenceEqual(statusCommand))
                {
                    pendingStatusReply = NextStatusOnPoll;
                    NextStatusOnPoll = null;
                    return new byte[] { 0x50, 0xC0, 0xFA };
                }
            }
            if (pendingStatusReply != null)
            {
                // This dispenser only retains the last request until the controller polls it.
                byte[] reply = pendingStatusReply;
                pendingStatusReply = null;
                if (command.SequenceEqual(poll))
                    return reply;
            }
            if (PollStatus.HasValue && command.SequenceEqual(poll))
                return Frame(1, PollStatus.Value);
            byte[] reset = Commands.Reset(1);
            if (command.SequenceEqual(reset))
            {
                Resets++;
                return new byte[] { 0x50, 0xC0, 0xFA };
            }
            byte[] authorize = Commands.Authorize(1);
            if (command.SequenceEqual(authorize))
                Authorizations++;
            foreach (var nozzle in fp.Nozzles)
            {
                byte[] totalRequest = Commands.RequestVolumeTotalizer(1, nozzle.Index);
                if (!MeterAvailable || !command.SequenceEqual(totalRequest))
                    continue;
                byte[] meter = Bcd(Meter, 5);
                byte[] record = new byte[] { (byte)nozzle.Index }.Concat(meter).ToArray();
                return Frame(0x65, record);
            }
            byte[] displayRequest = Commands.GetDisplay(1);
            if (DisplayAvailable && command.SequenceEqual(displayRequest))
            {
                byte[] volume = Bcd(Volume, 4);
                byte[] amount = Bcd(Amount, 4);
                byte[] record = volume.Concat(amount).ToArray();
                return Frame(2, record);
            }
            return new byte[0];
        }
    }

    internal class Program
    {
        private static readonly Guid ControllerId = Guid.NewGuid();
        private const string Master = @"Data Source=(localdb)\MSSQLLocalDB;Initial Catalog=master;Integrated Security=true";
        private static string testConnection;
        private static PendingDeliveryStore store;
        private static ReplayProtocol driver;
        private static Controller controller;
        private static FuelPoint pump;

        private static void Execute(string connectionString, string sql)
        {
            using (var connection = new SqlConnection(connectionString))
            using (var command = new SqlCommand(sql, connection))
            {
                connection.Open();
                command.ExecuteNonQuery();
            }
        }

        private static void CreateStationTable(string schema, string name)
        {
            string start = "CREATE TABLE [dbo].[" + name + "](";
            int position = schema.IndexOf(start, StringComparison.Ordinal);
            int end = schema.IndexOf("\nGO", position, StringComparison.Ordinal);
            string table = schema.Substring(position, end - position);
            Execute(testConnection, table);
        }

        internal static void CommitSale(Guid id, bool invalid, decimal end = 11200, Guid? nozzle = null)
        {
            const string sql = @"INSERT dbo.SalesTransaction (SalesTransactionId,UsagePeriodId,IsLocked,CRC,
                NozzleId,TotalizerStart,TotalizerEnd,TransactionTimeStamp,Volume,VolumeNormalized,
                TemperatureStart,TemperatureEnd,UnitPrice,TotalPrice,ApplicationUserId,InvalidSale)
                VALUES (@id,NEWID(),0,0,@nozzle,10000,@end,GETDATE(),12,12,15,15,2,24,NEWID(),@invalid)";
            using (var connection = new SqlConnection(testConnection))
            using (var command = new SqlCommand(sql, connection))
            {
                command.Parameters.AddWithValue("@id", id);
                command.Parameters.AddWithValue("@invalid", invalid);
                command.Parameters.AddWithValue("@end", end);
                var nozzleId = nozzle ?? Guid.NewGuid();
                command.Parameters.AddWithValue("@nozzle", nozzleId);
                connection.Open();
                command.ExecuteNonQuery();
            }
        }

        private static void CommitInvoiceLine(Guid id)
        {
            const string sql = @"INSERT dbo.InvoiceLine (InvoiceLineId,InvoiceId,Volume,VolumeNormalized,
                Temperature,FuelDensity,UnitPrice,TotalPrice,VatAmount,VatPercentage,SaleTransactionId,
                FuelTypeId,DiscountAmount) VALUES (NEWID(),NEWID(),12,12,15,1,2,24,0,0,@id,NEWID(),0)";
            using (var connection = new SqlConnection(testConnection))
            using (var command = new SqlCommand(sql, connection))
            {
                command.Parameters.AddWithValue("@id", id);
                connection.Open();
                command.ExecuteNonQuery();
            }
        }

        private static void CheckConfirmationTimeout(Guid id)
        {
            using (var connection = new SqlConnection(testConnection))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                using (var command = new SqlCommand("SELECT DeliveryId FROM dbo.PendingDelivery WITH (TABLOCKX,HOLDLOCK)", connection, transaction))
                {
                    command.ExecuteScalar();
                    bool timedOut = false;
                    try
                    {
                        store.Release(id, false);
                    }
                    catch (SqlException ex)
                    {
                        timedOut = ex.Number == -2;
                    }
                    Require(timedOut, "Expected a confirmation timeout");
                    transaction.Rollback();
                }
            }
            PendingDelivery retained = store.Load(pump).SingleOrDefault();
            Require(retained != null && retained.Id == id, "SQL timeout lost the pending delivery");
        }

        private static void Require(bool expected, string message)
        {
            if (!expected)
                throw new Exception(message);
        }

        private static void Connect()
        {
            driver = new ReplayProtocol();
            controller = new Controller { Controller = driver };
            store = new PendingDeliveryStore(ControllerId, testConnection);
            controller.ConfigureDeliveryJournal(store);
            controller.AddFuelPoint(1, 1, 1);
            pump = driver.FuelPoints[0];
            pump.Nozzles[0].UnitPrice = 2;
            driver.WaitForRestore(pump);
        }

        private static void ExerciseRestartWithClosedDelivery()
        {
            Guid id = Guid.NewGuid();
            var journal = new PendingDeliveryStore(id, testConnection);
            driver = new ReplayProtocol { PollStatus = 0, Meter = 12300 };
            controller = new Controller { Controller = driver };
            controller.ConfigureDeliveryJournal(journal);
            controller.AddFuelPoint(1, 1, 2);
            pump = driver.FuelPoints[0];
            var row = new PendingDelivery { Id = Guid.NewGuid(), Nozzle = 1, Opening = 11300, UnitPrice = 2 };
            journal.Open(pump, row);
            journal.SaveClose(row, 10, 20, 12300, false);
            driver.InitializeForReplay(pump);
            driver.WaitForRestore(pump);
            driver.Tick(pump);
            driver.Tick(pump);
            decimal meter = controller.GetNozzleTotalizer(1, 1, 2);
            Require(meter == 12300 && pump.Status == FuelPointStatusEnum.Idle, "A saved delivery blocked the physical pump after restart");
            driver.PollStatus = null;
            driver.ExpireCommunication(pump);
            Require(pump.Status == FuelPointStatusEnum.Offline, "Communication loss was masked by delivery recovery");
            var retained = journal.Load(pump).Single();
            Require(retained.Id == row.Id && retained.EndTotal == 12300, "Communication loss changed the pending sale");
        }

        private static void ExerciseLostClosingResponse()
        {
            Guid controllerId = Guid.NewGuid();
            store = new PendingDeliveryStore(controllerId, testConnection);
            var journal = new DelayedJournal(store) { LoseClosingResponse = true };
            journal.Resume.Set();
            driver = new ReplayProtocol();
            controller = new Controller { Controller = driver };
            controller.ConfigureDeliveryJournal(journal);
            controller.AddFuelPoint(1, 1, 1);
            pump = driver.FuelPoints[0];
            pump.Nozzles[0].UnitPrice = 2;
            driver.WaitForRestore(pump);
            Lift(20000);
            driver.DisplayAvailable = true;
            driver.Volume = 500;
            driver.Amount = 1000;
            driver.Meter = 20500;
            Report(1, 5);
            for (int i = 0; i < 5 && journal.LoseClosingResponse; i++)
                driver.Tick(pump);
            Require(!journal.LoseClosingResponse, "The replay never reached the closing commit");
            driver.WaitForRestore(pump);
            var saved = store.Load(pump).Single();
            var sale = Drain();
            Require(saved.EndTotal == 20500 && sale != null && sale.SalesId == saved.Id && pump.Status == FuelPointStatusEnum.Idle,
                "A lost commit response blocked the dispenser or lost the original sale");
        }

        private static void ExercisePollingDuringRestore()
        {
            driver = new ReplayProtocol { PollStatus = 0, Meter = 12300 };
            controller = new Controller { Controller = driver };
            store = new PendingDeliveryStore(ControllerId, testConnection);
            var slowStore = new DelayedJournal(store);
            controller.ConfigureDeliveryJournal(slowStore);
            controller.AddFuelPoint(1, 1, 1);
            pump = driver.FuelPoints[0];
            driver.InitializeForReplay(pump);
            pump.QueryAuthorize = true;
            try
            {
                driver.Tick(pump);
                bool loading = slowStore.Started.Wait(2000);
                Require(loading && pump.Initialized && pump.Status == FuelPointStatusEnum.Idle, "Idle dispenser could not initialize while the journal was blocked");
                decimal counter = controller.GetNozzleTotalizer(1, 1, 1);
                Require(counter == 12300, "Initialization did not publish the real meter");
                driver.PollStatus = 7;
                driver.Tick(pump);
                Require(pump.Status == FuelPointStatusEnum.Close && driver.Authorizations == 0, "Closed dispenser or authorization changed during recovery");
                bool sawClosed = false;
                FuelPointValues values;
                while ((values = controller.GetDispenserValues(1, 1)) != null)
                    sawClosed |= values.Status == FuelPointStatusEnum.Close;
                Require(sawClosed, "The closed status did not reach the consumer while the journal was blocked");
            }
            finally
            {
                slowStore.Resume.Set();
            }
            driver.WaitForRestore(pump);
        }

        private static void Report(int type, params byte[] data)
        {
            byte[] frame = ReplayProtocol.Frame(type, data);
            driver.Receive(pump, frame);
        }

        private static void Lift(int opening)
        {
            driver.Meter = opening;
            Report(1, 1);
            Report(3, 0, 0, 0, 0x11);
            driver.Tick(pump);
        }

        private static SaleData Drain()
        {
            SaleData sale = null;
            FuelPointValues values;
            while ((values = controller.GetDispenserValues(1, 1)) != null)
            {
                if (values.Sale != null)
                {
                    Require(sale == null, "Duplicate delivery in controller queue");
                    sale = values.Sale;
                }
            }
            return sale;
        }

        private static void ExerciseDelivery()
        {
            Connect();
            Lift(10000);
            PendingDelivery opening = store.Load(pump).SingleOrDefault();
            Require(opening != null && opening.Opening == 10000, "Missing opening snapshot");
            driver.Meter = 11200;
            driver.Volume = 1200;
            driver.Amount = 2400;
            driver.DisplayAvailable = true;
            Report(1, 5); // No Work report.
            Report(1, 6);
            pump.Status = FuelPointStatusEnum.Offline;
            Report(1, 0);
            Require(pump.Status == FuelPointStatusEnum.GetEndTotals, "A responding pump stayed offline during sale close");
            driver.MeterAvailable = false;
            driver.Tick(pump);
            Report(3, 0, 0, 0, 0x11); // Next lift while the closing read is unavailable.
            pump.QueryAuthorize = true;
            PendingDelivery held = store.Load(pump).SingleOrDefault();
            Require(held.Id == opening.Id && held.Closing, "New lift replaced pending sale");
            Require(driver.Resets == 0 && driver.Authorizations == 0, "Reset or authorization escaped an unfinished closing read");
            Report(3, 0, 0, 0, 1); // The next customer returns the nozzle before the meter is available.
            driver.MeterAvailable = true;
            for (int i = 0; i < 5; i++)
                driver.Tick(pump);
            SaleData sale = Drain();
            Require(driver.Authorizations == 0, "Overlapping delivery authorized");
            Require(pump.Status == FuelPointStatusEnum.Idle, "The dispenser waited for invoice persistence after its validated close");
            Require(sale != null && sale.SalesId == opening.Id && sale.TotalVolume == 12 && sale.TotalPrice == 24 && !sale.InvalidSale, "Missed Work did not close correctly");
            CheckConfirmationTimeout(sale.SalesId);
            Connect(); // Crash after handoff but before commit.
            SaleData replay = Drain();
            Require(replay != null && replay.SalesId == sale.SalesId, "Replay changed identity");
            CommitSale(sale.SalesId, false);
            driver.Tick(pump);
            Require(store.Load(pump).SingleOrDefault() != null, "Released without invoice confirmation");
            CommitInvoiceLine(sale.SalesId);
            Connect(); // Crash after commit but before successful acknowledgement.
            var duplicate = Drain();
            var remaining = store.Load(pump);
            Require(duplicate == null && remaining.Length == 0, "Committed sale replayed");
        }

        private static void ExerciseTimeout(bool partial)
        {
            Connect();
            Lift(20000);
            Report(1, 4);
            if (partial)
            {
                Report(2, 0, 0, 2, 0, 0, 0, 4, 0);
                driver.Volume = 200;
                driver.Amount = 400;
                driver.DisplayAvailable = true;
            }
            driver.Meter = 21000;
            Report(1, 5);
            for (int i = 0; i < 4; i++)
                driver.Tick(pump);
            driver.Tick(pump);
            driver.Tick(pump);
            SaleData sale = Drain();
            decimal expectedDisplay = partial ? 2 : 0;
            Require(sale != null && sale.InvalidSale && sale.DisplayVolume == expectedDisplay && sale.TotalizerEnd - sale.TotalizerStart == 1000, "Incorrect discrepancy evidence");
            CommitSale(sale.SalesId, true, sale.TotalizerEnd);
            controller.RetryClose(1, 1);
            Drain();
            Require(store.Load(pump).SingleOrDefault() == null, "Reviewed sale not acknowledged");
        }

        private static void ExerciseLateDisplayAndNextLift()
        {
            Connect();
            Lift(30000);
            Connect(); // Opening saved, app stopped before seeing Work or the final display.
            driver.Meter = 30500;
            Report(1, 1);
            Report(3, 0, 0, 0, 0x11);
            driver.Tick(pump);
            Require(Drain() == null, "Sale closed without a confirmed meter");
            driver.Volume = 500;
            driver.Amount = 1000;
            driver.DisplayAvailable = true;
            for (int i = 0; i < 4; i++)
                driver.Tick(pump);
            SaleData sale = Drain();
            Require(sale != null && !sale.InvalidSale && sale.TotalVolume == 5, "Late display did not resolve the pending close");
            driver.Tick(pump);
            driver.Tick(pump);
            PendingDelivery[] backlog = store.Load(pump);
            var next = backlog.SingleOrDefault(r => !r.EndTotal.HasValue);
            Require(backlog.Length == 2, "The pending invoice prevented the next lift or lost the previous close");
            Require(next != null && next.Id != sale.SalesId && next.Opening == 30500, "Deferred lift did not get its own opening reading");
            pump.QueryAuthorize = true;
            driver.Tick(pump);
            Require(driver.Authorizations == 0, "The second authorization escaped before the previous sale was saved");
            CommitSale(sale.SalesId, false, sale.TotalizerEnd);
            controller.RetryClose(1, 1);
            Drain();
            pump.QueryAuthorize = true;
            driver.Tick(pump);
            Require(driver.Authorizations == 1, "The second authorization waited for invoice processing after the sale was saved");
            Connect(); // Both the completed delivery and the new opening exist.
            driver.Meter = 30500;
            var active = store.Load(pump).Single(r => !r.EndTotal.HasValue);
            var replay = Drain();
            Require(replay != null && replay.SalesId == sale.SalesId && active.Id == next.Id, "Restart confused the active opening with the previous invoice");
            CommitInvoiceLine(sale.SalesId);
            controller.RetryClose(1, 1);
            Drain();
            // The final display still contains the previous 5 L / 10 sale.
            driver.Volume = 500;
            driver.Amount = 1000;
            driver.DisplayAvailable = true;
            Report(3, 0, 0, 0, 0);
            for (int i = 0; i < 5; i++)
                driver.Tick(pump);
            var remaining = store.Load(pump);
            var phantom = Drain();
            Require(remaining.Length == 0 && phantom == null && pump.Status == FuelPointStatusEnum.Idle, "Stale display on an empty lift generated a sale or blocked the pump");
        }

        private static void ExerciseResetBeforeLift()
        {
            Connect();
            driver.Meter = 15268295;
            // The captured frame reports the previous sale completed and nozzle 1
            // still lifted at a price of 1.959. Repeated polls return the same frame.
            byte[] completedWithLift = { 0x50, 0x3E, 1, 1, 5, 3, 4, 0, 0x19, 0x59, 0x11, 0x23, 0x3F, 3, 0xFA };
            driver.Receive(pump, completedWithLift);
            driver.Tick(pump);
            driver.Receive(pump, completedWithLift);
            driver.Tick(pump);
            PendingDelivery[] rows = store.Load(pump);
            Require(driver.Resets == 1 && driver.Authorizations == 0 && rows.Length == 0, "Stale completion or RESET ACK started a delivery");

            Report(3, 0, 0, 0, 1);
            Report(1, 1);
            driver.Tick(pump);
            rows = store.Load(pump);
            Require(pump.ActiveNozzle == null && rows.Length == 0, "Late RESET confirmation revived a returned nozzle");

            driver.Receive(pump, completedWithLift);
            driver.ExpireResetRetry(pump);
            driver.Tick(pump);
            Require(driver.Resets == 2, "A new lift did not send RESET");
            driver.ExpireResetRetry(pump);
            driver.Tick(pump);
            Require(driver.Resets == 2, "Silence retried RESET without a fresh completed status");
            driver.Receive(pump, completedWithLift);
            driver.Tick(pump);
            Require(driver.Resets == 3 && driver.Authorizations == 0, "Confirmed stale completion did not retry RESET");
            Report(1, 1);
            driver.Tick(pump);
            Report(1, 1);
            Report(3, 0, 0x19, 0x59, 0x11);
            rows = store.Load(pump);
            Require(rows.Length == 1 && rows[0].Opening == 15268295 && !rows[0].Closing, "Repeated RESET status closed the new opening");
            pump.QueryAuthorize = true;
            driver.Tick(pump);
            Report(1, 2);
            Report(3, 0, 0x19, 0x59, 0x11);
            pump.QueryAuthorize = true;
            driver.Tick(pump);
            Require(driver.Authorizations == 1 && pump.Status == FuelPointStatusEnum.Ready, "Confirmed authorization did not stay Ready with nozzle raised");

            driver.DisplayAvailable = true;
            Report(3, 0, 0, 0, 1);
            for (int i = 0; i < 5; i++)
                driver.Tick(pump);
            rows = store.Load(pump);
            Require(rows.Length == 0 && pump.Status == FuelPointStatusEnum.Idle, "Empty test lift was not released");
        }

        private static void ExerciseNozzleDownOnStatusPoll()
        {
            Connect();
            pump.Nozzles[0].UnitPrice = 1.959M;
            Lift(15268425);
            Report(1, 4);
            driver.Meter = 15268581;
            driver.Volume = 156;
            driver.Amount = 306;
            driver.DisplayAvailable = true;
            driver.ScheduleLiveRead(pump, false);
            driver.Tick(pump);
            Require(pump.Status == FuelPointStatusEnum.Work && pump.DispensedVolume == 1.56M && pump.DispensedAmount == 3.06M,
                "The live display did not update between status checks");

            // Actual COM12 nozzle-down frame. Both the status and display timers are due.
            driver.NextStatusOnPoll = new byte[] { 0x50, 0x3A, 3, 4, 0, 0x19, 0x59, 1, 0x44, 0x9B, 3, 0xFA };
            driver.ScheduleLiveRead(pump, true);
            driver.Tick(pump);
            PendingDelivery[] rows = store.Load(pump);
            Require(rows.Length == 1 && rows[0].Closing && pump.Status == FuelPointStatusEnum.TransactionCompleted,
                "GetDisplay displaced nozzle-down before the status poll");
            for (int i = 0; i < 5; i++)
                driver.Tick(pump);
            SaleData sale = Drain();
            Require(sale != null && !sale.InvalidSale && sale.TotalVolume == 1.56M && sale.TotalPrice == 3.06M,
                "The polled nozzle return did not produce the metered sale");
        }

        private static void Main()
        {
            Guid run = Guid.NewGuid();
            string name = "MithraCloseTest_" + run.ToString("N");
            Execute(Master, "CREATE DATABASE [" + name + "]");
            try
            {
                var settings = new SqlConnectionStringBuilder(Master);
                settings.InitialCatalog = name;
                testConnection = settings.ConnectionString;
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UpdateDatabase70.sql");
                string migration = File.ReadAllText(path);
                Execute(testConnection, migration);
                Execute(testConnection, migration);
                // Recreate the deployed v70 name and seed a live row before the upgrade.
                Execute(testConnection, "EXEC sp_rename N'dbo.PendingDelivery', N'MithraPendingDelivery'");
                Execute(testConnection, "INSERT dbo.MithraPendingDelivery(DeliveryId,ControllerId,Channel,Address,Nozzle,Opening,UnitPrice) VALUES ('00000000-0000-0000-0000-000000000071',NEWID(),9,9,1,-1,2)");
                string upgradePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UpdateDatabase71.sql");
                string upgrade = File.ReadAllText(upgradePath);
                Execute(testConnection, upgrade);
                Execute(testConnection, upgrade);
                Execute(testConnection, "IF NOT EXISTS(SELECT 1 FROM dbo.PendingDelivery WHERE DeliveryId='00000000-0000-0000-0000-000000000071' AND Opening IS NULL) RAISERROR('Existing delivery lost during rename',16,1)");
                string schemaPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CreateDatabase.sql");
                string schema = File.ReadAllText(schemaPath);
                CreateStationTable(schema, "SalesTransaction");
                CreateStationTable(schema, "InvoiceLine");
                Execute(testConnection, "ALTER TABLE dbo.SalesTransaction ADD InvalidSale bit NULL");
                SharedCloseTests.Run(testConnection);
                ExercisePollingDuringRestore();
                ExerciseRestartWithClosedDelivery();
                ExerciseLostClosingResponse();
                ExerciseResetBeforeLift();
                Console.WriteLine("Passed captured Mithra reset, nozzle return, retry and Ready-state sequence.");
                ExerciseDelivery();
                ExerciseTimeout(false);
                ExerciseTimeout(true);
                ExerciseLateDisplayAndNextLift();
                ExerciseNozzleDownOnStatusPoll();
                Console.WriteLine("Passed live display and deferred nozzle-down polling through sale close.");
                Console.WriteLine("Passed lift race, missed Work, duplicate completion, empty/partial timeout, manual review and restart on both sides of commit.");
            }
            finally
            {
                SqlConnection.ClearAllPools();
                Execute(Master, "DROP DATABASE [" + name + "]");
            }
        }
    }
}
