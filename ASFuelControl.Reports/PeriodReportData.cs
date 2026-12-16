using System;
using System.Data;
using System.Data.SqlClient;

namespace ASFuelControl.Reports
{
    internal static class PeriodReportData
    {
        // Count lines as in ReportViewer. Negative is 0 in ASFuelControl and -1 in older databases.
        private const string Outflows = @"
SELECT CAST(i.TransactionDate AS date) AS SaleDay, t.Description AS DocumentType, f.Name AS Fuel,
       COUNT(*) AS Movements, MIN(i.Number) AS FirstNumber, MAX(i.Number) AS LastNumber,
       SUM(CASE WHEN s.IsCredit = 1 THEN -ABS(l.Volume) ELSE l.Volume END) AS Litres,
       SUM(CASE WHEN s.IsCredit = 1 THEN -ABS(l.TotalPrice - l.VatAmount) ELSE l.TotalPrice - l.VatAmount END) AS Net,
       SUM(CASE WHEN s.IsCredit = 1 THEN -ABS(l.VatAmount) ELSE l.VatAmount END) AS Tax,
       SUM(CASE WHEN s.IsCredit = 1 THEN -ABS(l.TotalPrice) ELSE l.TotalPrice END) AS Amount
FROM dbo.Invoice i
JOIN dbo.InvoiceType t ON t.InvoiceTypeId = i.InvoiceTypeId
JOIN dbo.InvoiceLine l ON l.InvoiceId = i.InvoiceId
LEFT JOIN dbo.FuelType f ON f.FuelTypeId = l.FuelTypeId
CROSS APPLY (SELECT CASE WHEN t.TransactionSign <= 0 OR t.IsCancelation = 1 THEN 1 ELSE 0 END AS IsCredit) s
WHERE i.TransactionDate >= @start AND i.TransactionDate < @end
  AND t.TransactionType = 0 AND ISNULL(t.IsInternal, 0) = 0 AND ISNULL(i.IsEuromat, 0) = 0
  AND NOT EXISTS (SELECT 1 FROM dbo.InvoiceRelation r WHERE r.ParentInvoiceId = i.InvoiceId AND r.RelationType = 1)
GROUP BY CAST(i.TransactionDate AS date), t.Description, f.Name
ORDER BY SaleDay, DocumentType, Fuel";

        // The wholesale register includes all external sales with a trader, including the original receipts.
        private const string Wholesale = @"
SELECT i.TransactionDate AS SaleDay, t.InvoiceTypeId, t.Description AS DocumentType, i.Number AS DocumentNumber,
       c.TaxRegistrationNumber AS Tin, c.Name AS Customer, COALESCE(v.PlateNumber, i.VehiclePlateNumber) AS Plate,
       f.Name AS Fuel, l.Volume AS Litres, p.Price AS Price, l.Volume * p.Price AS Net,
       CASE WHEN l.TotalPrice = 0 THEN 0 ELSE ROUND(l.DiscountAmount / (1 + l.VatPercentage / 100), 2) END AS Discount,
       l.VatPercentage AS TaxRate, l.VatAmount AS Tax, l.TotalPrice AS Amount
FROM dbo.Invoice i
JOIN dbo.InvoiceType t ON t.InvoiceTypeId = i.InvoiceTypeId
JOIN dbo.InvoiceLine l ON l.InvoiceId = i.InvoiceId
JOIN dbo.Trader c ON c.TraderId = i.TraderId
LEFT JOIN dbo.Vehicle v ON v.VehicleId = i.VehicleId
LEFT JOIN dbo.FuelType f ON f.FuelTypeId = l.FuelTypeId
CROSS APPLY (SELECT l.UnitPrice / (1 + l.VatPercentage / 100) AS Price) p
WHERE i.TransactionDate >= @start AND i.TransactionDate < @end
  AND t.TransactionType = 0 AND ISNULL(t.IsInternal, 0) = 0
  AND (@fuel IS NULL OR l.FuelTypeId = @fuel) AND (@trader IS NULL OR i.TraderId = @trader)
ORDER BY i.TransactionDate, t.Description, i.Number, l.InvoiceLineId";

        public static DataTable Load(string connectionString, bool wholesale, DateTime first, DateTime last, Guid? fuel, Guid? trader)
        {
            using (var connection = new SqlConnection(connectionString))
            using (var command = connection.CreateCommand())
            {
                command.CommandText = wholesale ? Wholesale : Outflows;
                command.Parameters.Add("@start", SqlDbType.DateTime).Value = first.Date;
                command.Parameters.Add("@end", SqlDbType.DateTime).Value = last.Date.AddDays(1);
                if (wholesale)
                {
                    command.Parameters.Add("@fuel", SqlDbType.UniqueIdentifier).Value = (object)fuel ?? DBNull.Value;
                    command.Parameters.Add("@trader", SqlDbType.UniqueIdentifier).Value = (object)trader ?? DBNull.Value;
                }
                var rows = new DataTable();
                connection.Open();
                using (var reader = command.ExecuteReader())
                {
                    rows.Load(reader);
                }
                return rows;
            }
        }
    }
}
