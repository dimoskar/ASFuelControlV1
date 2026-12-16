using System;
using System.Data.SqlClient;
using System.Drawing;
using System.Windows.Forms;
using Telerik.WinControls.UI;

namespace ASFuelControl.Reports
{
    public sealed class PeriodReportForm : RadForm
    {
        private readonly string connectionString;
        private readonly bool wholesale;
        private readonly RadDateTimePicker from = new RadDateTimePicker();
        private readonly RadDateTimePicker to = new RadDateTimePicker();
        private readonly RadDropDownList fuel;
        private readonly RadDropDownList trader;

        public PeriodReportForm(string connectionString, bool wholesale)
        {
            this.connectionString = connectionString;
            this.wholesale = wholesale;
            Text = wholesale ? "Παραστατικά Χονδρικής" : "Εκροές Περιόδου";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Font = new Font("Segoe UI", 9.75F);
            Size = new Size(500, wholesale ? 300 : 220);
            var title = new Label { Text = Text, Dock = DockStyle.Top, Height = 64, Padding = new Padding(10, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 24F), BackColor = Color.WhiteSmoke };
            Controls.Add(title);
            AddFilter("Από", from, 16, 84, 140);
            AddFilter("Έως", to, 248, 84, 140);
            foreach (var picker in new[] { from, to })
            {
                picker.Format = DateTimePickerFormat.Custom;
                picker.CustomFormat = "dd/MM/yyyy";
                picker.Value = DateTime.Today;
            }
            if (wholesale)
            {
                fuel = new RadDropDownList();
                trader = new RadDropDownList();
                AddFilter("Καύσιμο", fuel, 16, 124, 315, 145);
                AddFilter("Συναλλασσόμενος", trader, 16, 164, 315, 145);
                Shown += LoadFilters;
            }
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 54, Padding = new Padding(0, 0, 16, 0) };
            var preview = new RadButton { Text = "Προεπισκόπηση", Size = new Size(145, 30), Font = Font };
            var cancel = new RadButton { Text = "Άκυρο", DialogResult = DialogResult.Cancel, Size = new Size(100, 30), Font = Font };
            actions.Controls.Add(preview);
            actions.Controls.Add(cancel);
            Controls.Add(actions);
            CancelButton = cancel;
            preview.Click += Preview;
            AcceptButton = preview;
        }

        private void AddFilter(string caption, Control input, int left, int top, int width, int offset = 72)
        {
            var label = new RadLabel { Text = caption, Font = Font, Location = new Point(left, top) };
            Controls.Add(label);
            input.Location = new Point(left + offset, top);
            input.Width = width;
            input.Font = Font;
            input.AccessibleName = caption;
            Controls.Add(input);
        }

        private void LoadFilters(object sender, EventArgs e)
        {
            try
            {
                using (var connection = new SqlConnection(connectionString))
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = @"
SELECT FuelTypeId, Name FROM dbo.FuelType ORDER BY Name;
SELECT TraderId, Name + COALESCE(' · ' + NULLIF(TaxRegistrationNumber, ''), '') FROM dbo.Trader ORDER BY Name;";
                    connection.Open();
                    using (var reader = command.ExecuteReader())
                    {
                        PopulateFilter(fuel, "Όλα τα καύσιμα", reader);
                        reader.NextResult();
                        PopulateFilter(trader, "Όλοι οι συναλλασσόμενοι", reader);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
            }
        }

        private static void PopulateFilter(RadDropDownList filter, string all, SqlDataReader reader)
        {
            filter.DropDownStyle = Telerik.WinControls.RadDropDownStyle.DropDownList;
            var first = new RadListDataItem(all);
            filter.Items.Add(first);
            while (reader.Read())
            {
                Guid id = reader.GetGuid(0);
                string name = reader.GetString(1);
                var item = new RadListDataItem(name, id);
                filter.Items.Add(item);
            }
            filter.SelectedIndex = 0;
        }

        private void Preview(object sender, EventArgs e)
        {
            DateTime first = from.Value.Date;
            DateTime last = to.Value.Date;
            if (first > last)
            {
                MessageBox.Show(this, "Η ημερομηνία έναρξης πρέπει να προηγείται ή να συμπίπτει με τη λήξη.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                UseWaitCursor = true;
                Guid? fuelId = fuel?.SelectedValue as Guid?;
                Guid? traderId = trader?.SelectedValue as Guid?;
                var rows = PeriodReportData.Load(connectionString, wholesale, first, last, fuelId, traderId);
                UseWaitCursor = false;
                if (rows.Rows.Count == 0)
                {
                    MessageBox.Show(this, "Δεν βρέθηκαν παραστατικά για τα επιλεγμένα κριτήρια.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                string criteria = wholesale ? fuel.Text : "";
                if (traderId.HasValue)
                {
                    criteria += "   ·   " + trader.Text;
                }
                using (var viewer = new ReportViewerForm(connectionString))
                {
                    var report = new PeriodReport(rows, Text, first, last, wholesale, criteria);
                    viewer.PreviewPeriodReport(report);
                    viewer.ShowDialog(this);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                UseWaitCursor = false;
            }
        }
    }
}
