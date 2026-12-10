using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using ASFuelControl.VirtualDevices;

namespace ASFuelControl.Windows.UI.Forms
{
    internal sealed class DeliveryConfirmation : UserControl
    {
        private static readonly Color Ink = Color.FromArgb(24, 45, 57);
        private static readonly Color Muted = Color.FromArgb(78, 100, 113);
        private static readonly Color Edge = Color.FromArgb(203, 216, 222);
        private static readonly Color Wash = Color.FromArgb(244, 248, 250);
        private static readonly Color Blue = Color.FromArgb(0, 105, 149);
        private static readonly CultureInfo Greek = CultureInfo.GetCultureInfo("el-GR");
        private readonly Font body = new Font("Segoe UI", 10F);
        private readonly Font heading = new Font("Segoe UI", 20F, FontStyle.Bold);
        private readonly Font quantity = new Font("Segoe UI", 21F, FontStyle.Bold);
        private readonly Font emphasis = new Font("Segoe UI", 12F, FontStyle.Bold);
        private readonly Panel viewport = new Panel();
        private readonly Dictionary<VirtualTank, Label> statuses = new Dictionary<VirtualTank, Label>();

        internal Button ConfirmButton { get; private set; }
        internal Button BackButton { get; private set; }
        internal Button CancelAction { get; private set; }

        internal DeliveryConfirmation()
        {
            Dock = DockStyle.Fill;
            BackColor = Color.White;
            Font = body;
            viewport.Dock = DockStyle.Fill;
            viewport.AutoScroll = true;
            Controls.Add(viewport);
            var footer = Grid(4);
            footer.AutoSize = false;
            footer.Dock = DockStyle.Bottom;
            footer.Height = 54;
            footer.Padding = new Padding(24, 9, 24, 9);
            footer.BackColor = Color.White;
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 3; i++)
                footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            CancelAction = DeliveryWizardButtons.Create("Ακύρωση", false);
            BackButton = DeliveryWizardButtons.Create("Πίσω", false);
            ConfirmButton = DeliveryWizardButtons.Create("Θέση σε αναμονή", true);
            footer.Controls.Add(CancelAction, 1, 0);
            footer.Controls.Add(BackButton, 2, 0);
            footer.Controls.Add(ConfirmButton, 3, 0);
            Controls.Add(footer);
        }

        internal void ShowSelection(Data.InvoiceLine line, VirtualTank[] tanks)
        {
            viewport.SuspendLayout();
            try
            {
                statuses.Clear();
                while (viewport.Controls.Count > 0)
                    viewport.Controls[0].Dispose();
                var sheet = Grid(1);
                sheet.Dock = DockStyle.Top;
                sheet.Padding = new Padding(28, 18, 28, 16);
                sheet.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                bool delivery = line != null;
                var titleRow = Pair();
                string title = delivery ? "Επιβεβαίωση παραλαβής" : "Επιβεβαίωση εξαγωγής";
                AddText(titleRow, 0, 0, title, heading, Ink);
                var step = AddText(titleRow, 1, 0, "Βήμα 4 από 4", body, Muted);
                step.Anchor = AnchorStyles.Right;
                sheet.Controls.Add(titleRow);
                var progress = Grid(4);
                progress.Margin = new Padding(0, 4, 0, 16);
                for (int i = 0; i < 4; i++)
                {
                    progress.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
                    var segment = new Panel { Dock = DockStyle.Top, Height = 3, BackColor = i == 3 ? Blue : Edge, Margin = new Padding(0, 0, 4, 0) };
                    progress.Controls.Add(segment, i, 0);
                }
                sheet.Controls.Add(progress);
                if (delivery)
                {
                    var document = Document(line);
                    sheet.Controls.Add(document);
                }
                string tanksTitle = delivery ? "Επιλεγμένες δεξαμενές · " + line.FuelType.Name : "Επιλεγμένες δεξαμενές";
                var section = TextLabel(tanksTitle, emphasis, Ink);
                section.Margin = new Padding(0, 14, 0, 6);
                sheet.Controls.Add(section);
                foreach (var tank in tanks)
                {
                    var row = TankRow(tank, delivery);
                    sheet.Controls.Add(row);
                }
                string noteText = delivery
                    ? "ⓘ  Τα λίτρα θα κατανεμηθούν βάσει των μετρήσεων, μόλις ολοκληρωθούν οι παραλαβές και όλες οι επιλεγμένες δεξαμενές επιστρέψουν σε αδράνεια."
                    : "ⓘ  Το παραστατικό εξαγωγής θα δημιουργηθεί με τους συνολικούς μετρημένους όγκους όταν όλες οι επιλεγμένες δεξαμενές επιστρέψουν σε αδράνεια.";
                var note = TextLabel(noteText, body, Muted);
                note.Dock = DockStyle.Fill;
                note.Margin = new Padding(0, 14, 0, 0);
                sheet.Controls.Add(note);
                viewport.Controls.Add(sheet);
                RefreshStatuses();
            }
            finally
            {
                viewport.ResumeLayout(true);
                viewport.AutoScrollPosition = Point.Empty;
            }
        }

