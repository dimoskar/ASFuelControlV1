using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using ASFuelControl.Data;
using ASFuelControl.Data.Implementation;
using Telerik.Reporting;
using Telerik.Reporting.Drawing;

namespace ASFuelControl.Reports
{
    internal sealed class ShiftSummaryReport : Report
    {
        private const int PageWidth = 523;
        private static readonly CultureInfo Greek = CultureInfo.GetCultureInfo("el-GR");
        private static readonly Color Ink = Color.FromArgb(20, 47, 66);
        private static readonly Color Teal = Color.FromArgb(0, 103, 94);
        private static readonly Color Mint = Color.FromArgb(234, 244, 242);
        private static readonly Color HeaderFill = Color.FromArgb(237, 242, 244);
        private static readonly Color Rule = Color.FromArgb(205, 217, 220);

        public sealed class FlowRow
        {
            public int Section { get; private set; }
            public string Label { get; private set; }
            public bool Bold { get; private set; }
            public decimal Amount { get; private set; }
            public decimal Volume { get; private set; }
            public int Count { get; private set; }
            public decimal Average { get; private set; }
            public string AmountShare { get; private set; }

            public void SetAmountShare(decimal totalAmount)
            {
                AmountShare = totalAmount == 0m ? "—" : (Amount / totalAmount).ToString("P2", Greek);
            }

            public FlowRow(int section, string label, bool bold, IEnumerable<SalesTransaction> sales)
            {
                Section = section;
                Label = label;
                Bold = bold;
                foreach (var sale in sales)
                {
                    Amount += sale.TotalPrice;
                    Volume += sale.Volume;
                    Count++;
                }
                Average = Count == 0 ? 0m : Amount / Count;
            }
        }

        public ShiftSummaryReport(Shift shift, ShiftSalesTotals payments, IList<SalesTransaction> sales, IList<InvoiceLine> checks, Guid checkType)
        {
            Name = "Αναφορά βάρδιας";
            Culture = Greek;
            Style.Font.Name = "Segoe UI";
            Width = Unit.Point(PageWidth);
            PageSettings.PaperKind = System.Drawing.Printing.PaperKind.A4;
            var side = Unit.Point(36);
            var vertical = Unit.Point(22);
            PageSettings.Margins = new MarginsU(side, side, vertical, vertical);
            var rows = new List<FlowRow>();
            var total = new FlowRow(1, "Γενικό σύνολο", true, sales);
            var fuels = sales.GroupBy(s => s.Nozzle?.FuelType?.Name ?? "Χωρίς καύσιμο").OrderBy(g => g.Key);
            foreach (var fuel in fuels)
            {
                var fuelRow = new FlowRow(1, fuel.Key, false, fuel);
                fuelRow.SetAmountShare(total.Amount);
                rows.Add(fuelRow);
            }
            total.SetAmountShare(total.Amount);
            rows.Add(total);
            // Match the existing pump report's exclusion of internal and unbilled sales.
            var externalSales = sales.Where(s => !ShiftReportFunctions.IsInternale(s.InvoiceLines)).ToList();
            var pumps = externalSales.GroupBy(s => s.Nozzle?.Dispenser?.OfficialPumpNumber).OrderBy(g => g.Key);
            foreach (var pump in pumps)
            {
                string pumpName = "Αντλία " + (pump.Key?.ToString() ?? "—");
                var pumpRow = new FlowRow(2, pumpName, true, pump);
                rows.Add(pumpRow);
                var nozzles = pump.GroupBy(s => new { Number = s.Nozzle?.OfficialNozzleNumber, Fuel = s.Nozzle?.FuelType?.Name }).OrderBy(g => g.Key.Number).ThenBy(g => g.Key.Fuel);
                foreach (var nozzle in nozzles)
                {
                    string label = string.Format("    {0} · {1}", nozzle.Key.Number, nozzle.Key.Fuel);
                    var nozzleRow = new FlowRow(2, label, false, nozzle);
                    rows.Add(nozzleRow);
                }
            }
            var pumpTotal = new FlowRow(2, "Γενικό σύνολο", true, externalSales);
            rows.Add(pumpTotal);
            DataSource = rows;
            AddSummary(shift, total, payments);
            AddFlowTable();
            AddLiterChecks(shift.ShiftId, checks, checkType);
            var footer = new PageFooterSection { Height = Unit.Point(22) };
            Items.Add(footer);
            Cell(footer, 0, 0, 330, 18, "ASFuelControl   ·   Αναφορά βάρδιας", 8);
            Cell(footer, 330, 0, 193, 18, "Σελίδα {PageNumber} / {PageCount}", 8, right: true);
        }

