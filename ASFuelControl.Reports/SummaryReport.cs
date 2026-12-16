using System.Drawing;
using System.Globalization;
using Telerik.Reporting;
using Telerik.Reporting.Drawing;

namespace ASFuelControl.Reports
{
    internal abstract class SummaryReport : Report
    {
        protected static readonly CultureInfo Greek = CultureInfo.GetCultureInfo("el-GR");
        protected static readonly Color Ink = Color.FromArgb(20, 47, 66);
        protected static readonly Color Teal = Color.FromArgb(0, 103, 94);
        protected static readonly Color Mint = Color.FromArgb(234, 244, 242);
        protected static readonly Color HeaderFill = Color.FromArgb(237, 242, 244);
        protected static readonly Color Rule = Color.FromArgb(205, 217, 220);

        protected SummaryReport(int width)
        {
            Culture = Greek;
            Style.Font.Name = "Segoe UI";
            Width = Unit.Point(width);
            PageSettings.PaperKind = System.Drawing.Printing.PaperKind.A4;
            var side = Unit.Point(36);
            var vertical = Unit.Point(22);
            PageSettings.Margins = new MarginsU(side, side, vertical, vertical);
        }

        protected static TextBox Metric(ReportSection section, int x, int width, string label, string value, int y = 102)
        {
            var title = Cell(section, x, y, width, 23, label, 8, true);
            title.Style.BackgroundColor = Mint;
            title.Style.Color = Teal;
            var figure = Cell(section, x, y + 23, width, 33, value, 16, true);
            figure.Style.BackgroundColor = Mint;
            return figure;
        }

        protected static TextBox Cell(ReportSectionBase section, double x, double y, double width, double height, string value, int font, bool bold = false, bool right = false)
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

        protected static void TableStyle(TextBox cell, bool header)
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
