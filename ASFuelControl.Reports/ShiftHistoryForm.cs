using System;
using System.Drawing;
using System.Globalization;
using System.Data;
using System.Data.SqlClient;
using System.Windows.Forms;
using Telerik.WinControls.UI;

namespace ASFuelControl.Reports
{
    public sealed class ShiftHistoryForm : RadForm
    {
        private readonly string connectionString;
        private readonly RadDateTimePicker from = new RadDateTimePicker();
        private readonly RadDateTimePicker to = new RadDateTimePicker();
        private readonly RadGridView grid = new RadGridView();
        private readonly RadLabel status = new RadLabel();

        public ShiftHistoryForm(string connectionString)
        {
            this.connectionString = connectionString;
            Text = "Αναφορές Βαρδιών";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(970, 475);
            MinimumSize = new Size(780, 320);
            Font = new Font("Segoe UI", 9.75F);
            var title = new Label { Text = Text, Dock = DockStyle.Top, Height = 64, Padding = new Padding(10, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 24F), BackColor = Color.WhiteSmoke };
            var filters = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(6), WrapContents = false };
            DateTime today = DateTime.Today;
            AddDateFilter(filters, "Από", from, today);
            AddDateFilter(filters, "Έως", to, today);
            var search = new RadButton { Text = "Αναζήτηση", Size = new Size(110, 26), Font = Font };
            search.Click += LoadShifts;
            filters.Controls.Add(search);
            AcceptButton = search;
            grid.Dock = DockStyle.Fill;
            grid.ReadOnly = true;
            grid.Font = Font;
            grid.MasterTemplate.AllowAddNewRow = false;
            grid.MasterTemplate.AllowDeleteRow = false;
            grid.MasterTemplate.AutoGenerateColumns = false;
            grid.MasterTemplate.AutoSizeColumnsMode = GridViewAutoSizeColumnsMode.Fill;
            grid.ShowGroupPanel = false;
            AddColumn(new GridViewDateTimeColumn(), "Έναρξη", "{0:dd/MM/yyyy HH:mm}", 140);
            AddColumn(new GridViewDateTimeColumn(), "Λήξη", "{0:dd/MM/yyyy HH:mm}", 140);
            AddColumn(new GridViewTextBoxColumn(), "Χειριστής", "", 130);
            AddColumn(new GridViewDecimalColumn(), "Σύνολο (€)", "{0:N2}", 110);
            AddColumn(new GridViewDecimalColumn(), "Όγκος (Lt)", "{0:N2}", 110);
            AddColumn(new GridViewDecimalColumn(), "Κινήσεις", "{0:N0}", 75);
            var print = new GridViewCommandColumn { Name = "Print", HeaderText = "", Image = Properties.Resources.PrinterSmall, ImageLayout = ImageLayout.Zoom, Width = 40, MinWidth = 40, MaxWidth = 40 };
            grid.Columns.Add(print);
            grid.CommandCellClick += PrintShift;
            grid.CellFormatting += FormatShiftCell;
            status.Dock = DockStyle.Bottom;
            status.AutoSize = false;
            status.Height = 30;
            status.Padding = new Padding(6, 0, 0, 0);
            Controls.Add(grid);
            Controls.Add(filters);
            Controls.Add(title);
            Controls.Add(status);
            Shown += LoadShifts;
        }

        private void AddDateFilter(FlowLayoutPanel filters, string title, RadDateTimePicker picker, DateTime today)
        {
            var label = new RadLabel { Text = title, Font = Font, Margin = new Padding(6, 6, 3, 0) };
            filters.Controls.Add(label);
            picker.Format = DateTimePickerFormat.Custom;
            picker.CustomFormat = "dd/MM/yyyy";
            picker.Width = 125;
            picker.Font = Font;
            picker.Value = today;
            filters.Controls.Add(picker);
        }

        private void AddColumn(GridViewDataColumn column, string title, string format, int width)
        {
            column.Name = title;
            column.HeaderText = title;
            column.Width = width;
            column.FormatString = format;
            column.FormatInfo = CultureInfo.GetCultureInfo("el-GR");
            grid.Columns.Add(column);
        }