        private void AddSummary(Shift shift, FlowRow total, ShiftSalesTotals payments)
        {
            var block = new ReportHeaderSection();
            Items.Add(block);
            string day = shift.ShiftBegin.ToString("dddd, d MMMM yyyy", Greek);
            Cell(block, 0, 0, 190, 22, "ASFuelControl", 12, true).Style.Color = Teal;
            Cell(block, 190, 0, 333, 22, day, 10, right: true);
            Cell(block, 0, 27, PageWidth, 41, "Αναφορά βάρδιας", 28, true);
            string user = "Χειριστής   " + shift.ApplicationUser?.UserName;
            Cell(block, 0, 70, 210, 26, user, 10);
            string end = "Σε εξέλιξη";
            if (shift.ShiftEnd.HasValue)
            {
                string format = shift.ShiftEnd.Value.Date == shift.ShiftBegin.Date ? "HH:mm" : "dd/MM/yyyy HH:mm";
                end = shift.ShiftEnd.Value.ToString(format, Greek);
            }
            string period = string.Format(Greek, "Έναρξη  {0:HH:mm}     /     Λήξη  {1}", shift.ShiftBegin, end);
            Cell(block, 210, 70, 313, 26, period, 10, right: true);
            string amount = total.Amount.ToString("C2", Greek);
            string volume = total.Volume.ToString("N2", Greek) + " Lt";
            string count = total.Count.ToString("N0", Greek);
            string average = total.Average.ToString("C2", Greek);
            Metric(block, 0, 150, "ΑΞΙΑ ΕΚΡΟΩΝ", amount);
            Metric(block, 150, 145, "ΟΓΚΟΣ", volume);
            Metric(block, 295, 101, "ΚΙΝΗΣΕΙΣ", count);
            Metric(block, 396, 127, "ΜΕΣΗ ΚΙΝΗΣΗ", average);
            Cell(block, 0, 170, PageWidth, 32, "Ανάλυση πληρωμών", 18, true);
            PaymentRow(block, 204, "Τρόπος πληρωμής", "Μερίδιο", "Ποσό", true, true);
            int y = 225;
            foreach (var payment in payments.PaymentTotals)
            {
                if (payment.Amount == 0m)
                {
                    continue;
                }
                decimal share = payments.GrandTotal == 0m ? 0m : payment.Amount / payments.GrandTotal;
                string percent = payments.GrandTotal == 0m ? "—" : share.ToString("P2", Greek);
                string paid = payment.Amount.ToString("C2", Greek);
                PaymentRow(block, y, payment.Description, percent, paid, false, false);
                if (share > 0m && share <= 1m)
                {
                    double filled = 155 * (double)share;
                    Bar(block, 180, y + 9, filled, Teal);
                    Bar(block, 180 + filled, y + 9, 155 - filled, Rule);
                }
                y += 21;
            }
            string paidTotal = payments.GrandTotal.ToString("C2", Greek);
            string totalShare = payments.GrandTotal == 0m ? "—" : "100,00%";
            PaymentRow(block, y, "Σύνολο πληρωμών", totalShare, paidTotal, true, false);
            y += 21;
            decimal difference = total.Amount - payments.GrandTotal;
            if (difference != 0m)
            {
                string differenceText = difference.ToString("C2", Greek);
                PaymentRow(block, y, "Διαφορά εκροών − πληρωμών", "", differenceText, false, false);
                y += 21;
            }
            block.Height = Unit.Point(y + 4);
        }

        private static void Bar(ReportSection section, double x, int y, double width, Color color)
        {
            if (width < 0.1)
            {
                return;
            }
            var bar = new Panel { Left = Unit.Point(x), Top = Unit.Point(y), Width = Unit.Point(width), Height = Unit.Point(3) };
            bar.Style.BackgroundColor = color;
            section.Items.Add(bar);
        }

        private static void Metric(ReportSection section, int x, int width, string label, string value)
        {
            var title = Cell(section, x, 102, width, 23, label, 8, true);
            title.Style.BackgroundColor = Mint;
            title.Style.Color = Teal;
            var figure = Cell(section, x, 125, width, 33, value, 16, true);
            figure.Style.BackgroundColor = Mint;
        }

        private static void PaymentRow(ReportSection section, int y, string label, string share, string amount, bool bold, bool header)
        {
            var name = Cell(section, 0, y, 177, 20, label, 9, bold);
            var graph = Cell(section, 177, y, 162, 20, "", 9);
            var percent = Cell(section, 339, y, 84, 20, share, 9, bold, true);
            var value = Cell(section, 423, y, 100, 20, amount, 9, bold, true);
            foreach (var cell in new[] { name, graph, percent, value })
            {
                TableStyle(cell, header);
            }
        }

