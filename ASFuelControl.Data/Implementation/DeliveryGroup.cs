using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using ASFuelControl.Common.Sales;
using Telerik.OpenAccess;

namespace ASFuelControl.Data.Implementation
{
    public partial class TankFillingOperationStore
    {
        public void StartSelection(TankFillingOperation[] operations, Guid sourceId, decimal availableVolume, Guid traderId = default(Guid))
        {
            if (operations.Length == 0)
                throw new InvalidOperationException("Επιλέξτε δεξαμενές.");
            using (var connection = new SqlConnection(connectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction(IsolationLevel.Serializable))
                {
                    bool extraction = sourceId == Guid.Empty;
                    Guid? extractionGroupId = null;
                    if (extraction)
                    {
                        var first = operations[0];
                        const string validate = @"SELECT COUNT(*) FROM dbo.InvoiceType it CROSS JOIN dbo.Vehicle v
                            WHERE it.InvoiceTypeId=@type AND it.TransactionType=0 AND it.InternalDeliveryDescription<>N''
                            AND v.VehicleId=@vehicle AND v.TraderId=@trader";
                        using (var command = new SqlCommand(validate, connection, transaction))
                        {
                            command.Parameters.AddWithValue("@type", first.InvoiceTypeId);
                            command.Parameters.AddWithValue("@vehicle", first.VehicleId);
                            command.Parameters.AddWithValue("@trader", traderId);
                            int matches = (int)command.ExecuteScalar();
                            if (matches != 1)
                                throw new InvalidOperationException("Ελέγξτε τον τύπο παραστατικού, τον συναλλασσόμενο και το όχημα.");
                        }
                        // Reserve the identity of the eventual invoice line without creating a document.
                        extractionGroupId = Guid.NewGuid();
                    }
                    else
                    {
                        const string claim = @"UPDATE l SET DeliveryGroupId=@group FROM dbo.InvoiceLine l
                            JOIN dbo.Invoice i ON i.InvoiceId=l.InvoiceId JOIN dbo.InvoiceType it ON it.InvoiceTypeId=i.InvoiceTypeId
                            WHERE l.InvoiceLineId=@line AND l.DeliveryGroupId IS NULL AND l.TankFillingId IS NULL
                            AND it.DeliveryType=@delivery AND it.TransactionType=1 AND i.Number>0 AND l.Volume>0 AND l.VolumeNormalized>0
                            AND l.Volume<=@available AND l.FuelTypeId=@fuel AND NOT EXISTS(SELECT 1 FROM dbo.TankFillingOperation WHERE InvoiceLineId=@line)";
                        using (var command = new SqlCommand(claim, connection, transaction))
                        {
                            Guid groupId = Guid.NewGuid();
                            command.Parameters.AddWithValue("@group", groupId);
                            command.Parameters.AddWithValue("@line", sourceId);
                            command.Parameters.AddWithValue("@fuel", operations[0].FuelTypeId);
                            command.Parameters.AddWithValue("@available", availableVolume);
                            command.Parameters.AddWithValue("@delivery", (int)Common.Enumerators.DeliveryTypeEnum.Delivery);
                            if (command.ExecuteNonQuery() != 1)
                                throw new InvalidOperationException("Ελέγξτε τη διαθεσιμότητα της γραμμής παραστατικού και τον διαθέσιμο χώρο των δεξαμενών.");
                        }
                    }
                    foreach (var operation in operations)
                    {
                        var first = operations[0];
                        if (operation.FuelTypeId != first.FuelTypeId || operation.InvoiceLineId != sourceId ||
                            (extraction && (operation.Mode != TankFillingData.DataModeEnum.Extraction ||
                                operation.InvoiceTypeId != first.InvoiceTypeId || operation.VehicleId != first.VehicleId)))
                            throw new InvalidOperationException("Ασυμφωνία καυσίμου ή παραστατικού.");
                        Insert(connection, transaction, operation);
                        const string member = @"INSERT dbo.DeliveryGroupTank(OperationId,InvoiceLineId,TankId,ExtractionGroupId,ExtractionTraderId)
                            VALUES(@op,@line,@tank,@extraction,@trader)";
                        using (var command = new SqlCommand(member, connection, transaction))
                        {
                            command.Parameters.AddWithValue("@op", operation.OperationId);
                            object invoiceLine = extraction ? (object)DBNull.Value : sourceId;
                            object extractionId = extraction ? (object)extractionGroupId.Value : DBNull.Value;
                            object extractionTrader = extraction ? (object)traderId : DBNull.Value;
                            AddParameter(command, "@line", SqlDbType.UniqueIdentifier, invoiceLine);
                            AddParameter(command, "@extraction", SqlDbType.UniqueIdentifier, extractionId);
                            AddParameter(command, "@trader", SqlDbType.UniqueIdentifier, extractionTrader);
                            command.Parameters.AddWithValue("@tank", operation.TankId);
                            command.ExecuteNonQuery();
                        }
                    }
                    transaction.Commit();
                }
            }
        }

