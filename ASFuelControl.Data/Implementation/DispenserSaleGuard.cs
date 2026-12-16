using System;
using System.Data.SqlClient;

namespace ASFuelControl.Data.Implementation
{
    // Both the controller and the review dialog hold the same SQL application
    // lock from the fresh lookup through the ORM commit. Separate processes
    // share it. No transaction is held on the application's long-lived context.
    public sealed class DispenserSaleGuard : IDisposable
    {
        private readonly SqlConnection connection;
        private readonly Guid nozzleId;

        public DispenserSaleGuard(string connectionString, Guid nozzleId)
        {
            this.nozzleId = nozzleId;
            var settings = new SqlConnectionStringBuilder(connectionString);
            // Closing the physical session releases its lock even after a timeout.
            settings.Pooling = false;
            settings.ConnectTimeout = 5;
            connection = new SqlConnection(settings.ConnectionString);
            try
            {
                connection.Open();
                const string sql = @"DECLARE @result int;
                    EXEC @result = sys.sp_getapplock @Resource=@resource,
                        @LockMode='Exclusive', @LockOwner='Session', @LockTimeout=5000;
                    SELECT @result;";
                using (var command = new SqlCommand(sql, connection))
                {
                    string resource = "ASFuelControl.Sale." + nozzleId.ToString("N");
                    command.Parameters.AddWithValue("@resource", resource);
                    int result = (int)command.ExecuteScalar();
                    if (result < 0)
                        throw new TimeoutException("Another process is saving the nozzle sale.");
                }
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        // A missing opening can only be compared to the most recent physical
        // close. Never match a manual zero-interval invoice or a meter reset.
        // For a known interval, also catch delayed replays after a later sale.
        public Guid? FindMeterMatch(decimal start, decimal end, Guid? exclude, bool manualRecovery = false)
        {
            if (end < 0 || start >= end)
                return null;
            const string sql = @"SELECT TOP (1) s.SalesTransactionId
                FROM dbo.SalesTransaction s
                WHERE s.NozzleId=@nozzle AND s.SalesTransactionId<>@exclude
                  AND s.TotalizerEnd=@end AND s.TotalizerStart<s.TotalizerEnd
                  AND ((@review=0 AND (s.InvalidSale=1 OR s.TotalPrice>0)) OR EXISTS
                       (SELECT 1 FROM dbo.InvoiceLine l WHERE l.SaleTransactionId=s.SalesTransactionId))
                  AND (s.TotalizerStart=@start OR @start<0 OR s.TotalizerStart<0 OR @manual=1)
                  AND NOT EXISTS (
                    SELECT 1 FROM dbo.SalesTransaction later
                    WHERE later.NozzleId=s.NozzleId AND later.SalesTransactionId<>@exclude
                      AND later.TransactionTimeStamp>s.TransactionTimeStamp
                      AND later.TotalizerEnd>=0 AND later.TotalizerStart<>later.TotalizerEnd
                      AND (later.TotalizerEnd<@end OR
                           ((@start<0 OR s.TotalizerStart<0) AND later.TotalizerEnd<>@end)))
                ORDER BY s.TransactionTimeStamp DESC, s.SalesTransactionId DESC";
            using (var command = new SqlCommand(sql, connection))
            {
                command.Parameters.AddWithValue("@nozzle", nozzleId);
                command.Parameters.AddWithValue("@start", start);
                command.Parameters.AddWithValue("@end", end);
                command.Parameters.AddWithValue("@exclude", exclude ?? Guid.Empty);
                command.Parameters.AddWithValue("@review", exclude.HasValue);
                command.Parameters.AddWithValue("@manual", manualRecovery);
                object match = command.ExecuteScalar();
                return match == null ? (Guid?)null : (Guid)match;
            }
        }

        // The journal normally requires an invoice/invalid row with its own
        // ID. For an adopted sale, retire just the duplicate closed entry.
        public void AcknowledgeDuplicate(Guid deliveryId, Guid savedId, decimal end)
        {
            if (deliveryId == savedId)
                return;
            const string sql = @"DELETE p FROM dbo.PendingDelivery p
                WHERE p.DeliveryId=@delivery AND p.EndTotal=@end
                  AND NOT EXISTS (SELECT 1 FROM dbo.SalesTransaction WHERE SalesTransactionId=@delivery)
                  AND EXISTS (SELECT 1 FROM dbo.SalesTransaction s
                    WHERE s.SalesTransactionId=@saved AND s.NozzleId=@nozzle AND s.TotalizerEnd=p.EndTotal
                      AND (s.TotalizerStart=p.Opening OR p.Opening IS NULL OR s.TotalizerStart<0)
                      AND (s.InvalidSale=1 OR EXISTS
                        (SELECT 1 FROM dbo.InvoiceLine l WHERE l.SaleTransactionId=s.SalesTransactionId)));
                SELECT COUNT(*) FROM dbo.PendingDelivery WHERE DeliveryId=@delivery";
            using (var command = new SqlCommand(sql, connection))
            {
                command.Parameters.AddWithValue("@delivery", deliveryId);
                command.Parameters.AddWithValue("@saved", savedId);
                command.Parameters.AddWithValue("@nozzle", nozzleId);
                command.Parameters.AddWithValue("@end", end);
                int remaining = (int)command.ExecuteScalar();
                if (remaining != 0)
                    throw new InvalidOperationException("The duplicate delivery could not be reconciled.");
            }
        }

        public void Dispose()
        {
            connection.Dispose();
        }
    }
}
