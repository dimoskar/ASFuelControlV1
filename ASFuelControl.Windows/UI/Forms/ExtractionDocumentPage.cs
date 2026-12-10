using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ASFuelControl.Windows.UI.Forms
{
    internal sealed class ExtractionDocumentPage : UserControl
    {
        private static readonly Color Ink = Color.FromArgb(20, 41, 67);
        private static readonly Color Muted = Color.FromArgb(73, 97, 122);
        private static readonly Color Edge = Color.FromArgb(213, 224, 236);
        private static readonly Color Wash = Color.FromArgb(245, 248, 252);
        private static readonly Color Blue = Color.FromArgb(9, 96, 164);
        private static readonly Color Highlight = Color.FromArgb(234, 245, 254);
        private static readonly Color Green = Color.FromArgb(8, 113, 73);
        private readonly Font body = new Font("Segoe UI", 10F);
        private readonly Font small = new Font("Segoe UI", 9F);
        private readonly Font emphasis = new Font("Segoe UI", 10F, FontStyle.Bold);
        private readonly Font heading = new Font("Segoe UI", 20F, FontStyle.Bold);
        private readonly Data.DatabaseModel database;
        private readonly Timer searchDelay = new Timer { Interval = 200 };
        private readonly TextBox traderSearch = new TextBox { Dock = DockStyle.Top, AccessibleName = "Αναζήτηση με επωνυμία ή ΑΦΜ", TabIndex = 0 };
        private readonly ListBox traderResults = new ListBox
        {
            Dock = DockStyle.Top,
            Height = 82,
            IntegralHeight = false,
            DrawMode = DrawMode.OwnerDrawFixed,
            DisplayMember = "Name",
            AccessibleName = "Συναλλασσόμενοι",
            TabIndex = 1
        };
        private readonly ComboBox vehicles = new ComboBox
        {
            Dock = DockStyle.Top,
            DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = "PlateNumber",
            AccessibleName = "Όχημα",
            TabIndex = 2
        };
        private readonly ComboBox documentTypes = new ComboBox
        {
            Dock = DockStyle.Top,
            DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = "Description",
            AccessibleName = "Τύπος παραστατικού",
            TabIndex = 3
        };
        private readonly Label traderSummary = new Label();
        private readonly Label vehicleSummary = new Label();
        private readonly Label typeSummary = new Label();
        private readonly Label searchMessage = new Label();
        private readonly Label vehicleHint = new Label();
        private readonly Label typeHint = new Label();
        private readonly Label status = new Label();
        private readonly Panel traderField;
        private readonly Panel vehicleField;
        private readonly Panel typeField;
        private Data.Trader selectedTrader;
        private bool updating;
        private bool loaded;

        internal Button NextButton { get; private set; }
        internal Button BackButton { get; private set; }
        internal Button CancelButton { get; private set; }
        internal event EventHandler SelectionChanged;

        internal ExtractionDocumentPage(Data.DatabaseModel database)
        {
            this.database = database;
            Dock = DockStyle.Fill;
            Font = body;
            ForeColor = Ink;
            BackColor = Wash;
            traderResults.ItemHeight = 24;
            searchDelay.Tick += SearchElapsed;
            traderSearch.TextChanged += SearchChanged;
            traderResults.DrawItem += DrawTrader;
            traderResults.SelectedIndexChanged += TraderChanged;
            vehicles.SelectedIndexChanged += DetailChanged;
            documentTypes.SelectedIndexChanged += DetailChanged;

            var detail = Column();
            detail.Margin = new Padding(0, 0, 16, 0);
            var searchLabel = TextLabel("Αναζήτηση με επωνυμία ή ΑΦΜ", small, Muted);
            traderField = Field("1", "Συναλλασσόμενος", searchLabel, traderSearch, traderResults, searchMessage);
            vehicleField = Field("2", "Όχημα", vehicles, vehicleHint);
            typeField = Field("3", "Τύπος παραστατικού", documentTypes, typeHint);
            traderField.TabIndex = 0;
            vehicleField.TabIndex = 1;
            typeField.TabIndex = 2;
            detail.Controls.Add(traderField);
            detail.Controls.Add(vehicleField);
            detail.Controls.Add(typeField);

            var layout = Column();
            layout.ColumnCount = 2;
            layout.ColumnStyles.Clear();
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
            layout.Padding = new Padding(24, 16, 24, 10);
            layout.Controls.Add(detail, 0, 0);
            var summary = CreateSummary();
            layout.Controls.Add(summary, 1, 0);

            var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, TabIndex = 0 };
            viewport.Controls.Add(layout);
            Controls.Add(viewport);
            var header = CreateHeader();
            Controls.Add(header);
            var footer = CreateFooter();
            Controls.Add(footer);
            UpdateSelection();
        }

        internal void Open()
        {
            if (!loaded)
            {
                var types = database.InvoiceTypes.Where(t => t.TransactionType == 0 && t.InternalDeliveryDescription != null && t.InternalDeliveryDescription != "")
                    .OrderBy(t => t.Description).ThenBy(t => t.InvoiceTypeId).ToArray();
                documentTypes.Items.AddRange(types);
                LoadTraders();
                loaded = true;
            }
        }

        internal void FocusSelection()
        {
            if (selectedTrader == null)
                traderSearch.Focus();
            else if (vehicles.SelectedIndex < 0 && vehicles.Enabled)
                vehicles.Focus();
            else if (documentTypes.SelectedIndex < 0 && documentTypes.Enabled)
                documentTypes.Focus();
            else if (NextButton.Enabled)
                NextButton.Focus();
        }

        internal bool TryGetSelection(out Guid traderId, out Guid vehicleId, out Guid invoiceTypeId)
        {
            var vehicle = vehicles.SelectedItem as Data.Vehicle;
            var documentType = documentTypes.SelectedItem as Data.InvoiceType;
            traderId = selectedTrader == null ? Guid.Empty : selectedTrader.TraderId;
            vehicleId = vehicle == null ? Guid.Empty : vehicle.VehicleId;
            invoiceTypeId = documentType == null ? Guid.Empty : documentType.InvoiceTypeId;
            return traderId != Guid.Empty && vehicleId != Guid.Empty && invoiceTypeId != Guid.Empty && vehicle.TraderId == traderId;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                searchDelay.Dispose();
                body.Dispose();
                small.Dispose();
                emphasis.Dispose();
                heading.Dispose();
            }
            base.Dispose(disposing);
        }

        private void SearchChanged(object sender, EventArgs e)
        {
            searchDelay.Stop();
            searchDelay.Start();
        }

        private void SearchElapsed(object sender, EventArgs e)
        {
            searchDelay.Stop();
            LoadTraders();
        }

        private void LoadTraders()
        {
            const int resultLimit = 100;
            string term = traderSearch.Text.Trim();
            var query = database.Traders;
            if (term.Length > 0)
                query = query.Where(t => t.Name.Contains(term) || t.TaxRegistrationNumber.Contains(term));
            var results = query.OrderBy(t => t.Name).ThenBy(t => t.TraderId).Take(resultLimit + 1).ToArray();
            var visible = results.Take(resultLimit).ToArray();
            updating = true;
            traderResults.BeginUpdate();
            try
            {
                traderResults.Items.Clear();
                traderResults.Items.AddRange(visible);
                if (selectedTrader != null)
                    traderResults.SelectedIndex = Array.FindIndex(visible, t => t.TraderId == selectedTrader.TraderId);
            }
            finally
            {
                traderResults.EndUpdate();
                updating = false;
            }
            string message = results.Length == 0 ? "Δεν βρέθηκε συναλλασσόμενος." : results.Length > resultLimit ? "Περιορίστε την αναζήτηση για περισσότερα αποτελέσματα." : "";
            SetHint(searchMessage, message);
        }

        private void TraderChanged(object sender, EventArgs e)
        {
            var trader = traderResults.SelectedItem as Data.Trader;
            if (updating || trader == null || trader == selectedTrader)
                return;
            Guid traderId = trader.TraderId;
            var matching = database.Vehicles.Where(v => v.TraderId == traderId).OrderBy(v => v.PlateNumber).ThenBy(v => v.VehicleId).ToArray();
            updating = true;
            try
            {
                selectedTrader = trader;
                vehicles.Items.Clear();
                vehicles.Items.AddRange(matching);
                documentTypes.SelectedIndex = -1;
            }
            finally
            {
                updating = false;
            }
            UpdateSelection();
        }

        private void DetailChanged(object sender, EventArgs e)
        {
            if (!updating)
                UpdateSelection();
        }

        private void UpdateSelection()
        {
            var vehicle = vehicles.SelectedItem as Data.Vehicle;
            var type = documentTypes.SelectedItem as Data.InvoiceType;
            vehicles.Enabled = vehicles.Items.Count > 0;
            documentTypes.Enabled = vehicle != null && documentTypes.Items.Count > 0;
            string missingVehicle = selectedTrader == null ? "Επιλέξτε πρώτα συναλλασσόμενο." : "Ο συναλλασσόμενος δεν έχει καταχωρισμένα οχήματα.";
            string missingType = vehicle == null ? "Επιλέξτε πρώτα όχημα." : "Δεν υπάρχουν διαθέσιμοι τύποι παραστατικού.";
            SetHint(vehicleHint, vehicles.Enabled ? "" : missingVehicle);
            SetHint(typeHint, documentTypes.Enabled ? "" : missingType);
            traderSummary.Text = selectedTrader == null ? "Εκκρεμεί" : selectedTrader.Name;
            vehicleSummary.Text = vehicle == null ? "Εκκρεμεί" : vehicle.PlateNumber;
            typeSummary.Text = type == null ? "Εκκρεμεί" : type.Description;

            traderField.BackColor = selectedTrader == null ? Blue : Edge;
            vehicleField.BackColor = selectedTrader != null && vehicle == null ? Blue : Edge;
            typeField.BackColor = vehicle != null && type == null ? Blue : Edge;
            Guid traderId, vehicleId, invoiceTypeId;
            bool ready = TryGetSelection(out traderId, out vehicleId, out invoiceTypeId);
            NextButton.Enabled = ready;
            status.Text = selectedTrader == null ? "Ξεκινήστε επιλέγοντας συναλλασσόμενο."
                : vehicle == null ? "Επιλέξτε όχημα του συναλλασσομένου."
                : type == null ? "Επιλέξτε τον τύπο παραστατικού."
                : "Οι επιλογές σας είναι έτοιμες.";
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        private void DrawTrader(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0)
                return;
            var trader = (Data.Trader)traderResults.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var background = new SolidBrush(selected ? Highlight : Color.White))
                e.Graphics.FillRectangle(background, e.Bounds);
            string registration = string.IsNullOrWhiteSpace(trader.TaxRegistrationNumber) ? "" : "ΑΦΜ " + trader.TaxRegistrationNumber;
            var registrationSize = TextRenderer.MeasureText(registration, small);
            var nameBounds = Rectangle.FromLTRB(e.Bounds.Left + 6, e.Bounds.Top, Math.Max(e.Bounds.Left + 6, e.Bounds.Right - registrationSize.Width - 9), e.Bounds.Bottom);
            var registrationBounds = Rectangle.FromLTRB(nameBounds.Right, e.Bounds.Top, e.Bounds.Right - 5, e.Bounds.Bottom);
            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(e.Graphics, trader.Name, body, nameBounds, Ink, flags);
            TextRenderer.DrawText(e.Graphics, registration, small, registrationBounds, Muted, flags | TextFormatFlags.Right);
            e.DrawFocusRectangle();
        }

        private TableLayoutPanel CreateHeader()
        {
            var header = Column();
            header.BackColor = Color.White;
            header.Padding = new Padding(24, 16, 24, 0);
            var title = TextLabel("Στοιχεία παραστατικού εξαγωγής", heading, Ink);
            var instructions = TextLabel("Επιλέξτε συναλλασσόμενο, όχημα και τύπο παραστατικού.", body, Muted);
            header.Controls.Add(title);
            header.Controls.Add(instructions);
            var steps = Row(4);
            steps.Margin = new Padding(0, 10, 0, 0);
            for (int i = 0; i < 4; i++)
                steps.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            AddStep(steps, 0, "✓ Κίνηση", Green);
            AddStep(steps, 1, "2. Παραστατικό", Blue);
            AddStep(steps, 2, "3. Δεξαμενές", Muted);
            AddStep(steps, 3, "4. Επιβεβαίωση", Muted);
            header.Controls.Add(steps);
            return header;
        }

        private void AddStep(TableLayoutPanel steps, int column, string caption, Color color)
        {
            var cell = Column();
            cell.Margin = new Padding(0, 0, 8, 0);
            var label = TextLabel(caption, emphasis, color);
            label.Padding = new Padding(0, 0, 0, 6);
            cell.Controls.Add(label);
            var rule = new Panel { BackColor = color == Blue ? Blue : Edge, Height = 3, Dock = DockStyle.Top, Margin = Padding.Empty };
            cell.Controls.Add(rule);
            steps.Controls.Add(cell, column, 0);
        }

        private Panel CreateSummary()
        {
            var content = Column();
            var title = TextLabel("Οι επιλογές σας", emphasis, Ink);
            content.Controls.Add(title);
            AddSummaryLine(content, "Συναλλασσόμενος", traderSummary);
            AddSummaryLine(content, "Πινακίδα οχήματος", vehicleSummary);
            AddSummaryLine(content, "Τύπος παραστατικού", typeSummary);
            var timing = TextLabel("Το παραστατικό εκδίδεται μετά την εξαγωγή, με τους συνολικούς όγκους που μετρήθηκαν στις επιλεγμένες δεξαμενές.", small, Ink);
            timing.BackColor = Highlight;
            timing.Padding = new Padding(8);
            timing.Margin = new Padding(0, 8, 0, 0);
            content.Controls.Add(timing);
            var summary = Frame(content);
            summary.Margin = Padding.Empty;
            summary.SizeChanged += WrapSummary;
            return summary;

            void WrapSummary(object sender, EventArgs e)
            {
                int textWidth = summary.ClientSize.Width - summary.Padding.Horizontal - content.Padding.Horizontal;
                if (textWidth <= 0 || timing.MaximumSize.Width == textWidth)
                    return;
                content.SuspendLayout();
                foreach (Control control in content.Controls)
                {
                    if (control is Label)
                        control.MaximumSize = new Size(textWidth, 0);
                }
                content.ResumeLayout(true);
            }
        }

        private void AddSummaryLine(TableLayoutPanel content, string labelText, Label value)
        {
            var line = new Panel { Height = 1, Dock = DockStyle.Top, BackColor = Edge, Margin = new Padding(0, 5, 0, 3) };
            var label = TextLabel(labelText, small, Muted);
            StyleLabel(value, emphasis, Ink);
            content.Controls.Add(line);
            content.Controls.Add(label);
            content.Controls.Add(value);
        }

        private TableLayoutPanel CreateFooter()
        {
            var footer = Row(4);
            footer.Dock = DockStyle.Bottom;
            footer.BackColor = Color.White;
            footer.Padding = new Padding(24, 9, 24, 9);
            footer.TabIndex = 1;
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 3; i++)
                footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            StyleLabel(status, small, Muted);
            status.Anchor = AnchorStyles.Left;
            CancelButton = DeliveryWizardButtons.Create("Ακύρωση", false);
            BackButton = DeliveryWizardButtons.Create("Πίσω", false);
            NextButton = DeliveryWizardButtons.Create("Επιλογή δεξαμενών →", true);
            footer.Controls.Add(status, 0, 0);
            footer.Controls.Add(CancelButton, 1, 0);
            footer.Controls.Add(BackButton, 2, 0);
            footer.Controls.Add(NextButton, 3, 0);
            return footer;
        }

        private Panel Field(string number, string caption, params Control[] controls)
        {
            var layout = Row(2);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var badge = TextLabel(number, emphasis, Blue);
            badge.BackColor = Highlight;
            badge.Padding = new Padding(7, 3, 7, 3);
            badge.Margin = new Padding(0, 0, 9, 0);
            var contents = Column();
            var title = TextLabel(caption, emphasis, Ink);
            contents.Controls.Add(title);
            foreach (var control in controls)
            {
                var label = control as Label;
                if (label != null && label.Text.Length == 0)
                    StyleLabel(label, small, Muted);
                contents.Controls.Add(control);
            }
            layout.Controls.Add(badge, 0, 0);
            layout.Controls.Add(contents, 1, 0);
            var frame = Frame(layout);
            frame.Margin = new Padding(0, 0, 0, 8);
            return frame;
        }

        private static Panel Frame(TableLayoutPanel content)
        {
            content.BackColor = Color.White;
            content.Padding = new Padding(11, 8, 11, 8);
            var frame = new Panel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Padding = new Padding(1), BackColor = Edge };
            frame.Controls.Add(content);
            return frame;
        }

        private static void SetHint(Label label, string message)
        {
            label.Text = message;
            label.Visible = message.Length > 0;
        }

        private static Label TextLabel(string text, Font font, Color color)
        {
            var label = new Label { Text = text };
            StyleLabel(label, font, color);
            return label;
        }

        private static void StyleLabel(Label label, Font font, Color color)
        {
            label.AutoSize = true;
            label.Dock = DockStyle.Top;
            label.Font = font;
            label.ForeColor = color;
            label.Margin = new Padding(0, 0, 0, 3);
        }

        private static TableLayoutPanel Column()
        {
            var panel = Row(1);
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return panel;
        }

        private static TableLayoutPanel Row(int columns)
        {
            return new TableLayoutPanel
            {
                ColumnCount = columns,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top,
                Margin = Padding.Empty
            };
        }
    }
}