        // null: ordinary operation. Empty: this member is done, another has not returned to idle.
        public TankFillingOperation[] Arrive(Guid operationId, DateTime measuredEnd)
        {
            Guid? extractionTraderId;
            return Arrive(operationId, measuredEnd, out extractionTraderId);
        }

        public TankFillingOperation[] Arrive(Guid operationId, DateTime measuredEnd, out Guid? extractionTraderId)
        {
            extractionTraderId = null;
            const string sql = @"DECLARE @line uniqueidentifier, @extraction uniqueidentifier;
                SELECT @line=InvoiceLineId, @extraction=ExtractionGroupId FROM dbo.DeliveryGroupTank WHERE OperationId=@op;
                IF @line IS NULL AND @extraction IS NULL RETURN;
                UPDATE dbo.DeliveryGroupTank SET ReturnedIdle=COALESCE(ReturnedIdle,@ended,GETDATE()) WHERE OperationId=@op AND ReturnedIdle IS NULL;
                SELECT o.*,m.ReturnedIdle,m.ExtractionGroupId,m.ExtractionTraderId FROM dbo.DeliveryGroupTank m
                JOIN dbo.TankFillingOperation o ON o.OperationId=m.OperationId
                WHERE (m.InvoiceLineId=@line OR m.ExtractionGroupId=@extraction)
                  AND NOT EXISTS(SELECT 1 FROM dbo.DeliveryGroupTank WHERE (InvoiceLineId=@line OR ExtractionGroupId=@extraction) AND ReturnedIdle IS NULL)
                ORDER BY m.TankId";
            using (var connection = new SqlConnection(connectionString))
            using (var command = new SqlCommand(sql, connection))
            {
                command.Parameters.AddWithValue("@op", operationId);
                var endParameter = command.Parameters.Add("@ended", SqlDbType.DateTime);
                endParameter.Value = measuredEnd.Year >= 2000 ? (object)measuredEnd : DBNull.Value;
                connection.Open();
                using (var reader = command.ExecuteReader())
                {
                    if (reader.FieldCount == 0)
                        return null;
                    var members = new List<TankFillingOperation>();
                    while (reader.Read())
                    {
                        var member = ReadOperation(reader);
                        if (member.StartValues == null || member.EndValues == null)
                            throw new InvalidOperationException("Λείπει η τελική μέτρηση δεξαμενής.");
                        member.EndValues.LastMeasureTime = (DateTime)reader["ReturnedIdle"];
                        if (reader["ExtractionGroupId"] is Guid)
                        {
                            member.InvoiceLineId = (Guid)reader["ExtractionGroupId"];
                            extractionTraderId = (Guid)reader["ExtractionTraderId"];
                        }
                        members.Add(member);
                    }
                    return members.ToArray();
                }
            }
        }

        public void CancelSelectionMember(Guid operationId)
        {
            const string sql = @"SET XACT_ABORT ON; BEGIN TRAN;
                DECLARE @line uniqueidentifier;
                SELECT @line=InvoiceLineId FROM dbo.DeliveryGroupTank WITH(UPDLOCK,HOLDLOCK) WHERE OperationId=@op;
                IF EXISTS(SELECT 1 FROM dbo.DeliveryGroupTank WHERE OperationId=@op AND ReturnedIdle IS NOT NULL)
                    BEGIN ROLLBACK; RAISERROR('Delivery already completed for this tank.',16,1); RETURN; END;
                DELETE dbo.DeliveryGroupTank WHERE OperationId=@op;
                DELETE dbo.TankFillingOperation WHERE OperationId=@op;
                UPDATE dbo.InvoiceLine SET DeliveryGroupId=NULL WHERE InvoiceLineId=@line AND NOT EXISTS
                    (SELECT 1 FROM dbo.DeliveryGroupTank WHERE InvoiceLineId=@line);
                COMMIT";
            using (var connection = new SqlConnection(connectionString))
            using (var command = new SqlCommand(sql, connection))
            {
                command.Parameters.AddWithValue("@op", operationId);
                connection.Open();
                command.ExecuteNonQuery();
            }
        }
    }

