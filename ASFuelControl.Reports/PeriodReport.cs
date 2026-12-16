using System;
using System.Data;
using System.Linq;
using ASFuelControl.Data;
using Telerik.Reporting;
using Telerik.Reporting.Drawing;

namespace ASFuelControl.Reports
{
    internal sealed class PeriodReport : SummaryReport
    {
        private const int Portrait = 523;
        private const int Landscape = 769;
        private static readonly int[] FuelEdges = { 0, 155, 217, 297, 375, 445, Portrait };
        private static readonly int[] DocumentEdges = { 0, 155, 217, 257, 297, 375, 445, Portrait };
        private static readonly int[] WholesaleEdges = { 0, 53, 137, 172, 226, 326, 380, 445, 490, 540, 589, 630, 668, 714, Landscape };
        private static readonly string[] FuelLabels = { "Καύσιμο", "Κινήσεις", "Όγκος (Lt)", "Αξία (€)", "Φ.Π.Α.", "Σύνολο (€)" };
        private readonly int pageWidth;

        public PeriodReport(DataTable rows, string title, DateTime first, DateTime last, bool wholesale, string criteria)
            : base(wholesale ? Landscape : Portrait)
        {
            Name = title;
            PageSettings.Landscape = wholesale;
            pageWidth = wholesale ? Landscape : Portrait;
            DataSource = rows;
            AddHeading(first, last, criteria, wholesale);
            if (wholesale)
            {
                AddWholesale();
            }
            else
            {
                AddOutflows(rows);
            }
            var footer = new PageFooterSection { Height = Unit.Point(22) };
            Items.Add(footer);
            Cell(footer, 0, 0, 235, 18, "ASFuelControl   ·   " + title, 8);
            Cell(footer, 235, 0, pageWidth - 350, 18, "= Now()", 8, right: true).Format = "{0:dd/MM/yyyy HH:mm}";
            Cell(footer, pageWidth - 115, 0, 115, 18, "Σελίδα {PageNumber} / {PageCount}", 8, right: true);
        }

        private void AddHeading(DateTime first, DateTime last, string criteria, bool wholesale)
        {
            var company = new CompanyData();
            var header = new ReportHeaderSection();
            Items.Add(header);
            string period = string.Format(Greek, "{0:dd/MM/yyyy}   –   {1:dd/MM/yyyy}", first, last);
            Cell(header, 0, 0, 170, 22, "ASFuelControl", 12, true).Style.Color = Teal;
            Cell(header, 170, 0, pageWidth - 170, 22, period, 10, right: true);
            Cell(header, 0, 23, pageWidth, 39, Name, 26, true);
            int split = pageWidth - 205;
            Cell(header, 0, 64, split, 16, company.CompanyName, 10, true);
            Cell(header, split, 64, 205, 16, "Α.Φ.Μ.  " + company.CompanyTIN, 9, right: true);
            string address = company.CompanyAddress + "   " + company.CompanyPostalCode + " " + company.CompanyCity;
            Cell(header, 0, 80, split, 15, address, 9);
            Cell(header, split, 80, 205, 15, "Δ.Ο.Υ.  " + company.CompanyTaxOffice, 9, right: true);
            Cell(header, 0, 95, split, 15, company.CompanyOccupation, 9);
            Cell(header, split, 95, 205, 15, "Τηλ.  " + company.CompanyPhone, 9, right: true);

            int top = 117;
            if (wholesale)
            {
                Cell(header, 0, top, pageWidth, 22, criteria, 10, true).Style.Color = Teal;
                top += 26;
            }
            int quarter = pageWidth / 4;
            string count = wholesale ? "=Count(Fields.DocumentNumber)" : "=Sum(Fields.Movements)";
            Metric(header, 0, quarter, "ΚΙΝΗΣΕΙΣ", count, top).Format = "{0:N0}";
            Metric(header, quarter, quarter, "ΟΓΚΟΣ (Lt)", "=Sum(Fields.Litres)", top).Format = "{0:N2}";
            Metric(header, 2 * quarter, quarter, "Φ.Π.Α. (€)", "=Sum(Fields.Tax)", top).Format = "{0:N2}";
            Metric(header, 3 * quarter, pageWidth - 3 * quarter, "ΣΥΝΟΛΟ (€)", "=Sum(Fields.Amount)", top).Format = "{0:N2}";
            header.Height = Unit.Point(top + 61);
        }