        private void AddFlowTable()
        {
            var header = new GroupHeaderSection { Height = Unit.Point(55), PrintOnEveryPage = true };
            var group = new Group { Name = "flowSection", GroupHeader = header, GroupKeepTogether = GroupKeepTogether.FirstDetail };
            var sectionKey = new Grouping("=Fields.Section");
            group.Groupings.Add(sectionKey);
            Groups.Add(group);
            Items.Add(header);
            Cell(header, 0, 4, PageWidth, 29, "= IIf(Fields.Section = 1, 'Εκροές ανά καύσιμο', 'Εκροές ανά αντλία')", 16, true);
            var detailRow = new DetailSection { Height = Unit.Point(18), KeepTogether = true };
            Items.Add(detailRow);
            int[] edges = { 0, 131, 197, 270, 358, 426, PageWidth };
            string[] labels = { "= IIf(Fields.Section = 1, 'Καύσιμο', 'Αντλία / Ακροσωλήνιο')", "= IIf(Fields.Section = 1, 'Μερίδιο αξίας', '')", "Αξία (€)", "Όγκος (Lt)", "Κινήσεις", "€ / κίνηση" };
            string[] fields = { "=Fields.Label", "=Fields.AmountShare", "=Fields.Amount", "=Fields.Volume", "=Fields.Count", "=Fields.Average" };
            for (int i = 0; i < fields.Length; i++)
            {
                int width = edges[i + 1] - edges[i];
                var caption = Cell(header, edges[i], 34, width, 20, labels[i], 8, true, i > 0);
                TableStyle(caption, true);
                var value = Cell(detailRow, edges[i], 0, width, 18, fields[i], 9, false, i > 0);
                var weight = new Binding("Style.Font.Bold", "=Fields.Bold");
                value.Bindings.Add(weight);
                if (i >= 2)
                {
                    value.Format = i == 4 ? "{0:N0}" : "{0:N2}";
                }
                TableStyle(value, false);
            }
        }

        private void AddLiterChecks(Guid shiftId, IList<InvoiceLine> checks, Guid checkType)
        {
            var footer = new ReportFooterSection();
            Items.Add(footer);
            if (checks.Count == 0)
            {
                Cell(footer, 0, 8, 155, 22, "Λιτρομετρήσεις", 11, true);
                Cell(footer, 155, 8, 368, 22, "Καμία καταχώριση", 9);
                footer.Height = Unit.Point(30);
                return;
            }
            var liter = new ShiftLiterCheck { DataSource = checks };
            foreach (var section in liter.Items.OfType<ReportSectionBase>())
            {
                foreach (var box in section.Items.OfType<TextBox>())
                {
                    box.Style.Font.Name = "Segoe UI";
                    box.Style.Color = Ink;
                    if (box.StyleName == "Caption")
                    {
                        box.Style.BackgroundColor = HeaderFill;
                        box.Style.Font.Bold = true;
                        box.Style.Font.Size = Unit.Point(8);
                    }
                    else if (box.StyleName == "Title")
                    {
                        box.Style.Font.Bold = true;
                        box.Style.Font.Size = Unit.Point(11);
                    }
                }
            }
            liter.ReportParameters[0].Value = shiftId.ToString();
            liter.ReportParameters[1].Value = checkType.ToString("D");
            var source = new InstanceReportSource { ReportDocument = liter };
            var checkReport = new SubReport { ReportSource = source, Top = Unit.Point(6), Width = Unit.Point(PageWidth), Height = Unit.Point(20), KeepTogether = false };
            footer.Items.Add(checkReport);
            footer.Height = Unit.Point(26);
            footer.KeepTogether = false;
        }

        private static TextBox Cell(ReportSectionBase section, double x, double y, double width, double height, string value, int font, bool bold = false, bool right = false)
        {
            var box = new TextBox { Left = Unit.Point(x), Top = Unit.Point(y), Width = Unit.Point(width), Height = Unit.Point(height), Value = value };
            box.Style.Font.Size = Unit.Point(font);
            box.Style.Font.Bold = bold;
            box.Style.Color = Ink;
            box.Style.Padding.Left = Unit.Point(4);
            box.Style.Padding.Right = Unit.Point(4);
            box.Style.VerticalAlign = VerticalAlign.Middle;
            box.Style.TextAlign = right ? HorizontalAlign.Right : HorizontalAlign.Left;
            section.Items.Add(box);
            return box;
        }

        private static void TableStyle(TextBox cell, bool header)
        {
            cell.Style.BorderStyle.Bottom = BorderType.Solid;
            cell.Style.BorderWidth.Bottom = Unit.Point(0.5);
            cell.Style.BorderColor.Bottom = Rule;
            if (header)
            {
                cell.Style.BackgroundColor = HeaderFill;
            }
        }
    }
}
