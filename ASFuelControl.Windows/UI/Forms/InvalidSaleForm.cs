using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Telerik.WinControls.UI;
using Telerik.OpenAccess;

namespace ASFuelControl.Windows.UI.Forms
{
    public partial class InvalidSaleForm : RadForm
    {
        private Data.DatabaseModel database = new Data.DatabaseModel(Properties.Settings.Default.DBConnection);
        private List<Data.SalesTransaction> sales = new List<Data.SalesTransaction>();
        VirtualDevices.VirtualDispenser currentDispenser;
        private readonly Image printImage;
        private Guid? duplicateOf;

        public InvalidSaleForm()
        {
            InitializeComponent();
            this.printImage = this.radButton1.Image;
            this.Disposed += InvalidSaleForm_Disposed;
        }

        private void InvalidSaleForm_Disposed(object sender, EventArgs e)
        {
            this.database.Dispose();
        }

        public void LoadSalesTransactions(VirtualDevices.VirtualDispenser dispenser)
        {
            this.currentDispenser = dispenser;
            var ids = dispenser.InvalidSales;
            this.sales = this.database.SalesTransactions.Where(s => ids.Contains(s.SalesTransactionId) && s.InvalidSale.HasValue && s.InvalidSale.Value).ToList();
            this.salesTransactionBindingSource.DataSource = sales;
        }

        private void salesTransactionBindingSource_PositionChanged(object sender, EventArgs e)
        {
            duplicateOf = null;
            if (this.salesTransactionBindingSource.Position < 0)
                return;
            Data.SalesTransaction sale = this.salesTransactionBindingSource.Current as Data.SalesTransaction;
            if (sale == null)
                return;
            this.volume1.Value = sale.Volume;
            this.priceTotal1.Value = sale.TotalPrice;
            this.unitPrice1.Value = sale.UnitPrice;
            if (sale.TotalizerEnd < 0)
            {
                this.radButton1.Text = "Τελικός μετρητής\r\nμη διαθέσιμος";
                this.radButton1.Image = null;
                this.radButton1.Enabled = false;
                this.radRadioButton1.Enabled = false;
                this.radRadioButton2.Enabled = false;
                this.radCheckBox1.Enabled = false;
                this.volume2.Value = 0;
                this.priceTotal2.Value = 0;
                this.unitPrice2.Value = sale.UnitPrice;
                return;
            }

            decimal totalDiff = sale.TotalizerStart < 0 ? 0 : sale.TotalizerDiff / (decimal)Math.Pow(10, this.currentDispenser.TotalDecimalPlaces);

            this.volume2.Value = totalDiff;
            this.priceTotal2.Value = decimal.Round(totalDiff * sale.UnitPrice, 2);
            this.unitPrice2.Value = sale.UnitPrice;
            bool emptyLift = Common.Sales.SaleData.AreMeterReadingsUnchanged(sale.TotalizerStart, sale.TotalizerEnd);
            if (!emptyLift)
            {
                try
                {
                    using (var guard = new Data.Implementation.DispenserSaleGuard(Properties.Settings.Default.DBConnection, sale.NozzleId))
                    {
                        duplicateOf = guard.FindMeterMatch(sale.TotalizerStart, sale.TotalizerEnd, sale.SalesTransactionId);
                    }
                }
                catch (Exception ex)
                {
                    Logging.Logger.Instance.LogToFile("Check dispenser sale", ex);
                    // The click always checks again under the write lock.
                }
            }
            if (duplicateOf.HasValue)
            {
                this.radButton1.Text = "Έλεγχος διπλής\r\nπώλησης";
                this.radButton1.Enabled = true;
                this.radButton1.Image = null;
                this.radRadioButton1.Enabled = false;
                this.radRadioButton2.Enabled = false;
                this.radCheckBox1.Enabled = false;
                return;
            }
            this.radButton1.Text = emptyLift ? "Κλείσιμο χωρίς\r\nπαραστατικό" : "Εκτύπωση Παραστατικού";
            this.radButton1.Image = emptyLift ? null : this.printImage;
            this.radCheckBox1.Enabled = !emptyLift;
            this.radRadioButton1.Enabled = !emptyLift;
            this.radRadioButton2.Enabled = !emptyLift;
            this.radButton1.Enabled = true;
            if (!emptyLift && currentDispenser.Controller is Common.IPendingDeliveryRecovery)
            {
                this.radRadioButton1.Enabled = sale.TotalPrice > 0 && sale.UnitPrice > 0;
                this.radRadioButton2.Enabled = totalDiff > 0 && sale.UnitPrice > 0;
                if (!this.radRadioButton1.Enabled)
                    this.radRadioButton2.IsChecked = this.radRadioButton2.Enabled;
                else if (!this.radRadioButton2.Enabled)
                    this.radRadioButton1.IsChecked = true;
                this.radButton1.Enabled = this.radRadioButton1.Enabled || this.radRadioButton2.Enabled;
            }

            VirtualDevices.VirtualNozzle currentNozzle = this.currentDispenser.Nozzles.Where(n => n.NozzleId == sale.NozzleId).FirstOrDefault();
            if (currentNozzle == null)
                return;
            if (currentNozzle.Status != Common.Enumerators.NozzleStateEnum.Normal && currentNozzle.Status != Common.Enumerators.NozzleStateEnum.InvoicePrint)
                this.radCheckBox1.Checked = true;
            else
                this.radCheckBox1.Checked = false;
        }

