using System;
using System.Data.SqlClient;
using ASFuelControl.Common;
using ASFuelControl.Common.Sales;

namespace ASFuelControl.Data.Implementation
{
    public sealed class DispenserReviewSale
    {
        public Guid SalesTransactionId { get; set; }
        public decimal ClosingMeter { get; set; }
    }

    public sealed class PendingDeliveryStore : IPendingDeliveryStore
    {
        private readonly Guid controllerId;
        private readonly string connectionString;

        public PendingDeliveryStore(Guid controllerId, string connectionString)
        {
            this.controllerId = controllerId;
            var settings = new SqlConnectionStringBuilder(connectionString);
            settings.ConnectTimeout = 2;
            this.connectionString = settings.ConnectionString;
        }

        public PendingDelivery[] Load(FuelPoint pump)
        {
            const string sql = @"SELECT DeliveryId, Nozzle, Opening, UnitPrice, Closing, DisplayVolume,
                DisplayAmount, CASE WHEN EndTotal>=0 THEN EndTotal END, NeedsReview, CASE WHEN EXISTS
                (SELECT 1 FROM dbo.SalesTransaction s WHERE s.SalesTransactionId=p.DeliveryId AND s.TotalizerEnd<0) THEN 1 ELSE 0 END
                FROM dbo.PendingDelivery p
                WHERE ControllerId=@controller AND Channel=@channel AND Address=@address ORDER BY OpenedUtc, DeliveryId";
            using (var connection = new SqlConnection(connectionString))
            using (var command = new SqlCommand(sql, connection))
            {
                AddPump(command, pump);
                connection.Open();
                using (var reader = command.ExecuteReader())
                {
                    var rows = new System.Collections.Generic.List<PendingDelivery>();
                    while (reader.Read())
                    {
                        var row = new PendingDelivery
                        {
                            Id = reader.GetGuid(0), Nozzle = reader.GetInt32(1),
                            Opening = reader.IsDBNull(2) ? (decimal?)null : reader.GetDecimal(2), UnitPrice = reader.GetDecimal(3),
                            Closing = reader.GetBoolean(4), Volume = reader.GetDecimal(5),
                            Amount = reader.GetDecimal(6), EndTotal = reader.IsDBNull(7) ? (decimal?)null : reader.GetDecimal(7),
                            NeedsReview = reader.GetBoolean(8), RecoveringSavedSale = reader.GetInt32(9) == 1
                        };
                        rows.Add(row);
                    }
                    return rows.ToArray();
                }
            }
        }

        public DispenserReviewSale LoadLatestReview(Guid nozzleId)
        {
            const string sql = @"SELECT latest.SalesTransactionId, latest.TotalizerEnd
                FROM (SELECT TOP (1) SalesTransactionId, TotalizerEnd, InvalidSale
                      FROM dbo.SalesTransaction WHERE NozzleId = @nozzle
                      ORDER BY TransactionTimeStamp DESC, SalesTransactionId DESC) latest
                WHERE latest.InvalidSale = 1";
            using (var connection = new SqlConnection(connectionString))
            using (var command = new SqlCommand(sql, connection))
            {
                command.CommandTimeout = 2;
                command.Parameters.AddWithValue("@nozzle", nozzleId);
                connection.Open();
                using (var reader = command.ExecuteReader())
                {
                    if (!reader.Read())
                        return null;
                    return new DispenserReviewSale
                    {
                        SalesTransactionId = reader.GetGuid(0),
                        ClosingMeter = reader.GetDecimal(1)
                    };
                }
            }
        }

        public bool HasUnsettledMeter(int channel, int address, int nozzle, decimal previousClose, decimal currentMeter)
        {
            const string sql = @"SELECT CASE WHEN EXISTS (
                SELECT 1 FROM dbo.PendingDelivery p
                WHERE p.ControllerId=@controller AND p.Channel=@channel AND p.Address=@address AND p.Nozzle=@nozzle
                  AND (p.EndTotal=@current OR
                       (p.EndTotal IS NULL AND p.Opening=@previous AND @current>=p.Opening))
                  AND NOT EXISTS (SELECT 1 FROM dbo.SalesTransaction s WHERE s.SalesTransactionId=p.DeliveryId)
                ) THEN 1 ELSE 0 END";
            using (var connection = new SqlConnection(connectionString))
            using (var command = new SqlCommand(sql, connection))
            {
                command.CommandTimeout = 2;
                command.Parameters.AddWithValue("@controller", controllerId);
                command.Parameters.AddWithValue("@channel", channel);
                command.Parameters.AddWithValue("@address", address);
                command.Parameters.AddWithValue("@nozzle", nozzle);
                command.Parameters.AddWithValue("@previous", previousClose);
                command.Parameters.AddWithValue("@current", currentMeter);
                connection.Open();
                return (int)command.ExecuteScalar() == 1;
            }
        }

