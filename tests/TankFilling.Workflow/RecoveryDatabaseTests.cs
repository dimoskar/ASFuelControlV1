using System;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using ASFuelControl.Common.Sales;
using ASFuelControl.Data;

internal static class RecoveryDatabaseTests
{
    private const string Master = @"Data Source=(localdb)\MSSQLLocalDB;Initial Catalog=master;Integrated Security=true";
    private static readonly Guid First = new Guid("160DC458-7C40-4B18-895C-74E379305913");
    private static readonly Guid Second = new Guid("FD94E29A-4810-445D-A77C-879EBA132D71");
    private static readonly DateTime Start = new DateTime(2026, 11, 23, 10, 0, 0);

    public static void Run()
    {
        string name = "TankRecoveryTest_" + Guid.NewGuid().ToString("N");
        var settings = new SqlConnectionStringBuilder(Master) { InitialCatalog = name };
        string connection = settings.ConnectionString;
        Execute(Master, "CREATE DATABASE [" + name + "]");
        try
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\..");
            string scripts = Path.Combine(root, @"ASFuelControl.Windows\DBScripts");
            string schema = Read(scripts, "CreateDatabase.sql");
            CreateStationTable(connection, schema, "TankFilling");
            CreateStationTable(connection, schema, "InvoiceLine");
            Execute(connection, "ALTER TABLE dbo.TankFilling ADD SignSignature nvarchar(255) NULL");
            string operations = Read(scripts, "UpdateDatabase69.sql");
            Execute(connection, operations);
            string repair = Read(root, @"ImplementationDocs\RearmStaleTankFillingOperations_20261123.sql");
            string apply = repair.Replace("DECLARE @ApplyChanges bit = 0", "DECLARE @ApplyChanges bit = 1");
            Guid tank = Guid.NewGuid();
            Guid secondTank = Guid.NewGuid();
            string seed = @"INSERT dbo.TankFillingOperation(OperationId,TankId,Mode,State,IsLiterCheck,DeliveryStarted)
                            VALUES (@id,@tank,0,3,0,'20261123 10:00:00')";
            Execute(connection, seed, First, tank);
            Execute(connection, seed, Second, secondTank);
            Execute(connection, repair);
            CheckStates(connection, 3);

            string migrate = Read(scripts, "UpdateDatabase72.sql");
            Execute(connection, migrate);
            Execute(connection, migrate);
            string groups = Read(scripts, "UpdateDatabase73.sql");
            Execute(connection, groups);
            Execute(connection, groups);
            string extractions = Read(scripts, "UpdateDatabase74.sql");
            Execute(connection, extractions);
            Execute(connection, extractions);
            var operation = new TankFillingData { OperationId = First, TankId = tank, DeliveryStarted = Start };
            DatabaseModel.CurrentUserId = Guid.NewGuid();
            Guid fillingId;
            using (var db = new DatabaseModel(connection))
            {
                var existing = db.FindFillingForOperation(operation);
                Check(existing == null, "A new operation matched an existing filling.");
                var filling = new TankFilling { TankId = tank, OperationId = First, TransactionTime = Start, TransactionTimeEnd = Start };
                db.Add(filling);
                db.SaveChanges();
                fillingId = filling.TankFillingId;
            }
            using (var retry = new DatabaseModel(connection))
            {
                var existing = retry.FindFillingForOperation(operation);
                Check(existing != null && existing.OperationId == First && existing.TankFillingId == fillingId && fillingId != First, "A fresh context did not recover the committed filling by operation ID.");
                var other = new TankFillingData { OperationId = Guid.NewGuid(), TankId = tank, DeliveryStarted = Start };
                var nearby = retry.FindFillingForOperation(other);
                Check(nearby == null, "A different identified operation at the same time was adopted.");
                var otherFilling = new TankFilling { TankId = tank, OperationId = other.OperationId, TransactionTime = Start, TransactionTimeEnd = Start };
                retry.Add(otherFilling);
                retry.SaveChanges();
            }
            ExpectSqlError(connection, "UPDATE dbo.TankFilling SET OperationId='" + First + "'", 2601);
            ExpectSqlError(connection, apply, 51008);
            CheckStates(connection, 3);
            Execute(connection, "DELETE FROM dbo.TankFilling WHERE OperationId<>@id; UPDATE dbo.TankFilling SET OperationId = NULL", First);
            using (var legacy = new DatabaseModel(connection))
            {
                bool refused = false;
                try
                {
                    legacy.FindFillingForOperation(operation);
                }
                catch (InvalidOperationException ex)
                {
                    refused = ex.Message.Contains("Review legacy tank filling");
                }
                Check(refused, "A timestamp-only legacy match was accepted.");
            }
            ExpectSqlError(connection, apply, 51008);
            Guid line = Guid.NewGuid();
            Execute(connection, @"INSERT dbo.InvoiceLine(InvoiceLineId, InvoiceId, TankId, TankFillingId,
                Volume, VolumeNormalized, TotalPrice, UnitPrice, VatAmount, VatPercentage, DiscountAmount, Temperature, FuelDensity, FuelTypeId)
                VALUES(@id,NEWID(),@tank,(SELECT TankFillingId FROM dbo.TankFilling),0,0,0,0,0,0,0,0,0,NEWID())", line, tank);
            Execute(connection, "UPDATE dbo.TankFillingOperation SET InvoiceLineId=@id WHERE TankId=@tank", line, tank);
            operation.InvoiceLineId = line;
            using (var linked = new DatabaseModel(connection))
            {
                var existing = linked.FindFillingForOperation(operation);
                Check(existing != null && existing.TankFillingId == fillingId, "A linked legacy filling was not recovered.");
            }
            ExpectSqlError(connection, apply, 51006);
            CheckStates(connection, 3);
            using (var adoption = new DatabaseModel(connection))
            {
                var existing = adoption.FindFillingForOperation(operation);
                existing.OperationId = First;
                adoption.SaveChanges();
            }
            operation.InvoiceLineId = Guid.Empty;
            using (var recovered = new DatabaseModel(connection))
            {
                var adopted = recovered.FindFillingForOperation(operation);
                Check(adopted != null && adopted.OperationId == First && adopted.TankFillingId == fillingId, "A linked legacy filling lost its operation ID on restart.");
            }
            Execute(connection, "DELETE FROM dbo.InvoiceLine; DELETE FROM dbo.TankFilling; UPDATE dbo.TankFillingOperation SET InvoiceLineId=NULL");
            Execute(connection, apply);
            CheckStates(connection, 4);
            string auditSchema = Read(scripts, "UpdateDatabase14.sql");
            CreateStationTable(connection, auditSchema, "ChangeLog");
            VerifyLargeHistoryClose(connection, schema, tank);
            VerifyGroupClose(connection, tank);
            Console.WriteLine("Passed ORM recovery, ambiguous timestamps, invoice links, migration and repair guards.");
        }
        finally
        {
            SqlConnection.ClearAllPools();
            Execute(Master, "ALTER DATABASE [" + name + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + name + "]");
        }
    }

    private static void VerifyLargeHistoryClose(string connection, string schema, Guid tankId)
    {
        string[] tables = { "Tank", "TankSetting", "FuelType", "UsagePeriod", "TankPrice", "Titrimetry", "TitrimetryLevel", "ApplicationUser", "NozzleFlow", "SalesTransaction", "TankSale", "Option" };
        foreach (string table in tables)
        {
            CreateStationTable(connection, schema, table);
        }
        Execute(connection, @"ALTER TABLE dbo.Tank ADD AlarmThreshold int NULL;
            ALTER TABLE dbo.FuelType ADD SupportsSupplyNumber bit NULL, ExcludeFromBalance bit NULL;
            ALTER TABLE dbo.Titrimetry ADD PrintDate datetime NULL, DocumentSign nvarchar(100) NULL, UncertaintyLevel decimal NULL;
            ALTER TABLE dbo.TitrimetryLevel ADD UncertaintyVolume decimal NULL, UncertaintyPercent decimal NULL;
            ALTER TABLE dbo.ApplicationUser ADD PasswordEncrypted nvarchar(255) NULL;
            ALTER TABLE dbo.InvoiceLine ADD InvoiceRelationId uniqueidentifier NULL, UnitPriceWhole decimal NULL,
                DiscountAmountWhole decimal NULL, UnitPriceRetail decimal NULL, DiscountAmountRetail decimal NULL, DiscountPercentage decimal NULL;");
        Execute(connection, @"DECLARE @fuel uniqueidentifier=NEWID(), @calibration uniqueidentifier=NEWID(), @period uniqueidentifier=NEWID();
            INSERT dbo.FuelType(FuelTypeId,Name,Code,ThermalCoeficient,EnumeratorValue,BaseDensity) VALUES(@fuel,'Diesel','D',0,1,830);
            INSERT dbo.Tank(TankId,FuelTypeId,TotalVolume,OffsetVolume,PhysicalState,Channel,Address,AtgProbeTypeId,CommunicationControllerId,
                MaxWaterHeight,MinFuelHeight,MaxFuelHeight,TankNumber,TankSerialNumber,FuelLevel,WaterLevel,Temperatire,OffestWater)
                VALUES(@tank,@fuel,50000,10,0,1,1,NEWID(),NEWID(),10,0,2000,3,'TEST',110,1,18,0);
            INSERT dbo.UsagePeriod VALUES(@period,'20200101',NULL,0);
            DECLARE @nozzle uniqueidentifier=NEWID(), @sale uniqueidentifier=NEWID();
            INSERT dbo.NozzleFlow VALUES(NEWID(),@nozzle,@tank,1);
            INSERT dbo.SalesTransaction(SalesTransactionId,UsagePeriodId,IsLocked,CRC,NozzleId,TotalizerStart,TotalizerEnd,
                TransactionTimeStamp,Volume,VolumeNormalized,TemperatureStart,TemperatureEnd,UnitPrice,TotalPrice,ApplicationUserId)
                VALUES(@sale,@period,0,0,@nozzle,0,10,'20200102',10,10,15,15,1,10,NEWID());
            INSERT dbo.TankSale VALUES(NEWID(),@sale,NEWID(),100,90,100,90,15,15,0,11,9,830),
                (NEWID(),@sale,@tank,500,490,500,490,15,15,0,50,49,830);
            INSERT dbo.Titrimetry(TitrimetryId,TankId,TitrationDate) VALUES(@calibration,@tank,'20200101');
            SELECT TOP (10000) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) n INTO #history FROM sys.all_objects a CROSS JOIN sys.all_objects b;
            INSERT dbo.TitrimetryLevel(TitrimetryLevelId,TitrimetryId,Height,Volume) SELECT NEWID(),@calibration,n,n*10 FROM #history;
            INSERT dbo.TankPrice SELECT NEWID(),@tank,1,DATEADD(second,n,'20200101'),830 FROM #history;
            INSERT dbo.TankFilling(TankFillingId,UsagePeriodId,TankId,TankPriceId,TransactionTime,Volume,VolumeNormalized,
                TankTemperatureStart,TankTemperatureEnd,IsLocked,CRC,TransactionTimeEnd,LevelStart,LevelEnd,FuelDensity,VolumeReal,VolumeRealNormalized,ApplicationUserId)
                SELECT NEWID(),@period,@tank,NEWID(),'20200101',100,100,10,10,0,0,DATEADD(second,n,'20200101'),10,20,830,100,100,NEWID() FROM #history;
            INSERT dbo.InvoiceLine(InvoiceLineId,InvoiceId,TankId,Volume,VolumeNormalized,TotalPrice,UnitPrice,VatAmount,VatPercentage,DiscountAmount,Temperature,FuelDensity,FuelTypeId,
                UnitPriceWhole,DiscountAmountWhole,UnitPriceRetail,DiscountAmountRetail,DiscountPercentage)
                VALUES(@id,NEWID(),@tank,200,200,400,2,0,0,0,18,830,@fuel,0,0,0,0,0);", First, tankId);

        Execute(connection, "INSERT dbo.ApplicationUser(ApplicationUserId,UserName,Password,UserLevel) VALUES(@id,'test','',0)", DatabaseModel.CurrentUserId);
        DatabaseModel.ConnectionString = connection;
        ASFuelControl.Data.Implementation.OptionHandler.ConnectionString = connection;
        var start = new ASFuelControl.Common.TankValues { FuelHeight = 100, CurrentTemperatur = 15, LastMeasureTime = Start };
        var end = new ASFuelControl.Common.TankValues { FuelHeight = 120, CurrentTemperatur = 18 };
        using (var interrupted = new DatabaseModel(connection))
        {
            interrupted.PropagateSaveFailures = true;
            var tank = interrupted.Tanks.Single(t => t.TankId == tankId);
            var filling = tank.CreateTankFilling(First, start, end, Start);
            filling.OperationId = First;
            interrupted.BeforeInsert += FailSave;
            try
            {
                interrupted.SaveChanges();
                throw new Exception("The allocation failure was swallowed during save.");
            }
            catch (OutOfMemoryException)
            {
                // Disposing this attempt must leave its invoice line available for retry.
            }
        }
        Execute(connection, @"IF EXISTS (SELECT 1 FROM dbo.TankFilling WHERE OperationId=@id)
            OR EXISTS (SELECT 1 FROM dbo.InvoiceLine WHERE InvoiceLineId=@id AND TankFillingId IS NOT NULL)
            OR (SELECT COUNT(*) FROM dbo.TankPrice) <> 10000
            THROW 51000, 'The interrupted close partially committed', 1;", First);
        using (var db = new DatabaseModel(connection))
        {
            db.PropagateSaveFailures = true;
            int historyObjects = 0;
            void CountHistory(object sender, Telerik.OpenAccess.ObjectConstructedEventArgs args)
            {
                if (args.PersistentObject is TankFilling || args.PersistentObject is TankPrice || args.PersistentObject is TitrimetryLevel)
                    historyObjects++;
            }
            db.Events.ObjectConstructed += CountHistory;
            var tank = db.Tanks.Single(t => t.TankId == tankId);
            var sale = tank.GetLastSale();
            Check(sale != null && sale.TankId == tankId && sale.EndLevel == 49, "The latest sale lookup returned the wrong tank.");
            var filling = tank.CreateTankFilling(First, start, end, Start);
            Check(filling.LevelStart == start.FuelHeight && filling.LevelEnd == tank.FuelLevel, "Filling levels must use the same offset-adjusted measurements as tank checks.");
            filling.OperationId = First;
            db.SaveChanges();
            decimal[] latest = tank.GetLastValidValues();
            Check(latest[0] == 120 && latest[2] == 18, "The latest measurement did not reflect the committed delivery.");
            Check(historyObjects > 0 && historyObjects < 30, "The close materialized " + historyObjects + " history objects.");
            Console.WriteLine("Closed against 10,000 rows each of filling, price and calibration history with " + historyObjects + " history objects constructed.");
        }
        Execute(connection, @"IF NOT EXISTS (SELECT 1 FROM dbo.TankFilling f JOIN dbo.InvoiceLine l ON l.TankFillingId=f.TankFillingId
             JOIN dbo.TankPrice p ON p.TankPriceId=f.TankPriceId AND p.TankId=f.TankId JOIN dbo.UsagePeriod u ON u.UsagePeriodId=f.UsagePeriodId
             WHERE f.OperationId=@id AND l.InvoiceLineId=@id AND f.LevelStart=100 AND f.LevelEnd=120
               AND f.TankTemperatureStart=15 AND f.VolumeReal=200 AND f.VolumeRealNormalized=200 AND p.Price BETWEEN 1.16 AND 1.17)
             THROW 51000, 'Incorrect saved filling, price, or invoice link', 1;", First);
    }

    private static void FailSave(object sender, DatabaseChangeArgs args)
    {
        throw new OutOfMemoryException("Injected before the close commits.");
    }

    private static void VerifyGroupClose(string connection, Guid firstTank)
    {
        Guid secondTank = Guid.NewGuid();
        Guid sourceId = Guid.NewGuid();
        Execute(connection, @"DELETE dbo.TankFillingOperation;
            CREATE TABLE dbo.Invoice(InvoiceId uniqueidentifier PRIMARY KEY,InvoiceTypeId uniqueidentifier,Number int);
            CREATE TABLE dbo.InvoiceType(InvoiceTypeId uniqueidentifier PRIMARY KEY,DeliveryType int,TransactionType int);
            DECLARE @fuel uniqueidentifier=(SELECT TOP 1 FuelTypeId FROM dbo.Tank);
            DECLARE @inv uniqueidentifier=NEWID(), @type uniqueidentifier=NEWID(), @cal uniqueidentifier=NEWID();
            INSERT dbo.InvoiceType VALUES(@type,0,1); INSERT dbo.Invoice VALUES(@inv,@type,123);
            INSERT dbo.InvoiceLine(InvoiceLineId,InvoiceId,Volume,VolumeNormalized,TotalPrice,UnitPrice,VatAmount,VatPercentage,DiscountAmount,Temperature,FuelDensity,FuelTypeId,
                UnitPriceWhole,DiscountAmountWhole,UnitPriceRetail,DiscountAmountRetail,DiscountPercentage)
                VALUES(@id,@inv,500,501,0,2,0,0,0,15,830,@fuel,0,0,0,0,0);
            INSERT dbo.Tank(TankId,FuelTypeId,TotalVolume,OffsetVolume,PhysicalState,Channel,Address,AtgProbeTypeId,CommunicationControllerId,
                MaxWaterHeight,MinFuelHeight,MaxFuelHeight,TankNumber,TankSerialNumber,FuelLevel,WaterLevel,Temperatire,OffestWater)
                VALUES(@tank,@fuel,50000,10,0,1,1,NEWID(),NEWID(),10,0,2000,4,'TEST2',110,1,15,0);
            INSERT dbo.Titrimetry(TitrimetryId,TankId,TitrationDate) VALUES(@cal,@tank,'20200101');
            INSERT dbo.TitrimetryLevel(TitrimetryLevelId,TitrimetryId,Height,Volume) VALUES(NEWID(),@cal,100,1000),(NEWID(),@cal,200,2000);
            INSERT dbo.TankPrice VALUES(NEWID(),@tank,1,'20200101',830);", sourceId, secondTank);
        Guid fuel;
        using (var db = new DatabaseModel(connection))
        {
            fuel = db.Tanks.First(t => t.TankId == firstTank).FuelTypeId;
        }
        var store = new ASFuelControl.Data.Implementation.TankFillingOperationStore(connection);
        var members = new TankFillingOperation[2];
        for (int i = 0; i < members.Length; i++)
        {
            members[i] = new TankFillingOperation { OperationId = Guid.NewGuid(), TankId = i == 0 ? firstTank : secondTank,
                InvoiceLineId = sourceId, FuelTypeId = fuel, DeliveryStarted = Start, Started = Start,
                StartValues = new ASFuelControl.Common.TankValues { FuelHeight = 100, CurrentTemperatur = 15, LastMeasureTime = Start } };
        }
        bool overCapacityRejected = false;
        try
        {
            store.StartSelection(members, sourceId, 499.99m);
        }
        catch (InvalidOperationException)
        {
            overCapacityRejected = true;
        }
        Check(overCapacityRejected, "The invoice exceeded the selected capacity.");
        store.StartSelection(members, sourceId, 500m);
        for (int i = 0; i < members.Length; i++)
        {
            members[i].EndValues = new ASFuelControl.Common.TankValues { FuelHeight = i == 0 ? 120 : 130, CurrentTemperatur = 15 };
            members[i].State = TankFillingOperationState.ReadyToComplete;
            store.Save(members[i]);
        }
        var ended = Start.AddHours(1);
        var early = store.Arrive(members[0].OperationId, ended);
        Check(early.Length == 0, "End snapshots alone finalized a group before its last idle transition.");
        var finished = store.Arrive(members[1].OperationId, ended);
        Check(finished.Length == 2, "Both selected tanks must return to idle.");
        using (var interrupted = new DatabaseModel(connection))
        {
            interrupted.PropagateSaveFailures = true;
            interrupted.BeforeInsert += FailSave;
            try
            {
                ASFuelControl.Data.Implementation.DeliveryAllocation.SaveGroup(interrupted, finished, members[1].OperationId);
                throw new Exception("Injected failure did not propagate.");
            }
            catch (OutOfMemoryException) { }
        }
        Execute(connection, "IF EXISTS(SELECT 1 FROM dbo.TankFilling WHERE SourceInvoiceLineId=@id) THROW 51000,'Partial group commit',1", sourceId);
        foreach (var member in members)
        {
            using (var retry = new DatabaseModel(connection))
            {
                retry.PropagateSaveFailures = true;
                var filling = ASFuelControl.Data.Implementation.DeliveryAllocation.SaveGroup(retry, finished, member.OperationId);
                Check(filling.TankId == member.TankId && filling.SourceInvoiceLineId == sourceId, "Replay returned another tank's filling.");
            }
        }
        Execute(connection, @"IF (SELECT COUNT(*) FROM dbo.TankFilling WHERE SourceInvoiceLineId=@id)<>2
            OR (SELECT SUM(Volume) FROM dbo.TankFilling WHERE SourceInvoiceLineId=@id)<>500
            OR (SELECT SUM(VolumeNormalized) FROM dbo.TankFilling WHERE SourceInvoiceLineId=@id)<>501
            OR NOT EXISTS(SELECT 1 FROM dbo.TankFilling WHERE SourceInvoiceLineId=@id AND TankId=@tank AND Volume=200 AND VolumeNormalized=200.4)
            THROW 51000,'Incorrect shared-line allocation',1", sourceId, firstTank);
        Console.WriteLine("Passed multi-tank idle gating, proportional allocation, atomic rollback and idempotent replay.");
    }

    private static string Read(string folder, string file)
    {
        string path = Path.Combine(folder, file);
        return File.ReadAllText(path);
    }

    private static void CreateStationTable(string connection, string schema, string name)
    {
        int start = schema.IndexOf("CREATE TABLE [dbo].[" + name + "](", StringComparison.Ordinal);
        int end = schema.IndexOf("\nGO", start, StringComparison.Ordinal);
        string sql = schema.Substring(start, end - start);
        Execute(connection, sql);
    }

    private static void CheckStates(string connection, int state)
    {
        string sql = "IF (SELECT COUNT(*) FROM dbo.TankFillingOperation WHERE State=" + state + ") <> 2 RAISERROR('Unexpected operation state',16,1)";
        Execute(connection, sql);
    }

    private static void ExpectSqlError(string connection, string sql, int code)
    {
        try
        {
            Execute(connection, sql);
        }
        catch (SqlException ex)
        {
            if (ex.Number == code)
                return;
            throw;
        }
        throw new Exception("Expected SQL guard " + code);
    }

    private static void Execute(string connection, string sql, Guid? id = null, Guid? tank = null)
    {
        using (var db = new SqlConnection(connection))
        using (var command = new SqlCommand(sql, db))
        {
            if (id.HasValue)
                command.Parameters.AddWithValue("@id", id.Value);
            if (tank.HasValue)
                command.Parameters.AddWithValue("@tank", tank.Value);
            db.Open();
            command.ExecuteNonQuery();
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success)
            throw new Exception(message);
    }
}