        private void radButton1_Click(object sender, EventArgs e)
        {
            if (this.salesTransactionBindingSource.Position < 0)
                return;
            Data.SalesTransaction sale = this.salesTransactionBindingSource.Current as Data.SalesTransaction;
            if (sale == null)
            {
                if (this.salesTransactionRadGridView.CurrentRow == null)
                    return;
                sale = this.salesTransactionRadGridView.CurrentRow.DataBoundItem as Data.SalesTransaction;
                if(sale== null)
                    return;
            }
            Guid saleId = sale.SalesTransactionId;
            Guid? confirmedDuplicate = duplicateOf;
            if (confirmedDuplicate.HasValue)
            {
                string message = "Υπάρχει παραστατικό για την πώληση " + confirmedDuplicate.Value +
                    " με τον ίδιο τελικό μετρητή. Να μηδενιστεί η εκκρεμής εγγραφή χωρίς νέο παραστατικό;";
                var answer = MessageBox.Show(this, message, "Έλεγχος διπλής πώλησης", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes)
                    return;
            }
            try
            {
                // Re-read after every click, including a retry after a lost commit response.
                using (var guard = new Data.Implementation.DispenserSaleGuard(Properties.Settings.Default.DBConnection, sale.NozzleId))
                using (var db = new Data.DatabaseModel(Properties.Settings.Default.DBConnection))
                {
                    var current = db.SalesTransactions.Single(s => s.SalesTransactionId == saleId);
                    if (current.NozzleId != sale.NozzleId)
                        throw new InvalidOperationException("Το ακροσωλήνιο άλλαξε. Ανοίξτε ξανά την πώληση.");
                    var store = new Data.Implementation.PendingDeliveryStore(current.Nozzle.Dispenser.CommunicationControllerId, Properties.Settings.Default.DBConnection);
                    var latest = store.LoadLatestReview(current.NozzleId);
                    if (latest == null || latest.SalesTransactionId != saleId)
                    {
                        this.currentDispenser.ResolveReviewSale(saleId);
                        this.Close();
                        return;
                    }
                    if (current.TotalizerEnd < 0)
                        throw new InvalidOperationException("Ο τελικός μετρητής δεν είναι διαθέσιμος.");
                    bool invoiced = db.InvoiceLines.Any(l => l.SaleTransactionId == saleId);
                    bool emptyLift = Common.Sales.SaleData.AreMeterReadingsUnchanged(current.TotalizerStart, current.TotalizerEnd);
                    bool resolveUninvoiced = current.InvalidSale == true && !invoiced;
                    Guid? matched = guard.FindMeterMatch(current.TotalizerStart, current.TotalizerEnd, saleId);
                    if (resolveUninvoiced && matched != confirmedDuplicate)
                        throw new InvalidOperationException("Τα στοιχεία της πώλησης άλλαξαν. Ανοίξτε ξανά την πώληση για έλεγχο.");
                    bool closeWithoutInvoice = emptyLift || matched.HasValue;
                    if (resolveUninvoiced && closeWithoutInvoice)
                    {
                        current.Volume = 0;
                        current.VolumeNormalized = 0;
                        current.TotalPrice = 0;
                    }
                    else if (resolveUninvoiced)
                    {
                        if (this.radRadioButton1.IsChecked)
                            current.Volume = decimal.Round(current.TotalPrice / current.UnitPrice, 3);
                        else
                        {
                            decimal scale = (decimal)Math.Pow(10, this.currentDispenser.TotalDecimalPlaces);
                            current.Volume = current.TotalizerDiff / scale;
                            current.TotalPrice = decimal.Round(current.Volume * current.UnitPrice, 2);
                        }
                        current.VolumeNormalized = current.Nozzle.FuelType.NormalizeVolume(current.Volume, current.TemperatureEnd, current.Nozzle.FuelType.BaseDensity);
                        var invoice = current.Nozzle.Dispenser.CreateInvoice(current, this.radCheckBox1.Checked, saleId);
                        if (invoice == null)
                            throw new InvalidOperationException("Ελέγξτε τις ρυθμίσεις εκτύπωσης της αντλίας.");
                    }
                    current.InvalidSale = false;
                    current.CRC = current.CalculateCRC32();
                    db.SaveChanges();
                    if (resolveUninvoiced && !closeWithoutInvoice)
                    {
                        var nozzle = this.currentDispenser.Nozzles.First(n => n.NozzleId == current.NozzleId);
                        this.currentDispenser.AddSale(nozzle, current.Volume, current.TotalPrice);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Το κλείσιμο δεν επιβεβαιώθηκε. Επαναλάβετε τον έλεγχο.\r\n" + ex.Message);
                return;
            }
            this.currentDispenser.ResolveReviewSale(sale.SalesTransactionId);

            this.Close();
        }

        private void radRadioButton1_ToggleStateChanged(object sender, StateChangedEventArgs args)
        {
            if (this.radRadioButton1.IsChecked)
            {
                this.volume1.Enabled = true;
                this.priceTotal1.Enabled = true;
                this.unitPrice1.Enabled = true;

                this.volume2.Enabled = false;
                this.priceTotal2.Enabled = false;
                this.unitPrice2.Enabled = false;
            }
            else
            {
                this.volume1.Enabled = false;
                this.priceTotal1.Enabled = false;
                this.unitPrice1.Enabled = false;

                this.volume2.Enabled = true;
                this.priceTotal2.Enabled = true;
                this.unitPrice2.Enabled = true;
            }
        }
    }
}
