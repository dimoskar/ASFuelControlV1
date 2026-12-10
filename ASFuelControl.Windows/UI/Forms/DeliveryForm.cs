using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Telerik.WinControls.UI;

namespace ASFuelControl.Windows.UI.Forms
{
    public partial class DeliveryForm : RadForm
    {
        private enum FillModeEnum
        {
            Filling,
            Draining
        }

        private Data.DatabaseModel database = new Data.DatabaseModel(Properties.Settings.Default.DBConnection);
        private FillModeEnum fillMode = FillModeEnum.Filling;
        private List<Data.InvoiceLine> selectedLines = new List<Data.InvoiceLine>();

        public VirtualDevices.VirtualTank[] Tanks { set; get; }
        public Threads.ThreadController Controller { get; set; }
        private readonly ExtractionDocumentPage extractionDocument;
        private readonly DeliveryConfirmation confirmation = new DeliveryConfirmation();

        public DeliveryForm()
        {
            InitializeComponent();
            extractionDocument = new ExtractionDocumentPage(database);
            extractionDocument.Visible = false;
            extractionDocument.NextButton.Click += SelectExtractionTanks;
            extractionDocument.BackButton.Click += BackToOperation;
            extractionDocument.CancelButton.Click += CancelSelection;
            extractionDocument.SelectionChanged += ExtractionSelectionChanged;
            Controls.Add(extractionDocument);
            confirmation.Visible = false;
            Controls.Add(confirmation);
            confirmation.ConfirmButton.Click += FinishSelection;
            confirmation.BackButton.Click += BackToTankSelection;
            confirmation.CancelAction.Click += CancelSelection;
            this.radWizard1.FinishButton.Text = "Θέση σε αναμονή";
            ConfigureWizardButtons();
            this.radWizard1.FinishButton.Click += FinishSelection;
            this.radWizard1.CancelButton.Click += CancelSelection;
            this.radWizard1.SelectedPage = this.wizardPage1;
            this.wizardCompletionPage1.Title = "Επιβεβαίωση";
            this.wizardCompletionPage1.Header = "Ελέγξτε την κίνηση και τις επιλεγμένες δεξαμενές";
            var deliveryChoice = CreateOperationChoice("Παραλαβή Καυσίμου", Properties.Resources.Fill64);
            var extractionChoice = CreateOperationChoice("Εξαγωγή Καυσίμου", Properties.Resources.Drain64);
            operationChoices.Choices.Add(deliveryChoice);
            operationChoices.Choices.Add(extractionChoice);
            deliveryChoice.CheckedChanged += DeliveryChoiceChanged;
            deliveryChoice.Checked = true;
            operationChoices.PerformLayout();
            var availabilityTimer = new Timer(this.components);
            availabilityTimer.Interval = 1000;
            availabilityTimer.Tick += RefreshAvailability;
            availabilityTimer.Start();
        }

        private void ConfigureWizardButtons()
        {
            radWizard1.CommandAreaHeight = 54;
            radWizard1.CommandArea.DrawFill = true;
            radWizard1.CommandArea.GradientStyle = Telerik.WinControls.GradientStyles.Solid;
            radWizard1.CommandArea.BackColor = Color.White;
            radWizard1.CommandArea.Padding = new Padding(24, 4, 24, 4);

            radWizard1.CancelButton.Text = "Ακύρωση";
            radWizard1.BackButton.Text = "Πίσω";
            radWizard1.NextButton.Text = "Επόμενο →";
            radWizard1.CancelButton.MinSize = new Size(100, 34);
            radWizard1.BackButton.MinSize = new Size(85, 34);
            radWizard1.NextButton.MinSize = new Size(122, 34);
            radWizard1.FinishButton.MinSize = new Size(150, 34);
            DeliveryWizardButtons.Apply(radWizard1.CancelButton, false);
            DeliveryWizardButtons.Apply(radWizard1.BackButton, false);
            DeliveryWizardButtons.Apply(radWizard1.NextButton, true);
            DeliveryWizardButtons.Apply(radWizard1.FinishButton, true);
            DeliveryWizardButtons.Apply(newInvoiceButton.ButtonElement, false);
            DeliveryWizardButtons.Apply(radButton1.ButtonElement, false);
        }