        public void Open(FuelPoint pump, PendingDelivery delivery)
        {
            // The same insert can be retried after a lost commit response. The unique pump
            // and nozzle index prevents an unrelated lift from replacing an unresolved opening.
            const string sql = @"IF NOT EXISTS (SELECT 1 FROM dbo.PendingDelivery WHERE DeliveryId=@id)
                INSERT dbo.PendingDelivery (ControllerId, Channel, Address, DeliveryId, Nozzle, Opening, UnitPrice)
                VALUES (@controller,@channel,@address,@id,@nozzle,@opening,@price)";
            using (var connection = new SqlConnection(connectionString))
            using (var command = new SqlCommand(sql, connection))
            {
                AddPump(command, pump);
                command.Parameters.AddWithValue("@id", delivery.Id);
                command.Parameters.AddWithValue("@nozzle", delivery.Nozzle);
                object opening = (object)delivery.Opening ?? DBNull.Value;
                command.Parameters.AddWithValue("@opening", opening);
                command.Parameters.AddWithValue("@price", delivery.UnitPrice);
                connection.Open();
                command.ExecuteNonQuery();
            }
        }

        public void SaveClose(PendingDelivery delivery, decimal volume, decimal amount, decimal? end, bool review)
        {
            const string sql = @"SET XACT_ABORT ON; BEGIN TRANSACTION;
                UPDATE dbo.PendingDelivery SET Closing=1, Opening=@opening, UnitPrice=@price, DisplayVolume=@volume,
                DisplayAmount=@amount, EndTotal=@end, NeedsReview=@review WHERE DeliveryId=@id AND
                (EndTotal IS NULL OR EndTotal<0 OR (EndTotal=@end AND NeedsReview=@review AND DisplayVolume=@volume AND DisplayAmount=@amount));
                IF @@ROWCOUNT <> 1 BEGIN ROLLBACK; RAISERROR('Pending delivery changed during close',16,1); RETURN; END;
                IF @end >= 0 AND EXISTS (SELECT 1 FROM dbo.SalesTransaction WITH (UPDLOCK,HOLDLOCK)
                    WHERE SalesTransactionId=@id AND InvalidSale=1 AND TotalizerEnd<0)
                BEGIN
                    UPDATE s SET TotalizerEnd=@end FROM dbo.SalesTransaction s WHERE s.SalesTransactionId=@id AND NOT EXISTS
                        (SELECT 1 FROM dbo.SalesTransaction later WITH (HOLDLOCK) WHERE later.NozzleId=s.NozzleId
                            AND later.SalesTransactionId<>s.SalesTransactionId AND later.TransactionTimeStamp>=s.TransactionTimeStamp);
                    IF @@ROWCOUNT <> 1 BEGIN ROLLBACK; RAISERROR('A later sale prevents recovery from the current meter',16,1); RETURN; END;
                END;
                COMMIT";
            using (var connection = new SqlConnection(connectionString))
            using (var command = new SqlCommand(sql, connection))
            {
                command.CommandTimeout = 2;
                command.Parameters.AddWithValue("@id", delivery.Id);
                command.Parameters.AddWithValue("@volume", volume);
                object opening = (object)delivery.Opening ?? DBNull.Value;
                command.Parameters.AddWithValue("@opening", opening);
                command.Parameters.AddWithValue("@price", delivery.UnitPrice);
                command.Parameters.AddWithValue("@amount", amount);
                object endValue = end.HasValue ? (object)end.Value : DBNull.Value;
                command.Parameters.AddWithValue("@end", endValue);
                command.Parameters.AddWithValue("@review", review);
                connection.Open();
                command.ExecuteNonQuery();
            }
        }

