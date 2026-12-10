namespace ASFuelControl.Windows.UI.Forms
{
    partial class DeliveryForm
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
                database.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            this.components = new System.ComponentModel.Container();
            System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(DeliveryForm));
            Telerik.WinControls.UI.GridViewCheckBoxColumn gridViewCheckBoxColumn6 = new Telerik.WinControls.UI.GridViewCheckBoxColumn();
            Telerik.WinControls.UI.GridViewTextBoxColumn gridViewTextBoxColumn8 = new Telerik.WinControls.UI.GridViewTextBoxColumn();
            Telerik.WinControls.UI.GridViewDecimalColumn gridViewDecimalColumn7 = new Telerik.WinControls.UI.GridViewDecimalColumn();
            Telerik.WinControls.UI.GridViewDecimalColumn gridViewDecimalColumn8 = new Telerik.WinControls.UI.GridViewDecimalColumn();
            Telerik.WinControls.UI.GridViewTextBoxColumn gridViewTextBoxColumn9 = new Telerik.WinControls.UI.GridViewTextBoxColumn();
            Telerik.WinControls.UI.GridViewTextBoxColumn gridViewTextBoxColumn10 = new Telerik.WinControls.UI.GridViewTextBoxColumn();
            Telerik.WinControls.UI.GridViewDecimalColumn gridViewDecimalColumn9 = new Telerik.WinControls.UI.GridViewDecimalColumn();
            Telerik.WinControls.UI.GridViewDecimalColumn gridViewDecimalColumn10 = new Telerik.WinControls.UI.GridViewDecimalColumn();
            Telerik.WinControls.UI.GridViewDecimalColumn gridViewDecimalColumn11 = new Telerik.WinControls.UI.GridViewDecimalColumn();
            this.radWizard1 = new Telerik.WinControls.UI.RadWizard();
            this.wizardCompletionPage1 = new Telerik.WinControls.UI.WizardCompletionPage();
            this.panel3 = new System.Windows.Forms.Panel();
            this.panel1 = new System.Windows.Forms.Panel();
            this.panel2 = new System.Windows.Forms.Panel();
            this.operationChoices = new Controls.BalancedChoicePanel();
            this.panel4 = new System.Windows.Forms.Panel();
            this.invoiceLinesRadGridView = new Telerik.WinControls.UI.RadGridView();
            this.invoiceLinesBindingSource = new System.Windows.Forms.BindingSource(this.components);
            this.invoiceBindingSource = new System.Windows.Forms.BindingSource(this.components);
            this.invoiceRadGridView = new Telerik.WinControls.UI.RadGridView();
            this.panel9 = new System.Windows.Forms.Panel();
            this.newInvoiceButton = new Telerik.WinControls.UI.RadButton();
            this.radButton1 = new Telerik.WinControls.UI.RadButton();
            this.radLabel2 = new Telerik.WinControls.UI.RadLabel();
            this.radDateTimePicker2 = new Telerik.WinControls.UI.RadDateTimePicker();
            this.radLabel1 = new Telerik.WinControls.UI.RadLabel();
            this.radDateTimePicker1 = new Telerik.WinControls.UI.RadDateTimePicker();
            this.panel10 = new System.Windows.Forms.Panel();
            this.panel12 = new System.Windows.Forms.Panel();
            this.wizardWelcomePage1 = new Telerik.WinControls.UI.WizardWelcomePage();
            this.wizardPage1 = new Telerik.WinControls.UI.WizardPage();
            this.wizardPage2 = new Telerik.WinControls.UI.WizardPage();
            this.wizardPage3 = new Telerik.WinControls.UI.WizardPage();
            this.wizardPage4 = new Telerik.WinControls.UI.WizardPage();
            this.tankChoices = new Controls.BalancedChoicePanel();
            this.fuelFilter = new System.Windows.Forms.FlowLayoutPanel();
            this.fuelFilterLabel = new System.Windows.Forms.Label();
            this.extractionFuel = new System.Windows.Forms.ComboBox();
            this.tankFooter = new System.Windows.Forms.TableLayoutPanel();
            this.selectionCount = new System.Windows.Forms.Label();
            this.selectionSpace = new System.Windows.Forms.Label();
            ((System.ComponentModel.ISupportInitialize)(this.radWizard1)).BeginInit();
            this.radWizard1.SuspendLayout();
            this.panel2.SuspendLayout();
            this.panel4.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.invoiceLinesRadGridView)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.invoiceLinesRadGridView.MasterTemplate)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.invoiceLinesBindingSource)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.invoiceBindingSource)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.invoiceRadGridView)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.invoiceRadGridView.MasterTemplate)).BeginInit();
            this.panel9.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.newInvoiceButton)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.radButton1)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.radLabel2)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.radDateTimePicker2)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.radLabel1)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.radDateTimePicker1)).BeginInit();
            this.panel10.SuspendLayout();
            this.panel12.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this)).BeginInit();
            this.SuspendLayout();
            // 
            // radWizard1
            // 
            this.radWizard1.CompletionPage = this.wizardCompletionPage1;
            this.radWizard1.Controls.Add(this.panel1);
            this.radWizard1.Controls.Add(this.panel2);
            this.radWizard1.Controls.Add(this.panel3);
            this.radWizard1.Controls.Add(this.panel4);
            this.radWizard1.Controls.Add(this.panel10);
            this.radWizard1.Controls.Add(this.panel12);
            this.radWizard1.Dock = System.Windows.Forms.DockStyle.Fill;
            this.radWizard1.Location = new System.Drawing.Point(0, 0);
            this.radWizard1.Name = "radWizard1";
            this.radWizard1.PageHeaderIcon = ((System.Drawing.Image)(resources.GetObject("radWizard1.PageHeaderIcon")));
            this.radWizard1.Pages.Add(this.wizardWelcomePage1);
            this.radWizard1.Pages.Add(this.wizardPage1);
            this.radWizard1.Pages.Add(this.wizardPage2);
            this.radWizard1.Pages.Add(this.wizardPage3);
            this.radWizard1.Pages.Add(this.wizardPage4);
            this.radWizard1.Pages.Add(this.wizardCompletionPage1);
            this.radWizard1.Size = new System.Drawing.Size(968, 608);
            this.radWizard1.TabIndex = 0;
            this.radWizard1.Text = "radWizard1";
            this.radWizard1.WelcomePage = this.wizardWelcomePage1;
            this.radWizard1.Next += new Telerik.WinControls.UI.WizardCancelEventHandler(this.radWizard1_Next);
            this.radWizard1.Previous += new Telerik.WinControls.UI.WizardCancelEventHandler(this.radWizard1_Previous);
            this.radWizard1.SelectedPageChanged += new Telerik.WinControls.UI.SelectedPageChangedEventHandler(this.radWizard1_SelectedPageChanged);
            // 
            // wizardCompletionPage1
            // 
            this.wizardCompletionPage1.ContentArea = this.panel3;
            this.wizardCompletionPage1.Header = "Page header";
            this.wizardCompletionPage1.Name = "wizardCompletionPage1";
            this.wizardCompletionPage1.Title = "Page title";
            this.wizardCompletionPage1.Visibility = Telerik.WinControls.ElementVisibility.Visible;
            // 
            // panel3
            // 
            this.panel3.BackColor = System.Drawing.Color.White;
            this.panel3.Location = new System.Drawing.Point(150, 56);
            this.panel3.Name = "panel3";
            this.panel3.Size = new System.Drawing.Size(818, 504);
            this.panel3.TabIndex = 2;
            // 
            // panel1
            // 
            this.panel1.BackColor = System.Drawing.Color.White;
            this.panel1.Location = new System.Drawing.Point(150, 56);
            this.panel1.Name = "panel1";
            this.panel1.Size = new System.Drawing.Size(818, 504);
            this.panel1.TabIndex = 0;
            // 
            // panel2
            // 
            this.panel2.BackColor = System.Drawing.Color.White;
            this.panel2.Controls.Add(this.operationChoices);
            this.panel2.Location = new System.Drawing.Point(0, 81);
            this.panel2.Name = "panel2";
            this.panel2.Size = new System.Drawing.Size(968, 479);
            this.panel2.TabIndex = 1;
            // 
            // panel4
            // 
            this.panel4.BackColor = System.Drawing.Color.White;
            this.panel4.Controls.Add(this.invoiceLinesRadGridView);
            this.panel4.Controls.Add(this.invoiceRadGridView);
            this.panel4.Controls.Add(this.panel9);
            this.panel4.Location = new System.Drawing.Point(0, 81);
            this.panel4.Name = "panel4";
            this.panel4.Size = new System.Drawing.Size(968, 479);
            this.panel4.TabIndex = 3;
            // 
            // invoiceLinesRadGridView
            // 
            this.invoiceLinesRadGridView.Location = new System.Drawing.Point(585, 47);
            // 
            // invoiceLinesRadGridView
            // 
            this.invoiceLinesRadGridView.MasterTemplate.AllowAddNewRow = false;
            this.invoiceLinesRadGridView.MasterTemplate.AllowDeleteRow = false;
            this.invoiceLinesRadGridView.MasterTemplate.AutoGenerateColumns = false;
            gridViewCheckBoxColumn6.HeaderText = "";
            gridViewCheckBoxColumn6.Name = "IsSelected";
            gridViewCheckBoxColumn6.Width = 25;
            gridViewTextBoxColumn8.FieldName = "FuelType.Name";
            gridViewTextBoxColumn8.HeaderText = "Καύσιμο";
            gridViewTextBoxColumn8.IsAutoGenerated = true;
            gridViewTextBoxColumn8.Name = "FuelType";
            gridViewTextBoxColumn8.ReadOnly = true;
            gridViewTextBoxColumn8.Width = 150;
            gridViewDecimalColumn7.FieldName = "Volume";
            gridViewDecimalColumn7.FormatString = "{0:N2}";
            gridViewDecimalColumn7.HeaderText = "Όγκος";
            gridViewDecimalColumn7.IsAutoGenerated = true;
            gridViewDecimalColumn7.Name = "Volume";
            gridViewDecimalColumn7.ReadOnly = true;
            gridViewDecimalColumn7.Width = 80;
            gridViewDecimalColumn8.FieldName = "VolumeNormalized";
            gridViewDecimalColumn8.FormatString = "{0:N2}";
            gridViewDecimalColumn8.HeaderText = "Όγκος 15οC";
            gridViewDecimalColumn8.IsAutoGenerated = true;
            gridViewDecimalColumn8.Name = "VolumeNormalized";
            gridViewDecimalColumn8.ReadOnly = true;
            gridViewDecimalColumn8.Width = 80;
            this.invoiceLinesRadGridView.MasterTemplate.Columns.AddRange(new Telerik.WinControls.UI.GridViewDataColumn[] {
            gridViewCheckBoxColumn6,
            gridViewTextBoxColumn8,
            gridViewDecimalColumn7,
            gridViewDecimalColumn8});
            this.invoiceLinesRadGridView.MasterTemplate.DataSource = this.invoiceLinesBindingSource;
            this.invoiceLinesRadGridView.Name = "invoiceLinesRadGridView";
            this.invoiceLinesRadGridView.ShowGroupPanel = false;
            this.invoiceLinesRadGridView.Size = new System.Drawing.Size(371, 220);
            this.invoiceLinesRadGridView.TabIndex = 3;
            this.invoiceLinesRadGridView.Text = "radGridView1";
            this.invoiceLinesRadGridView.CellValueChanged += new Telerik.WinControls.UI.GridViewCellEventHandler(this.invoiceLinesRadGridView_CellValueChanged);
            // 
            // invoiceLinesBindingSource
            // 
            this.invoiceLinesBindingSource.DataMember = "OpenInvoiceLines";
            this.invoiceLinesBindingSource.DataSource = this.invoiceBindingSource;
            // 
            // invoiceBindingSource
            // 
            this.invoiceBindingSource.DataSource = typeof(ASFuelControl.Data.Invoice);
            // 
            // invoiceRadGridView
            // 
            this.invoiceRadGridView.Dock = System.Windows.Forms.DockStyle.Left;
            this.invoiceRadGridView.Location = new System.Drawing.Point(0, 47);
            // 
            // invoiceRadGridView
            // 
            this.invoiceRadGridView.MasterTemplate.AllowAddNewRow = false;
            this.invoiceRadGridView.MasterTemplate.AllowDeleteRow = false;
            this.invoiceRadGridView.MasterTemplate.AllowEditRow = false;
            this.invoiceRadGridView.MasterTemplate.AutoGenerateColumns = false;
            gridViewTextBoxColumn9.FieldName = "Description";
            gridViewTextBoxColumn9.HeaderText = "Περιγραφή";
            gridViewTextBoxColumn9.IsAutoGenerated = true;
            gridViewTextBoxColumn9.Name = "Description";
            gridViewTextBoxColumn9.ReadOnly = true;
            gridViewTextBoxColumn9.Width = 180;
            gridViewTextBoxColumn10.FieldName = "TraderDescription";
            gridViewTextBoxColumn10.HeaderText = "Συναλλασσόμενος";
            gridViewTextBoxColumn10.IsAutoGenerated = true;
            gridViewTextBoxColumn10.Name = "TraderDescription";
            gridViewTextBoxColumn10.ReadOnly = true;
            gridViewTextBoxColumn10.Width = 120;
            gridViewDecimalColumn9.DataType = typeof(System.Nullable<decimal>);
            gridViewDecimalColumn9.FieldName = "NettoAmount";
            gridViewDecimalColumn9.FormatString = "{0:N2}";
            gridViewDecimalColumn9.HeaderText = "Ποσό";
            gridViewDecimalColumn9.IsAutoGenerated = true;
            gridViewDecimalColumn9.Name = "NettoAmount";
            gridViewDecimalColumn9.Width = 80;
            gridViewDecimalColumn10.DataType = typeof(System.Nullable<decimal>);
            gridViewDecimalColumn10.FieldName = "VatAmount";
            gridViewDecimalColumn10.FormatString = "{0:N2}";
            gridViewDecimalColumn10.HeaderText = "Φ.Π.Α.";
            gridViewDecimalColumn10.IsAutoGenerated = true;
            gridViewDecimalColumn10.Name = "VatAmount";
            gridViewDecimalColumn10.Width = 80;
            gridViewDecimalColumn11.DataType = typeof(System.Nullable<decimal>);
            gridViewDecimalColumn11.FieldName = "TotalAmount";
            gridViewDecimalColumn11.FormatString = "{0:N2}";
            gridViewDecimalColumn11.HeaderText = "Συν. Ποσό";
            gridViewDecimalColumn11.IsAutoGenerated = true;
            gridViewDecimalColumn11.Name = "TotalAmount";
            gridViewDecimalColumn11.Width = 80;
            this.invoiceRadGridView.MasterTemplate.Columns.AddRange(new Telerik.WinControls.UI.GridViewDataColumn[] {
            gridViewTextBoxColumn9,
            gridViewTextBoxColumn10,
            gridViewDecimalColumn9,
            gridViewDecimalColumn10,
            gridViewDecimalColumn11});
            this.invoiceRadGridView.MasterTemplate.DataSource = this.invoiceBindingSource;
            this.invoiceRadGridView.Name = "invoiceRadGridView";
            this.invoiceRadGridView.ShowGroupPanel = false;
            this.invoiceRadGridView.Size = new System.Drawing.Size(579, 432);
            this.invoiceRadGridView.TabIndex = 3;
            this.invoiceRadGridView.Text = "radGridView1";
            // 
            // panel9
            // 
            this.panel9.Controls.Add(this.radButton1);
            this.panel9.Controls.Add(this.newInvoiceButton);
            this.panel9.Controls.Add(this.radLabel2);
            this.panel9.Controls.Add(this.radDateTimePicker2);
            this.panel9.Controls.Add(this.radLabel1);
            this.panel9.Controls.Add(this.radDateTimePicker1);
            this.panel9.Dock = System.Windows.Forms.DockStyle.Top;
            this.panel9.Location = new System.Drawing.Point(0, 0);
            this.panel9.Name = "panel9";
            this.panel9.Size = new System.Drawing.Size(968, 47);
            this.panel9.TabIndex = 3;
            //
            // newInvoiceButton
            //
            this.newInvoiceButton.Location = new System.Drawing.Point(365, 5);
            this.newInvoiceButton.Name = "newInvoiceButton";
            this.newInvoiceButton.Size = new System.Drawing.Size(164, 34);
            this.newInvoiceButton.TabIndex = 4;
            this.newInvoiceButton.Text = "Νέο παραστατικό";
            this.newInvoiceButton.Click += new System.EventHandler(this.NewInvoiceButton_Click);
            // 
            // radButton1
            // 
            this.radButton1.Image = global::ASFuelControl.Windows.Properties.Resources.Search;
            this.radButton1.Location = new System.Drawing.Point(315, 5);
            this.radButton1.Name = "radButton1";
            this.radButton1.Size = new System.Drawing.Size(37, 34);
            this.radButton1.TabIndex = 3;
            this.radButton1.Click += new System.EventHandler(this.radButton1_Click);
            // 
            // radLabel2
            // 
            this.radLabel2.Location = new System.Drawing.Point(173, 13);
            this.radLabel2.Name = "radLabel2";
            this.radLabel2.Size = new System.Drawing.Size(26, 18);
            this.radLabel2.TabIndex = 3;
            this.radLabel2.Text = "Εώς";
            // 
            // radDateTimePicker2
            // 
            this.radDateTimePicker2.CustomFormat = "dd/MM/yyyy";
            this.radDateTimePicker2.Format = System.Windows.Forms.DateTimePickerFormat.Custom;
            this.radDateTimePicker2.Location = new System.Drawing.Point(211, 12);
            this.radDateTimePicker2.Name = "radDateTimePicker2";
            this.radDateTimePicker2.Size = new System.Drawing.Size(95, 20);
            this.radDateTimePicker2.TabIndex = 2;
            this.radDateTimePicker2.TabStop = false;
            this.radDateTimePicker2.Text = "07/10/2014";
            this.radDateTimePicker2.Value = new System.DateTime(2014, 10, 7, 18, 34, 30, 304);
            // 
            // radLabel1
            // 
            this.radLabel1.Location = new System.Drawing.Point(13, 13);
            this.radLabel1.Name = "radLabel1";
            this.radLabel1.Size = new System.Drawing.Size(27, 18);
            this.radLabel1.TabIndex = 1;
            this.radLabel1.Text = "Από";
            // 
            // radDateTimePicker1
            // 
            this.radDateTimePicker1.CustomFormat = "dd/MM/yyyy";
            this.radDateTimePicker1.Format = System.Windows.Forms.DateTimePickerFormat.Custom;
            this.radDateTimePicker1.Location = new System.Drawing.Point(51, 12);
            this.radDateTimePicker1.Name = "radDateTimePicker1";
            this.radDateTimePicker1.Size = new System.Drawing.Size(95, 20);
            this.radDateTimePicker1.TabIndex = 0;
            this.radDateTimePicker1.TabStop = false;
            this.radDateTimePicker1.Text = "07/10/2014";
            this.radDateTimePicker1.Value = new System.DateTime(2014, 10, 7, 18, 34, 30, 304);
            // 
            // panel10
            // 
            this.panel10.BackColor = System.Drawing.Color.White;
            this.panel10.Location = new System.Drawing.Point(0, 81);
            this.panel10.Name = "panel10";
            this.panel10.Size = new System.Drawing.Size(968, 479);
            this.panel10.TabIndex = 4;
            // 
            // panel12
            // 
            this.panel12.BackColor = System.Drawing.Color.White;
            this.panel12.Controls.Add(this.tankChoices);
            this.panel12.Controls.Add(this.fuelFilter);
            this.panel12.Controls.Add(this.tankFooter);
            this.panel12.Location = new System.Drawing.Point(0, 81);
            this.panel12.Name = "panel12";
            this.panel12.Size = new System.Drawing.Size(968, 479);
            this.panel12.TabIndex = 5;
            // 
            // wizardWelcomePage1
            // 
            this.wizardWelcomePage1.ContentArea = this.panel1;
            this.wizardWelcomePage1.Header = "Page header";
            this.wizardWelcomePage1.Name = "wizardWelcomePage1";
            this.wizardWelcomePage1.Title = "Οδηγός Παραλαβής / Εξαγωγής Καυσίμου";
            this.wizardWelcomePage1.Visibility = Telerik.WinControls.ElementVisibility.Visible;
            // 
            // wizardPage1
            // 
            this.wizardPage1.ContentArea = this.panel2;
            this.wizardPage1.Header = "Επιλέξτε τον τύπο κίνησης (Παραλαβή ή Εξαγωγή καυσίμου)";
            this.wizardPage1.Name = "wizardPage1";
            this.wizardPage1.Title = "Επιλογή Τύπου Κίνησης";
            this.wizardPage1.Visibility = Telerik.WinControls.ElementVisibility.Visible;
            // 
            // wizardPage2
            // 
            this.wizardPage2.ContentArea = this.panel4;
            this.wizardPage2.Header = "Επιλέξτε το παραραστατικό παραλαβής";
            this.wizardPage2.Name = "wizardPage2";
            this.wizardPage2.Title = "Επιλογή Παραστατικού Παραλαβής";
            this.wizardPage2.Visibility = Telerik.WinControls.ElementVisibility.Visible;
            // 
            // wizardPage3
            // 
            this.wizardPage3.ContentArea = this.panel10;
            this.wizardPage3.Header = "Επιλέξτε συναλλασσόμενο, όχημα και τύπο παραστατικού.";
            this.wizardPage3.Name = "wizardPage3";
            this.wizardPage3.Title = "Στοιχεία παραστατικού εξαγωγής";
            this.wizardPage3.Visibility = Telerik.WinControls.ElementVisibility.Visible;
            // 
            // wizardPage4
            // 
            this.wizardPage4.ContentArea = this.panel12;
            this.wizardPage4.Header = "Επιλέξτε τις Δεξαμενές";
            this.wizardPage4.Name = "wizardPage4";
            this.wizardPage4.Title = "Επιλογή Δεξαμενών";
            this.wizardPage4.Visibility = Telerik.WinControls.ElementVisibility.Visible;
            // 
            // tankChoices
            //
            this.tankChoices.Dock = System.Windows.Forms.DockStyle.Fill;
            this.tankChoices.CardSizeInTextLines = new System.Drawing.Size(19, 14);
            this.tankChoices.Location = new System.Drawing.Point(0, 0);
            this.tankChoices.Name = "tankChoices";
            this.tankChoices.Size = new System.Drawing.Size(968, 479);
            this.tankChoices.TabIndex = 0;
            this.fuelFilter.Dock = System.Windows.Forms.DockStyle.Top;
            this.fuelFilter.AutoSize = true;
            this.fuelFilter.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
            this.fuelFilter.Padding = new System.Windows.Forms.Padding(12, 4, 12, 4);
            this.fuelFilterLabel.Text = "Επιλέξτε καύσιμο";
            this.fuelFilterLabel.Anchor = System.Windows.Forms.AnchorStyles.Left;
            this.fuelFilterLabel.AutoSize = true;
            this.extractionFuel.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            this.extractionFuel.DisplayMember = "Value";
            this.extractionFuel.AccessibleName = this.fuelFilterLabel.Text;
            this.extractionFuel.Width = 210;
            this.extractionFuel.Sorted = true;
            this.extractionFuel.SelectionChangeCommitted += this.ExtractionFuelChanged;
            this.fuelFilter.Controls.Add(this.fuelFilterLabel);
            this.fuelFilter.Controls.Add(this.extractionFuel);
            this.fuelFilter.Visible = false;
            this.tankFooter.AutoSize = true;
            this.tankFooter.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
            this.tankFooter.Dock = System.Windows.Forms.DockStyle.Bottom;
            this.tankFooter.BackColor = System.Drawing.Color.FromArgb(244, 248, 250);
            this.tankFooter.Padding = new System.Windows.Forms.Padding(12, 8, 12, 8);
            this.tankFooter.ColumnCount = 2;
            this.tankFooter.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 42));
            this.tankFooter.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 58));
            this.selectionCount.AutoSize = true;
            this.selectionCount.Anchor = System.Windows.Forms.AnchorStyles.Left;
            this.selectionSpace.AutoSize = true;
            this.selectionSpace.Anchor = System.Windows.Forms.AnchorStyles.Right;
            this.selectionSpace.TextAlign = System.Drawing.ContentAlignment.MiddleRight;
            this.tankFooter.Controls.Add(this.selectionCount, 0, 0);
            this.tankFooter.Controls.Add(this.selectionSpace, 1, 0);
            // 
            // DeliveryForm
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 13F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.ClientSize = new System.Drawing.Size(968, 608);
            this.Controls.Add(this.radWizard1);
            this.Name = "DeliveryForm";
            this.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
            // 
            // 
            // 
            this.RootElement.ApplyShapeToControl = true;
            this.Text = "Οδηγός Παραλαβής / Εξαγωγής Καυσίμου";
            ((System.ComponentModel.ISupportInitialize)(this.radWizard1)).EndInit();
            this.radWizard1.ResumeLayout(false);
            this.panel2.ResumeLayout(false);
            this.panel4.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)(this.invoiceLinesRadGridView.MasterTemplate)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.invoiceLinesRadGridView)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.invoiceLinesBindingSource)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.invoiceBindingSource)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.invoiceRadGridView.MasterTemplate)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.invoiceRadGridView)).EndInit();
            this.panel9.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)(this.newInvoiceButton)).EndInit();
            this.panel9.PerformLayout();
            ((System.ComponentModel.ISupportInitialize)(this.radButton1)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.radLabel2)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.radDateTimePicker2)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.radLabel1)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.radDateTimePicker1)).EndInit();
            this.panel10.ResumeLayout(false);
            this.panel12.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)(this)).EndInit();
            this.ResumeLayout(false);

        }

        #endregion

        private Telerik.WinControls.UI.RadWizard radWizard1;
        private Telerik.WinControls.UI.WizardCompletionPage wizardCompletionPage1;
        private System.Windows.Forms.Panel panel3;
        private System.Windows.Forms.Panel panel1;
        private System.Windows.Forms.Panel panel2;
        private Controls.BalancedChoicePanel operationChoices;
        private System.Windows.Forms.Panel panel4;
        private Telerik.WinControls.UI.WizardWelcomePage wizardWelcomePage1;
        private Telerik.WinControls.UI.WizardPage wizardPage1;
        private Telerik.WinControls.UI.WizardPage wizardPage2;
        private Telerik.WinControls.UI.RadGridView invoiceRadGridView;
        private System.Windows.Forms.BindingSource invoiceBindingSource;
        private System.Windows.Forms.Panel panel9;
        private Telerik.WinControls.UI.RadButton newInvoiceButton;
        private Telerik.WinControls.UI.RadButton radButton1;
        private Telerik.WinControls.UI.RadLabel radLabel2;
        private Telerik.WinControls.UI.RadDateTimePicker radDateTimePicker2;
        private Telerik.WinControls.UI.RadLabel radLabel1;
        private Telerik.WinControls.UI.RadDateTimePicker radDateTimePicker1;
        private Telerik.WinControls.UI.RadGridView invoiceLinesRadGridView;
        private System.Windows.Forms.BindingSource invoiceLinesBindingSource;
        private System.Windows.Forms.Panel panel10;
        private Telerik.WinControls.UI.WizardPage wizardPage3;
        private System.Windows.Forms.Panel panel12;
        private Telerik.WinControls.UI.WizardPage wizardPage4;
        private Controls.BalancedChoicePanel tankChoices;
        private System.Windows.Forms.FlowLayoutPanel fuelFilter;
        private System.Windows.Forms.Label fuelFilterLabel;
        private System.Windows.Forms.ComboBox extractionFuel;
        private System.Windows.Forms.TableLayoutPanel tankFooter;
        private System.Windows.Forms.Label selectionCount;
        private System.Windows.Forms.Label selectionSpace;
    }
}