        private void RefreshAvailability(object sender, EventArgs e)
        {
            if (radWizard1.SelectedPage == wizardCompletionPage1)
            {
                confirmation.RefreshStatuses();
                return;
            }
            if (radWizard1.SelectedPage != wizardPage4)
                return;
            foreach (var card in tankChoices.Choices.OfType<Controls.TankControlSmall>())
                card.RefreshEligibility();
            UpdateSelectionSummary();
        }

        private void BackToTankSelection(object sender, EventArgs e)
        {
            radWizard1.SelectedPage = wizardPage4;
            radWizard1.Focus();
        }

        private void CancelSelection(object sender, EventArgs e)
        {
            this.DialogResult = DialogResult.Cancel;
        }

        private VirtualDevices.VirtualTank[] SelectedTanks()
        {
            return this.tankChoices.Choices.OfType<Controls.TankControlSmall>().Where(c => c.SelectedForOperation).Select(c => c.Tank).ToArray();
        }

        private void FinishSelection(object sender, EventArgs e)
        {
            try
            {
                var tanks = SelectedTanks();
                bool delivery = fillMode == FillModeEnum.Filling;
                var line = delivery ? selectedLines.Single() : null;
                Guid traderId = Guid.Empty;
                Guid vehicleId = Guid.Empty;
                Guid invoiceTypeId = Guid.Empty;
                if (!delivery && !extractionDocument.TryGetSelection(out traderId, out vehicleId, out invoiceTypeId))
                    throw new InvalidOperationException("Επιλέξτε συναλλασσόμενο, όχημα και τύπο παραστατικού.");
                if (!ValidateTankSelection(tanks))
                    return;
                Guid fuelId = SelectedFuelId();
                Controller.StartTankSelection(tanks, delivery ? line.InvoiceLineId : Guid.Empty, fuelId,
                    invoiceTypeId, vehicleId, traderId);
                this.DialogResult = DialogResult.OK;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void LoadInvoices()
        {

            DateTime dateFrom = this.radDateTimePicker1.Value;
            DateTime dateTo = this.radDateTimePicker2.Value;

            var q = this.database.Invoices.Where(i => i.InvoiceType.TransactionType == 1 && i.Number > 0 && i.InvoiceType.DeliveryType == (int)Common.Enumerators.DeliveryTypeEnum.Delivery &&
                i.TransactionDate <= dateTo && i.TransactionDate >= dateFrom);

            this.invoiceBindingSource.DataSource = q.ToList();
            this.invoiceBindingSource.ResetBindings(false);
            //this.invoiceLinesBindingSource.DataSource = this.invoiceBindingSource;
            //this.invoiceLinesBindingSource.DataMember = "InvoiceLines";
        }

        private void SelectExtractionTanks(object sender, EventArgs e)
        {
            if (radWizard1.SelectedPage == wizardPage3 && ValidatePage())
                radWizard1.SelectedPage = wizardPage4;
        }

        private void BackToOperation(object sender, EventArgs e)
        {
            radWizard1.SelectedPage = wizardPage1;
        }

        private void ExtractionSelectionChanged(object sender, EventArgs e)
        {
            if (radWizard1.SelectedPage == wizardPage3)
                radWizard1.NextButton.Enabled = ValidatePage();
        }

        private bool ValidateFillingInvoicePage()
        {
            this.selectedLines.Clear();
            foreach (GridViewRowInfo row in this.invoiceLinesRadGridView.Rows)
            {
                Data.InvoiceLine line = row.DataBoundItem as Data.InvoiceLine;
                if (line == null)
                    continue;
                if (row.Cells["IsSelected"].Value == null || !(bool)row.Cells["IsSelected"].Value)
                    continue;
                selectedLines.Add(line);
            }
            return selectedLines.Count == 1 && selectedLines[0].Volume > 0 && selectedLines[0].VolumeNormalized > 0 &&
                selectedLines[0].FuelDensity > 500 && selectedLines[0].FuelDensity < 900 && selectedLines[0].Temperature < 60;
        }

        private bool ValidatePage()
        {
            if (this.radWizard1.SelectedPage == this.wizardPage1)
                return true;
            else if (this.radWizard1.SelectedPage == this.wizardPage2)
            {
                return this.ValidateFillingInvoicePage();
            }
            else if (this.radWizard1.SelectedPage == this.wizardPage3)
            {
                Guid traderId, vehicleId, invoiceTypeId;
                return extractionDocument.TryGetSelection(out traderId, out vehicleId, out invoiceTypeId);
            }
            if (this.radWizard1.SelectedPage == this.wizardPage4)
                return SelectedTanks().Length > 0;
            return true;
        }

        private Guid SelectedFuelId()
        {
            if (fillMode == FillModeEnum.Filling)
                return selectedLines[0].FuelTypeId;
            if (extractionFuel.SelectedIndex < 0)
                return Guid.Empty;
            var fuel = (KeyValuePair<Guid, string>)extractionFuel.SelectedItem;
            return fuel.Key;
        }

        private void LoadTankChoices()
        {
            bool extraction = fillMode == FillModeEnum.Draining;
            fuelFilter.Visible = extraction;
            if (extraction)
            {
                var fuelIds = new HashSet<Guid>();
                extractionFuel.Items.Clear();
                foreach (var tank in Tanks)
                {
                    if (tank.FuelTypeId == Guid.Empty || !fuelIds.Add(tank.FuelTypeId))
                        continue;
                    var fuel = new KeyValuePair<Guid, string>(tank.FuelTypeId, tank.FuelTypeDescription);
                    extractionFuel.Items.Add(fuel);
                }
                if (extractionFuel.Items.Count == 1)
                    extractionFuel.SelectedIndex = 0;
            }
            ShowMatchingTanks();
        }

        private void ExtractionFuelChanged(object sender, EventArgs e)
        {
            ShowMatchingTanks();
        }

        private void ShowMatchingTanks()
        {
            Guid fuelId = SelectedFuelId();
            while (tankChoices.Choices.Count > 0)
                tankChoices.Choices[0].Dispose();
            foreach (VirtualDevices.VirtualTank tank in Tanks)
            {
                if (fuelId == Guid.Empty || tank.FuelTypeId != fuelId)
                    continue;
                UI.Controls.TankControlSmall tc = new Controls.TankControlSmall();
                tc.Tank = tank;
                tc.SelectionChanged += TankSelectionChanged;
                this.tankChoices.Choices.Add(tc);
            }
            tankChoices.AutoScrollPosition = Point.Empty;
            tankChoices.PerformLayout();
            UpdateSelectionSummary();
        }

        private void TankSelectionChanged(object sender, EventArgs e)
        {
            UpdateSelectionSummary();
        }

        private void UpdateSelectionSummary()
        {
            int count = 0;
            decimal available = 0m;
            foreach (Controls.TankControlSmall card in tankChoices.Choices)
            {
                if (!card.SelectedForOperation)
                    continue;
                count++;
                available += card.DisplayedAvailableVolume;
            }
            selectionCount.Text = string.Format("Επιλεγμένες δεξαμενές   {0} / {1}", count, tankChoices.Choices.Count);
            selectionSpace.Text = string.Format(UI.Controls.TankControlSmall.Greek, "Συνολικός διαθέσιμος χώρος   {0:N2} L", available);
            radWizard1.NextButton.Enabled = count > 0;
        }

        private void radWizard1_SelectedPageChanged(object sender, SelectedPageChangedEventArgs e)
        {
            if (extractionDocument != null && e.SelectedPage != wizardPage3 && AcceptButton == extractionDocument.NextButton)
            {
                AcceptButton = null;
                CancelButton = null;
                extractionDocument.Hide();
                radWizard1.Show();
            }
            bool returningFromConfirmation = confirmation.Visible;
            if (e.SelectedPage != wizardCompletionPage1 && returningFromConfirmation)
            {
                confirmation.Hide();
                radWizard1.Show();
            }
            if (e.SelectedPage == this.wizardPage2)
            {
                this.radDateTimePicker1.Value = DateTime.Today;
                this.radDateTimePicker2.Value = DateTime.Today.AddDays(1);
                this.LoadInvoices();
            }
            else if (e.SelectedPage == this.wizardPage3)
            {
                extractionDocument.Open();
                extractionDocument.Show();
                extractionDocument.BringToFront();
                radWizard1.Hide();
                AcceptButton = extractionDocument.NextButton;
                CancelButton = extractionDocument.CancelButton;
                extractionDocument.FocusSelection();
            }
            else if (e.SelectedPage == this.wizardPage4)
            {
                if (returningFromConfirmation)
                {
                    RefreshAvailability(this, EventArgs.Empty);
                }
                else
                {
                    LoadTankChoices();
                }
            }
            if (e.SelectedPage == this.wizardCompletionPage1)
            {
                var tanks = SelectedTanks();
                Data.InvoiceLine line = fillMode == FillModeEnum.Filling ? selectedLines.Single() : null;
                confirmation.ShowSelection(line, tanks);
                confirmation.Show();
                confirmation.BringToFront();
                radWizard1.Hide();
                confirmation.BackButton.Focus();
            }
            this.radWizard1.NextButton.Enabled = this.ValidatePage();
        }

        private void radButton1_Click(object sender, EventArgs e)
        {
            this.LoadInvoices();
        }

        private void NewInvoiceButton_Click(object sender, EventArgs e)
        {
            const int deliveryType = (int)Common.Enumerators.DeliveryTypeEnum.Delivery;
            var allowedTypes = this.database.InvoiceTypes.Where(t => t.TransactionType == 1 && t.DeliveryType == deliveryType).Select(t => t.InvoiceTypeId).ToArray();
            using (var editor = InvoiceEditorFormFactory.SelectForNewInvoice(this, allowedTypes))
            {
                if (editor == null)
                    return;
                editor.ShowDialog(this);
                Guid invoiceId = editor.EditedInvoiceId;
                var savedDate = this.database.Invoices.Where(i => i.InvoiceId == invoiceId && i.Number > 0 && i.InvoiceType.TransactionType == 1 && i.InvoiceType.DeliveryType == deliveryType).Select(i => (DateTime?)i.TransactionDate).SingleOrDefault();
                if (!savedDate.HasValue)
                    return;
                if (savedDate.Value < this.radDateTimePicker1.Value)
                    this.radDateTimePicker1.Value = savedDate.Value.Date;
                if (savedDate.Value > this.radDateTimePicker2.Value)
                    this.radDateTimePicker2.Value = savedDate.Value.Date.AddDays(1);
                this.LoadInvoices();
                foreach (GridViewRowInfo row in this.invoiceRadGridView.Rows)
                {
                    var invoice = row.DataBoundItem as Data.Invoice;
                    if (invoice != null && invoice.InvoiceId == invoiceId)
                    {
                        this.invoiceRadGridView.CurrentRow = row;
                        break;
                    }
                }
                this.radWizard1.NextButton.Enabled = this.ValidatePage();
            }
        }

        private static RadioButton CreateOperationChoice(string caption, Image icon)
        {
            var choice = new RadioButton();
            choice.Appearance = Appearance.Button;
            choice.FlatStyle = FlatStyle.Flat;
            choice.FlatAppearance.BorderColor = Color.SteelBlue;
            choice.FlatAppearance.CheckedBackColor = Color.FromArgb(221, 240, 250);
            choice.BackColor = Color.White;
            choice.Text = caption;
            choice.Image = icon;
            choice.TextAlign = ContentAlignment.MiddleCenter;
            choice.ImageAlign = ContentAlignment.MiddleCenter;
            choice.TextImageRelation = TextImageRelation.ImageAboveText;
            choice.Cursor = Cursors.Hand;
            return choice;
        }

        private void DeliveryChoiceChanged(object sender, EventArgs e)
        {
            var deliveryChoice = (RadioButton)sender;
            fillMode = deliveryChoice.Checked ? FillModeEnum.Filling : FillModeEnum.Draining;
        }

        private bool ValidateTankSelection(VirtualDevices.VirtualTank[] tanks)
        {
            decimal available = 0m;
            Guid fuelId = SelectedFuelId();
            foreach (var tank in tanks)
            {
                if (!tank.CanStartWizardOperation || tank.FuelTypeId != fuelId)
                {
                    string message = string.Format("Η δεξαμενή {0} δεν είναι πλέον διαθέσιμη. Ελέγξτε την επιλογή σας.", tank.TankNumber);
                    MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                if (fillMode == FillModeEnum.Filling)
                    available += tank.AvailableDeliveryVolume;
            }
            if (tanks.Length == 0)
                return false;
            if (fillMode == FillModeEnum.Filling && selectedLines[0].Volume > available)
            {
                decimal required = selectedLines[0].Volume;
                string message = string.Format("Όγκος παραστατικού: {0:N2} L\nΔιαθέσιμος χώρος: {1:N2} L\nΑπαιτούνται επιπλέον {2:N2} L. Ελέγξτε τις επιλεγμένες δεξαμενές.", required, available, required - available);
                MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        private void radWizard1_Next(object sender, WizardCancelEventArgs e)
        {
            if (radWizard1.SelectedPage == wizardPage4)
            {
                var tanks = SelectedTanks();
                e.Cancel = !ValidateTankSelection(tanks);
                return;
            }
            if (!ValidatePage())
            {
                e.Cancel = true;
                return;
            }
            if (this.radWizard1.SelectedPage == wizardPage1)
            {
                e.Cancel = true;
                if (this.fillMode == FillModeEnum.Filling)
                    this.radWizard1.SelectedPage = this.wizardPage2;
                else
                    this.radWizard1.SelectedPage = this.wizardPage3;
            }
            else if (this.radWizard1.SelectedPage == wizardPage2)
            {
                e.Cancel = true;
                this.radWizard1.SelectedPage = this.wizardPage4;
            }
            else if (this.radWizard1.SelectedPage == wizardPage3)
            {
                e.Cancel = true;
                this.radWizard1.SelectedPage = this.wizardPage4;
            }
        }

        private void radWizard1_Previous(object sender, WizardCancelEventArgs e)
        {
            if (this.radWizard1.SelectedPage == wizardPage4)
            {
                e.Cancel = true;
                this.radWizard1.SelectedPage = fillMode == FillModeEnum.Filling ? wizardPage2 : wizardPage3;
                return;
            }
            if (this.radWizard1.SelectedPage == wizardPage3)
            {
                e.Cancel = true;
                this.radWizard1.SelectedPage = this.wizardPage1;
            }
            else if (this.radWizard1.SelectedPage == wizardPage2)
            {
                e.Cancel = true;
                this.radWizard1.SelectedPage = this.wizardPage1;
            }
        }

        private void invoiceLinesRadGridView_CellValueChanged(object sender, GridViewCellEventArgs e)
        {
            if (e.Column.Name == "IsSelected")
            {
                this.radWizard1.NextButton.Enabled = this.ValidatePage();
            }
        }
    }
}