        private void FormatShiftCell(object sender, CellFormattingEventArgs e)
        {
            var command = e.CellElement as GridCommandCellElement;
            if (command != null && command.ColumnInfo.Name == "Print")
            {
                command.CommandButton.DisplayStyle = Telerik.WinControls.DisplayStyle.Image;
                command.CommandButton.ImageAlignment = ContentAlignment.MiddleCenter;
                command.CommandButton.ToolTipText = "Εκτύπωση";
                command.CommandButton.AccessibleName = "Εκτύπωση";
            }
            if (e.CellElement.ColumnInfo.Name == "Λήξη" && e.CellElement.Value == null)
            {
                e.CellElement.Text = "—";
            }
        }

        private void LoadShifts(object sender, EventArgs e)
        {
            grid.Rows.Clear();
            DateTime start = from.Value.Date;
            DateTime end = to.Value.Date.AddDays(1);
            if (start >= end)
            {
                status.Text = "Η ημερομηνία έναρξης πρέπει να προηγείται ή να συμπίπτει με τη λήξη.";
                return;
            }
            try
            {
                using (var connection = new SqlConnection(connectionString))
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = @"
SELECT s.ShiftId, s.ShiftBegin, s.ShiftEnd, u.UserName,
       COALESCE(SUM(t.TotalPrice), 0), COALESCE(SUM(t.Volume), 0), COUNT(t.ShiftId)
FROM dbo.Shift AS s
LEFT JOIN dbo.ApplicationUser AS u ON u.ApplicationUserId = s.ApplicationUserId
LEFT JOIN dbo.SalesTransaction AS t ON t.ShiftId = s.ShiftId AND (t.IsErrorResolving = 0 OR t.IsErrorResolving IS NULL)
WHERE s.ShiftBegin < @end
  AND (s.ShiftBegin >= @start OR s.ShiftEnd > @start OR (s.ShiftEnd IS NULL AND @start <= @today))
GROUP BY s.ShiftId, s.ShiftBegin, s.ShiftEnd, u.UserName
ORDER BY s.ShiftBegin DESC, s.ShiftId";
                    command.Parameters.Add("@start", SqlDbType.DateTime).Value = start;
                    command.Parameters.Add("@end", SqlDbType.DateTime).Value = end;
                    command.Parameters.Add("@today", SqlDbType.DateTime).Value = DateTime.Today;
                    connection.Open();
                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            var row = new GridViewDataRowInfo(grid.MasterView);
                            row.Tag = reader.GetGuid(0);
                            for (int column = 0; column < 6; column++)
                            {
                                int ordinal = column + 1;
                                row.Cells[column].Value = reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal);
                            }
                            grid.Rows.Add(row);
                        }
                    }
                    if (grid.Rows.Count > 0)
                    {
                        status.Text = string.Format("Βάρδιες: {0}", grid.Rows.Count);
                        return;
                    }
                    command.CommandText = "SELECT TOP (1) 1 FROM dbo.Shift";
                    var hasShift = command.ExecuteScalar();
                    status.Text = hasShift == null ? "Δεν υπάρχουν καταχωρισμένες βάρδιες στη βάση δεδομένων." : string.Format("Δεν βρέθηκαν βάρδιες από {0:dd/MM/yyyy} έως {1:dd/MM/yyyy}.", start, to.Value.Date);
                }
            }
            catch (Exception ex)
            {
                status.Text = "Αποτυχία φόρτωσης βαρδιών.";
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void PrintShift(object sender, EventArgs e)
        {
            var cell = sender as GridCommandCellElement;
            if (cell == null || !(cell.RowInfo.Tag is Guid))
            {
                return;
            }
            Guid shiftId = (Guid)cell.RowInfo.Tag;
            using (var viewer = new ReportViewerForm(connectionString))
            {
                viewer.Text = "Αναφορά Βάρδιας";
                if (viewer.ShiftReport(shiftId))
                {
                    viewer.ShowDialog(this);
                }
            }
        }
    }
}