        private Group AddGroup(string key, int height)
        {
            var header = new GroupHeaderSection { Height = Unit.Point(height), PrintOnEveryPage = true };
            var group = new Group { Name = key, GroupHeader = header, GroupKeepTogether = GroupKeepTogether.FirstDetail };
            var grouping = new Grouping("=Fields." + key);
            group.Groupings.Add(grouping);
            Groups.Add(group);
            Items.Add(header);
            return group;
        }

        private void AddOutflows(DataTable rows)
        {
            var day = AddGroup("SaleDay", 29);
            Cell(day.GroupHeader, 0, 1, Portrait, 27, "=Fields.SaleDay", 15, true).Format = "{0:dd/MM/yyyy}";

            var type = AddGroup("DocumentType", 60);
            string[] headings = { "Τύπος παραστατικού", "Κινήσεις", "Από", "Έως", "Αξία (€)", "Φ.Π.Α.", "Σύνολο (€)" };
            string[] totals = { "=Fields.DocumentType", "=Sum(Fields.Movements)", "=Min(Fields.FirstNumber)", "=Max(Fields.LastNumber)", "=Sum(Fields.Net)", "=Sum(Fields.Tax)", "=Sum(Fields.Amount)" };
            string[] fuels = { "=Fields.Fuel", "=Fields.Movements", "=Fields.Litres", "=Fields.Net", "=Fields.Tax", "=Fields.Amount" };
            Row(type.GroupHeader, 2, DocumentEdges, headings, true);
            Row(type.GroupHeader, 21, DocumentEdges, totals, false, true);
            Row(type.GroupHeader, 41, FuelEdges, FuelLabels, true);
            var detail = new DetailSection { Height = Unit.Point(19), KeepTogether = true };
            Items.Add(detail);
            Row(detail, 0, FuelEdges, fuels, false);

            var footer = new ReportFooterSection { KeepTogether = true };
            Items.Add(footer);
            int top = AddTotals(footer, 8, rows, "Fuel", "Σύνολα ανά καύσιμο");
            top = AddTotals(footer, top + 8, rows, "DocumentType", "Σύνολα ανά τύπο παραστατικού");
            footer.Height = Unit.Point(top);
        }

        private static int AddTotals(ReportFooterSection footer, int top, DataTable data, string key, string title)
        {
            Cell(footer, 0, top, Portrait, 29, title, 15, true);
            var labels = (string[])FuelLabels.Clone();
            if (key == "DocumentType")
            {
                labels[0] = "Τύπος παραστατικού";
                labels[2] = "";
            }
            Row(footer, top + 29, FuelEdges, labels, true);
            top += 48;
            var groups = from row in data.AsEnumerable() group row by row.Field<string>(key) into totals orderby totals.Key select totals;
            foreach (var group in groups)
            {
                int count = 0;
                decimal volume = 0m, net = 0m, tax = 0m, amount = 0m;
                foreach (var row in group)
                {
                    count += row.Field<int>("Movements");
                    volume += row.Field<decimal>("Litres");
                    net += row.Field<decimal>("Net");
                    tax += row.Field<decimal>("Tax");
                    amount += row.Field<decimal>("Amount");
                }
                string volumeText = key == "Fuel" ? volume.ToString("N2", Greek) : "";
                string[] values = { group.Key, count.ToString("N0", Greek), volumeText, net.ToString("N2", Greek), tax.ToString("N2", Greek), amount.ToString("N2", Greek) };
                Row(footer, top, FuelEdges, values, false);
                top += 19;
            }
            string litres = key == "Fuel" ? "=Sum(Fields.Litres)" : "";
            string[] grand = { "Γενικό σύνολο", "=Sum(Fields.Movements)", litres, "=Sum(Fields.Net)", "=Sum(Fields.Tax)", "=Sum(Fields.Amount)" };
            Row(footer, top, FuelEdges, grand, false, true);
            return top + 19;
        }