        private TableLayoutPanel Document(Data.InvoiceLine line)
        {
            var document = Grid(1);
            document.CellBorderStyle = TableLayoutPanelCellBorderStyle.Single;
            var identity = Grid(3);
            identity.Padding = new Padding(12, 8, 12, 8);
            identity.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            identity.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            identity.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var icon = new PictureBox { Size = new Size(31, 31), SizeMode = PictureBoxSizeMode.Zoom, Image = Properties.Resources.Invoice, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 12, 0) };
            identity.Controls.Add(icon, 0, 0);
            identity.SetRowSpan(icon, 2);
            AddText(identity, 1, 0, "Παραστατικό παραλαβής", body, Muted);
            var invoice = line.Invoice;
            string reference = string.Format("{0} {1} {2}", invoice.InvoiceType.Abbreviation, invoice.Series, invoice.Number);
            AddText(identity, 1, 1, reference, emphasis, Ink);
            string timestamp = invoice.TransactionDate.ToString("dd/MM/yyyy · HH:mm", Greek);
            var date = AddText(identity, 2, 0, timestamp, body, Muted);
            identity.SetRowSpan(date, 2);
            date.Anchor = AnchorStyles.Right;
            document.Controls.Add(identity);
            var volumes = Grid(2);
            volumes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            volumes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            volumes.BackColor = Wash;
            volumes.Padding = new Padding(15, 8, 15, 8);
            AddText(volumes, 0, 0, "Όγκος παραστατικού", body, Muted);
            AddText(volumes, 1, 0, "Όγκος στους 15°C", body, Muted);
            string ambient = line.Volume.ToString("N2", Greek) + " L";
            string normalized = line.VolumeNormalized.ToString("N2", Greek) + " L";
            AddText(volumes, 0, 1, ambient, quantity, Ink);
            AddText(volumes, 1, 1, normalized, quantity, Ink);
            document.Controls.Add(volumes);
            return document;
        }

        private TableLayoutPanel TankRow(VirtualTank tank, bool delivery)
        {
            var row = Pair();
            row.Padding = new Padding(4, 4, 2, 0);
            string name = "Δεξαμενή " + tank.TankNumber;
            if (!delivery)
                name += " · " + tank.FuelTypeDescription;
            AddText(row, 0, 0, name, body, Ink);
            var status = AddText(row, 1, 0, "", body, Ink);
            status.Anchor = AnchorStyles.Right;
            status.Padding = new Padding(10, 2, 10, 2);
            statuses.Add(tank, status);
            var rule = new Panel { Height = 1, Dock = DockStyle.Top, BackColor = Edge, Margin = new Padding(0, 6, 0, 0) };
            row.Controls.Add(rule, 0, 1);
            row.SetColumnSpan(rule, 2);
            return row;
        }

        internal void RefreshStatuses()
        {
            bool ready = statuses.Count > 0;
            foreach (var pair in statuses)
            {
                bool eligible = pair.Key.CanStartWizardOperation;
                ready &= eligible;
                string caption = eligible ? "●  Σε αδράνεια" : "●  Μη διαθέσιμη";
                if (pair.Value.Text == caption)
                    continue;
                pair.Value.Text = caption;
                pair.Value.ForeColor = eligible ? Color.FromArgb(34, 103, 71) : Color.Maroon;
                pair.Value.BackColor = eligible ? Color.FromArgb(234, 246, 239) : Color.MistyRose;
            }
            ConfirmButton.Enabled = ready;
        }

        private static TableLayoutPanel Grid(int columns)
        {
            return new TableLayoutPanel { ColumnCount = columns, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = Padding.Empty };
        }

        private static TableLayoutPanel Pair()
        {
            var row = Grid(2);
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            return row;
        }

        private static Label TextLabel(string caption, Font font, Color ink)
        {
            return new Label { Text = caption, AutoSize = true, Font = font, ForeColor = ink, Margin = new Padding(0, 2, 4, 2), UseMnemonic = false, Anchor = AnchorStyles.Left };
        }

        private static Label AddText(TableLayoutPanel parent, int column, int row, string caption, Font font, Color ink)
        {
            var label = TextLabel(caption, font, ink);
            parent.Controls.Add(label, column, row);
            return label;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                body.Dispose();
                heading.Dispose();
                quantity.Dispose();
                emphasis.Dispose();
            }
        }
    }
}