        public bool Release(Guid id, bool emptyLift)
        {
            const string sql = @"DELETE FROM dbo.PendingDelivery WHERE DeliveryId=@id AND
                ((@empty=1 AND (EndTotal IS NULL OR (Opening >= 0 AND EndTotal=Opening))) OR EXISTS
                (SELECT 1 FROM dbo.SalesTransaction s WHERE s.SalesTransactionId=@id AND s.TotalizerEnd=dbo.PendingDelivery.EndTotal AND
                (s.InvalidSale=1 OR EXISTS (SELECT 1 FROM dbo.InvoiceLine l WHERE l.SaleTransactionId=@id))));
                SELECT COUNT(*) FROM dbo.PendingDelivery WHERE DeliveryId=@id";
            using (var connection = new SqlConnection(connectionString))
            using (var command = new SqlCommand(sql, connection))
            {
                command.CommandTimeout = 2;
                command.Parameters.AddWithValue("@id", id);
                command.Parameters.AddWithValue("@empty", emptyLift);
                connection.Open();
                object remaining = command.ExecuteScalar();
                return (int)remaining == 0;
            }
        }

        public bool IsSaleSaved(Guid id, decimal closingMeter)
        {
            const string sql = "SELECT COUNT(*) FROM dbo.SalesTransaction WHERE SalesTransactionId=@id AND TotalizerEnd=@end";
            using (var connection = new SqlConnection(connectionString))
            using (var command = new SqlCommand(sql, connection))
            {
                command.CommandTimeout = 2;
                command.Parameters.AddWithValue("@id", id);
                command.Parameters.AddWithValue("@end", closingMeter);
                connection.Open();
                return (int)command.ExecuteScalar() == 1;
            }
        }

        public bool RestoreMissingReviewMeter(Guid id, int channel, int address, int nozzle)
        {
            // A present-day reading cannot establish the close of a sale followed by another delivery.
            const string sql = @"SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRANSACTION;
                UPDATE s SET TotalizerEnd=p.EndTotal FROM dbo.SalesTransaction s JOIN dbo.PendingDelivery p ON p.DeliveryId=s.SalesTransactionId
                    WHERE p.DeliveryId=@id AND p.ControllerId=@controller AND p.Channel=@channel AND p.Address=@address AND p.Nozzle=@nozzle
                        AND s.InvalidSale=1 AND s.TotalizerEnd<0 AND p.EndTotal>=0;
                IF @@ROWCOUNT=1 BEGIN COMMIT; SELECT 1; RETURN; END;
                IF EXISTS (SELECT 1 FROM dbo.SalesTransaction s WHERE s.SalesTransactionId=@id AND s.InvalidSale=1 AND s.TotalizerEnd<0
                    AND NOT EXISTS (SELECT 1 FROM dbo.SalesTransaction later WHERE later.NozzleId=s.NozzleId
                        AND later.SalesTransactionId<>s.SalesTransactionId AND later.TransactionTimeStamp>=s.TransactionTimeStamp))
                    AND NOT EXISTS (SELECT 1 FROM dbo.PendingDelivery WITH (UPDLOCK,HOLDLOCK) WHERE ControllerId=@controller AND Channel=@channel
                        AND Address=@address AND Nozzle=@nozzle AND DeliveryId<>@id)
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM dbo.PendingDelivery WHERE DeliveryId=@id)
                        INSERT dbo.PendingDelivery (ControllerId,Channel,Address,Nozzle,DeliveryId,Opening,UnitPrice,DisplayVolume,DisplayAmount,Closing)
                        SELECT @controller,@channel,@address,@nozzle,@id,CASE WHEN TotalizerStart>=0 THEN TotalizerStart END,UnitPrice,Volume,TotalPrice,1
                        FROM dbo.SalesTransaction WHERE SalesTransactionId=@id;
                    ELSE UPDATE dbo.PendingDelivery SET Closing=1,EndTotal=NULL WHERE DeliveryId=@id AND EndTotal<0;
                    COMMIT; SELECT 1; RETURN;
                END;
                COMMIT; SELECT 0";
            using (var connection = new SqlConnection(connectionString))
            using (var command = new SqlCommand(sql, connection))
            {
                command.CommandTimeout = 2;
                command.Parameters.AddWithValue("@controller", controllerId);
                command.Parameters.AddWithValue("@id", id);
                command.Parameters.AddWithValue("@channel", channel);
                command.Parameters.AddWithValue("@address", address);
                command.Parameters.AddWithValue("@nozzle", nozzle);
                connection.Open();
                return (int)command.ExecuteScalar() == 1;
            }
        }

        private void AddPump(SqlCommand command, FuelPoint pump)
        {
            command.CommandTimeout = 2;
            command.Parameters.AddWithValue("@controller", controllerId);
            command.Parameters.AddWithValue("@channel", pump.Channel);
            command.Parameters.AddWithValue("@address", pump.Address);
        }
    }
}