        private void AddWholesale()
        {
            var type = AddGroup("InvoiceTypeId", 50);
            Cell(type.GroupHeader, 0, 0, Landscape, 30, "=Fields.DocumentType", 15, true);
            string[] labels = { "Ημερομηνία", "Παραστατικό", "Αριθ.", "Α.Φ.Μ.", "Συναλλασσόμενος", "Όχημα", "Καύσιμο", "Όγκος", "Τιμή / Lt", "Αξία", "Έκπτ.", "ΦΠΑ %", "Φ.Π.Α.", "Σύνολο" };
            string[] fields = { "=Fields.SaleDay", "=Fields.DocumentType", "=Fields.DocumentNumber", "=Fields.Tin", "=Fields.Customer", "=Fields.Plate", "=Fields.Fuel", "=Fields.Litres", "=Fields.Price", "=Fields.Net", "=Fields.Discount", "=Fields.TaxRate", "=Fields.Tax", "=Fields.Amount" };
            Row(type.GroupHeader, 30, WholesaleEdges, labels, true);
            var detail = new DetailSection { Height = Unit.Point(19), KeepTogether = true };
            Items.Add(detail);
            Row(detail, 0, WholesaleEdges, fields, false);
            var subtotal = new GroupFooterSection { Height = Unit.Point(22) };
            type.GroupFooter = subtotal;
            Items.Add(subtotal);
            WholesaleTotals(subtotal, "='Σύνολο   ·   ' + Fields.DocumentType");
            var footer = new ReportFooterSection { Height = Unit.Point(24) };
            Items.Add(footer);
            WholesaleTotals(footer, "Γενικό σύνολο");
        }

        private static void WholesaleTotals(ReportSection section, string label)
        {
            int[] edges = { 0, 445, 490, 540, 589, 630, 668, 714, Landscape };
            string[] fields = { label, "=Sum(Fields.Litres)", "", "=Sum(Fields.Net)", "=Sum(Fields.Discount)", "", "=Sum(Fields.Tax)", "=Sum(Fields.Amount)" };
            Row(section, 0, edges, fields, false, true);
        }

        private static void Row(ReportSection section, int y, int[] edges, string[] values, bool header, bool total = false)
        {
            bool landscape = edges[edges.Length - 1] == Landscape;
            for (int i = 0; i < values.Length; i++)
            {
                bool numeric = edges == WholesaleEdges ? i >= 7 : i > 0;
                int width = edges[i + 1] - edges[i];
                int size = landscape ? 7 : 8;
                var cell = Cell(section, edges[i], y, width, 19, values[i], size, header || total, numeric);
                TableStyle(cell, header);
                if (landscape)
                {
                    cell.Style.Padding.Left = Unit.Point(2);
                    cell.Style.Padding.Right = Unit.Point(2);
                }
                if (total)
                {
                    cell.Style.Color = Teal;
                    cell.Style.BackgroundColor = Mint;
                }
                if (header)
                {
                    continue;
                }
                if (values[i] == "=Fields.SaleDay")
                {
                    cell.Format = "{0:dd/MM/yyyy}";
                }
                else if (values[i] == "=Fields.Price")
                {
                    cell.Format = "{0:N5}";
                }
                else if (values[i] == "=Fields.TaxRate")
                {
                    cell.Format = "{0:0.##}";
                }
                else if (numeric)
                {
                    bool wholeNumber = (edges == DocumentEdges && i <= 3) || (edges == FuelEdges && i == 1);
                    cell.Format = wholeNumber ? "{0:N0}" : "{0:N2}";
                }
            }
        }
    }
}
