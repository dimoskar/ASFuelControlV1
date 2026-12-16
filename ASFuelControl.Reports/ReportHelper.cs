using System;
using System.Linq;

namespace ASFuelControl.Reports
{
    public class ReportHelper
    {
        public static byte[] GetShiftReportData(Data.Shift shift)
        {
            Data.DatabaseModel database = Data.DatabaseModel.GetContext(shift) as Data.DatabaseModel;
            Data.Implementation.ShiftSalesTotals totals = Data.Implementation.ShiftSalesTotalsCalculator.Calculate(database, shift);
            byte[] reportData = GetShiftReportData(shift, totals);
            return reportData;
        }

        public static byte[] GetShiftReportData(Data.Shift shift, Data.Implementation.ShiftSalesTotals totals)
        {
            var database = Data.DatabaseModel.GetContext(shift) as Data.DatabaseModel;
            using (var report = CreateShiftReport(database, shift, totals))
            {
                var processor = new Telerik.Reporting.Processing.ReportProcessor();
                var source = new Telerik.Reporting.InstanceReportSource { ReportDocument = report };
                var result = processor.RenderReport("PDF", source, null);
                return result.DocumentBytes;
            }
        }

        internal static ShiftSummaryReport CreateShiftReport(Data.DatabaseModel database, Data.Shift shift, Data.Implementation.ShiftSalesTotals payments)
        {
            Guid shiftId = shift.ShiftId;
            var sales = database.SalesTransactions.Where(s => s.ShiftId == shiftId && (s.IsErrorResolving == null || s.IsErrorResolving == false)).ToList();
            Guid checkType = Data.Implementation.OptionHandler.Instance.GetGuidOption("LiterCheckInvoiceType", Guid.Empty);
            var checks = database.InvoiceLines.Where(line => line.SalesTransaction.ShiftId == shiftId && line.Invoice.InvoiceTypeId == checkType && (line.SalesTransaction.IsErrorResolving == null || line.SalesTransaction.IsErrorResolving == false)).ToList();
            return new ShiftSummaryReport(shift, payments, sales, checks, checkType);
        }
    }
}