    public static class DeliveryAllocation
    {
        public static TankFilling SaveGroup(DatabaseModel db, TankFillingOperation[] members, Guid currentId, Guid? extractionTraderId = null)
        {
            Guid lineId = members[0].InvoiceLineId;
            var existing = db.TankFillings.SingleOrDefault(f => f.OperationId == currentId);
            if (existing != null)
            {
                if (existing.SourceInvoiceLineId != lineId)
                    throw new InvalidOperationException("Ασυμφωνία παραλαβής και γραμμής παραστατικού.");
                return existing;
            }
            bool extraction = extractionTraderId.HasValue;
            var line = extraction ? CreateExtractionLine(db, members, extractionTraderId.Value) : db.InvoiceLines.Single(l => l.InvoiceLineId == lineId);
            var fillings = new List<TankFilling>();
            foreach (var member in members)
            {
                var tank = db.Tanks.Single(t => t.TankId == member.TankId);
                var filling = tank.CreateTankFilling(line, member.StartValues, member.EndValues, member.DeliveryStarted, true, extraction);
                filling.OperationId = member.OperationId;
                filling.TransactionTimeEnd = member.EndValues.LastMeasureTime;
                filling.VolumeReal = decimal.Round(filling.VolumeReal, 2, MidpointRounding.AwayFromZero);
                filling.VolumeRealNormalized = decimal.Round(filling.VolumeRealNormalized, 2, MidpointRounding.AwayFromZero);
                fillings.Add(filling);
            }
            decimal[] measured = fillings.Select(f => f.VolumeReal).ToArray();
            decimal[] measured15 = fillings.Select(f => f.VolumeRealNormalized).ToArray();
            if (extraction)
            {
                line.Volume = measured.Sum();
                line.VolumeNormalized = measured15.Sum();
            }
            decimal[] shares = extraction ? measured : Split(line.Volume, measured);
            decimal[] shares15 = extraction ? measured15 : Split(line.VolumeNormalized, measured15);
            for (int i = 0; i < fillings.Count; i++)
            {
                var filling = fillings[i];
                filling.Volume = shares[i];
                filling.VolumeNormalized = shares15[i];
                filling.CRC = filling.CalculateCRC32();
            }
            db.SaveChanges();
            return fillings.Single(f => f.OperationId == currentId);
        }

        private static InvoiceLine CreateExtractionLine(DatabaseModel db, TankFillingOperation[] members, Guid traderId)
        {
            var first = members[0];
            var invoiceType = db.InvoiceTypes.Single(t => t.InvoiceTypeId == first.InvoiceTypeId);
            var vehicle = db.Vehicles.Single(v => v.VehicleId == first.VehicleId);
            var trader = db.Traders.Single(t => t.TraderId == traderId);
            var invoice = new Invoice
            {
                InvoiceId = Guid.NewGuid(),
                InvoiceType = invoiceType,
                InvoiceTypeId = invoiceType.InvoiceTypeId,
                TransactionDate = DateTime.Now,
                Printer = invoiceType.Printer,
                ApplicationUserId = DatabaseModel.CurrentUserId,
                PaymentType = (int)Common.Enumerators.PaymentTypeEnum.Cash,
                IsPrinted = false,
                NettoAmount = 0,
                TotalAmount = 0,
                Vehicle = vehicle,
                VehicleId = vehicle.VehicleId,
                Trader = trader,
                TraderId = traderId
            };
            db.Add(invoice);

            var fuel = db.FuelTypes.Single(f => f.FuelTypeId == first.FuelTypeId);
            var line = new InvoiceLine
            {
                InvoiceLineId = first.InvoiceLineId,
                DeliveryGroupId = first.InvoiceLineId,
                Invoice = invoice,
                InvoiceId = invoice.InvoiceId,
                FuelTypeId = fuel.FuelTypeId,
                FuelType = fuel,
                FuelDensity = fuel.BaseDensity,
                Temperature = first.StartValues.CurrentTemperatur
            };
            db.Add(line);
            return line;
        }

        // Round cumulative shares to storage precision. Differences telescope to the exact document total.
        public static decimal[] Split(decimal total, decimal[] measured)
        {
            decimal sum = measured.Sum();
            if (sum <= 0 || measured.Any(value => value < 0))
                throw new InvalidOperationException("Δεν είναι δυνατός ο επιμερισμός χωρίς θετικό συνολικό όγκο μέτρησης.");
            var shares = new decimal[measured.Length];
            decimal cumulative = 0;
            decimal allocated = 0;
            for (int i = 0; i < measured.Length; i++)
            {
                cumulative += measured[i];
                decimal target = cumulative == sum ? total : decimal.Round(total * (cumulative / sum), 2, MidpointRounding.AwayFromZero);
                shares[i] = target - allocated;
                allocated = target;
            }
            return shares;
        }
    }
}
