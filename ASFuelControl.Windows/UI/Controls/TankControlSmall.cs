using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace ASFuelControl.Windows.UI.Controls
{
    public partial class TankControlSmall : UserControl
    {
        private VirtualDevices.VirtualTank tank;
        internal static readonly CultureInfo Greek = CultureInfo.GetCultureInfo("el-GR");
        private static readonly Color Ink = Color.FromArgb(23, 48, 68);
        private static readonly Color Muted = Color.FromArgb(82, 103, 117);
        private static readonly Color Edge = Color.FromArgb(203, 215, 221);
        private static readonly Color Accent = Color.FromArgb(0, 106, 153);
        private static readonly Font BodyFont = new Font("Segoe UI", 9.5f);
        private static readonly Font TitleFont = new Font("Segoe UI", 12f, FontStyle.Bold);
        private static readonly Font QuantityFont = new Font("Segoe UI", 19f, FontStyle.Bold);
        internal decimal DisplayedAvailableVolume { get; private set; }
        public event EventHandler SelectionChanged;

        public bool SelectedForOperation
        {
            get
            {
                return selectTank.Checked;
            }
        }

        public VirtualDevices.VirtualTank Tank
        {
            get
            {
                return tank;
            }
            set
            {
                tank = value;
                selectTank.Text = "Δεξαμενή " + tank.TankNumber;
                fuelLabel.Text = tank.FuelTypeDescription;
                RefreshEligibility();
            }
        }

        public TankControlSmall()
        {
            InitializeComponent();
            DoubleBuffered = true;
            ResizeRedraw = true;
            selectTank.CheckedChanged += TankCheckedChanged;
            Click += CardClicked;
            tankIcon.Click += CardClicked;
            titleRow.Click += CardClicked;
            fuelLabel.Click += CardClicked;
            separator.Click += CardClicked;
            spaceCaption.Click += CardClicked;
            spaceLabel.Click += CardClicked;
            unitLabel.Click += CardClicked;
            quantityRow.Click += CardClicked;
            statusRow.Click += CardClicked;
            statusLabel.Click += CardClicked;
        }

        private void CardClicked(object sender, EventArgs e)
        {
            if (tank.CanStartWizardOperation)
                selectTank.Checked = !selectTank.Checked;
        }

        private void TankCheckedChanged(object sender, EventArgs e)
        {
            if (selectTank.Checked && !tank.CanStartWizardOperation)
            {
                RefreshEligibility();
                return;
            }
            BackColor = selectTank.Checked ? Color.FromArgb(242, 250, 255) : Color.White;
            Invalidate();
            if (SelectionChanged != null)
                SelectionChanged(this, EventArgs.Empty);
        }

        public void RefreshEligibility()
        {
            bool available = tank.CanStartWizardOperation;
            Enabled = available;
            if (!available)
                selectTank.Checked = false;
            string statusKey = "TankStatusEnum_" + tank.TankStatus;
            string status = Properties.Resources.ResourceManager.GetString(statusKey);
            if (!available && tank.TankStatus == Common.Enumerators.TankStatusEnum.Idle)
                status = "Μη διαθέσιμη";
            DisplayedAvailableVolume = tank.AvailableDeliveryVolume;
            spaceLabel.Text = DisplayedAvailableVolume.ToString("N2", Greek);
            statusLabel.Text = "●  " + status;
            statusLabel.BackColor = available ? Color.FromArgb(234, 245, 238) : SystemColors.Control;
            statusLabel.ForeColor = available ? Color.FromArgb(33, 100, 71) : Muted;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width < 16 || Height < 16)
                return;
            bool selected = selectTank.Checked;
            Color border = selected ? Accent : Edge;
            Color surround = Parent == null ? Color.White : Parent.BackColor;
            e.Graphics.Clear(surround);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            const int diameter = 12;
            int right = Width - diameter - 2;
            int bottom = Height - diameter - 2;
            using (var outline = new GraphicsPath())
            using (var brush = new SolidBrush(BackColor))
            using (var pen = new Pen(border, selected ? 2f : 1f))
            {
                outline.AddArc(1, 1, diameter, diameter, 180, 90);
                outline.AddArc(right, 1, diameter, diameter, 270, 90);
                outline.AddArc(right, bottom, diameter, diameter, 0, 90);
                outline.AddArc(1, bottom, diameter, diameter, 90, 90);
                outline.CloseFigure();
                e.Graphics.FillPath(brush, outline);
                e.Graphics.DrawPath(pen, outline);
            }
        }
    }
}
