using System;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ASFuelControl.Common;
using ASFuelControl.Common.Sales;
using ASFuelControl.Data.Implementation;
using ASFuelControl.EMR3;
using Data = ASFuelControl.Data;

internal static class Program
{
    // Replace only the serial exchange. Status, display, meter confirmation,
    // durable handoff and Dispenser.CreateSale use the production implementation.
    private sealed class Meter : Protocol
    {
        internal byte Status;
        internal int Counter;
        internal double Litres;

        internal override byte[] ExchangeReading(FuelPoint pump, byte[] request, int length, int timeout, int interval, string operation)
        {
            byte[] reply = new byte[length];
            if (request[3] == 'T')
            {
                reply[6] = Status;
            }
            else if (request[4] == 'l')
            {
                string digits = Counter.ToString("D9", CultureInfo.InvariantCulture);
                Encoding.ASCII.GetBytes(digits, 0, digits.Length, reply, 5);
            }
            else if (request[4] == 'K')
            {
                byte[] display = BitConverter.GetBytes(Litres);
                Array.Copy(display, 0, reply, 5, 8);
            }
            else
            {
                throw new InvalidOperationException("Unexpected EMR3 command.");
            }
            return reply;
        }
    }

    private static void Execute(string connection, string sql)
    {
        using (var db = new SqlConnection(connection))
        using (var command = new SqlCommand(sql, db))
        {
            db.Open();
            command.ExecuteNonQuery();
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static Guid Seed(string connection)
    {
        using (var db = new Data.DatabaseModel(connection))
        {
            db.PropagateSaveFailures = true;
            var schema = db.GetSchemaHandler();
            string ddl = schema.CreateDDLScript();
            string tables = Regex.Replace(ddl, @"(?im)^CREATE SCHEMA \[dbo\];?\s*$", "");
            schema.ForceExecuteDDLScript(tables);
            var user = new Data.ApplicationUser { ApplicationUserId = Data.DatabaseModel.CurrentUserId, UserName = "test", Password = "fixture" };
            var fuel = new Data.FuelType { FuelTypeId = Guid.NewGuid(), Name = "Diesel", Code = "D" };
            var protocol = new Data.DispenserProtocol { DispenserProtocolId = Guid.NewGuid(), ProtocolName = "EMR3" };
            var model = new Data.DispenserType { DispenserTypeId = Guid.NewGuid(), DispenserProtocolId = protocol.DispenserProtocolId, BrandName = "EMR3" };
            var probe = new Data.AtgProbeProtocol { AtgProbeProtocolId = Guid.NewGuid(), ProtocolName = "Fixture" };
            var probeType = new Data.AtgProbeType { AtgProbeTypeId = Guid.NewGuid(), AtgProbeProtocolId = probe.AtgProbeProtocolId, BrandName = "Fixture" };
            var controller = new Data.CommunicationController { CommunicationControllerId = Guid.NewGuid() };
            var dispenser = new Data.Dispenser { DispenserId = Guid.NewGuid(), CommunicationControllerId = controller.CommunicationControllerId, DispenserTypeId = model.DispenserTypeId, PumpSerialNumber = "P1" };
            var nozzle = new Data.Nozzle { NozzleId = Guid.NewGuid(), DispenserId = dispenser.DispenserId, FuelTypeId = fuel.FuelTypeId, Name = "N1" };
            var tank = new Data.Tank { TankId = Guid.NewGuid(), FuelTypeId = fuel.FuelTypeId, CommunicationControllerId = controller.CommunicationControllerId, AtgProbeTypeId = probeType.AtgProbeTypeId, TankSerialNumber = "T1" };
            var flow = new Data.NozzleFlow { NozzleFlowId = Guid.NewGuid(), TankId = tank.TankId, NozzleId = nozzle.NozzleId, FlowState = 1 };
            var type = new Data.InvoiceType { InvoiceTypeId = Guid.NewGuid(), Description = "EMR3 receipt", Abbreviation = "EMR" };
            var print = new Data.InvoicePrint { InvoicePrintId = Guid.NewGuid(), DefaultInvoiceType = type.InvoiceTypeId, DispenserId = dispenser.DispenserId };
            db.Add(user);
            db.Add(protocol);
            db.Add(model);
            db.Add(probe);
            db.Add(probeType);
            db.Add(fuel);
            db.Add(controller);
            db.Add(dispenser);
            db.Add(nozzle);
            db.Add(tank);
            db.Add(flow);
            db.Add(type);
            db.Add(print);
            db.SaveChanges();
            return nozzle.NozzleId;
        }
    }

    private static void Run(string connection, Guid nozzleId, byte firstWork, byte idle, int openingCounter, int expectedCount)
    {
        var store = new PendingDeliveryStore(Guid.NewGuid(), connection);
        var meter = new Meter { Counter = openingCounter, Status = idle };
        var controller = new EmrController { Controller = meter };
        controller.ConfigureDeliveryJournal(store);
        controller.AddFuelPoint(1, 1, 1);
        FuelPoint pump = meter.FuelPoints[0];
        Nozzle nozzle = pump.Nozzles[0];
        nozzle.UnitPrice = 2;
        meter.PollStatus(pump);
        meter.PollTotals(nozzle);
        meter.PollTotals(nozzle);
        meter.Status = firstWork;
        meter.PollStatus(pump); // No 0x04 nozzle lift.
        meter.PollStatus(pump);
        PendingDelivery opening = store.Load(pump).Single();
        decimal openingReading = openingCounter * 10m;
        Check(opening.Opening == openingReading, "Missed lift lost the last known opening totalizer.");
        meter.Litres = 10;
        meter.Status = idle;
        meter.PollStatus(pump);
        Check(nozzle.QueryTotals, "Return to idle did not request the closing meter.");
        meter.Counter += 100;
        meter.PollTotals(nozzle);
        meter.PollTotals(nozzle);
        using (var db = new Data.DatabaseModel(connection))
        {
            db.PropagateSaveFailures = true;
            Data.Nozzle hostNozzle = db.Nozzles.Single(n => n.NozzleId == nozzleId);
            for (int pass = 0; pass < 3; pass++)
            {
                meter.PollStatus(pump);
                meter.PollTotals(nozzle);
                meter.PollTotals(nozzle);
                controller.RetryClose(1, 1);
                FuelPointValues values;
                while ((values = controller.GetDispenserValues(1, 1)) != null)
                {
                    SaleData sale = values.Sale;
                    if (sale == null)
                    {
                        continue;
                    }
                    Check(!sale.InvalidSale && sale.DeliveryId == opening.Id, "Unexpected sale identity or review.");
                    Check(values.ActiveNozzle == nozzle.Index, "Sale was attributed to a different protocol nozzle.");
                    sale.NozzleId = nozzleId;
                    sale.TankData = new TankSaleData[0];
                    hostNozzle.Dispenser.CreateSale(sale);
                    db.SaveChanges();
                }
            }
        }
        using (var verify = new Data.DatabaseModel(connection))
        {
            var sale = verify.SalesTransactions.Single(s => s.SalesTransactionId == opening.Id);
            var line = sale.InvoiceLines.Single();
            Check(sale.TotalizerStart == openingReading && sale.TotalizerEnd == openingReading + 1000 && sale.Volume == 10 && sale.TotalPrice == 20, "Incorrect persisted sale.");
            Check(line.Invoice.TotalAmount == 20 && line.Volume == 10, "Incorrect linked invoice.");
            int sales = verify.SalesTransactions.Count();
            int invoices = verify.Invoices.Count();
            int lines = verify.InvoiceLines.Count();
            Check(sales == expectedCount && invoices == expectedCount && lines == expectedCount, "Duplicate sale or invoice.");
        }
        PendingDelivery[] outstanding = store.Load(pump);
        Check(outstanding.Length == 0, "Committed sale was left pending.");
    }

    private static void Main()
    {
        const string master = @"Data Source=(localdb)\MSSQLLocalDB;Initial Catalog=master;Integrated Security=true;Pooling=false";
        string database = "Emr3CloseTest_" + Guid.NewGuid().ToString("N");
        var options = new SqlConnectionStringBuilder(master) { InitialCatalog = database };
        string connection = options.ConnectionString;
        Execute(master, "CREATE DATABASE [" + database + "]");
        try
        {
            Data.DatabaseModel.ConnectionString = connection;
            Data.DatabaseModel.CurrentUserId = Guid.NewGuid();
            OptionHandler.ConnectionString = connection;
            Guid nozzle = Seed(connection);
            foreach (string name in new[] { "UpdateDatabase70.sql", "UpdateDatabase71.sql" })
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name);
                string sql = File.ReadAllText(path);
                Execute(connection, sql);
            }
            Run(connection, nozzle, 0x06, 0x40, 1000, 1);
            Run(connection, nozzle, 0x86, 0xC0, 1100, 2);
            Console.WriteLine("PASS: each missed lift produced exactly one persisted sale, invoice and linked line.");
        }
        finally
        {
            SqlConnection.ClearAllPools();
            Execute(master, "ALTER DATABASE [" + database + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + database + "]");
        }
    }
}
