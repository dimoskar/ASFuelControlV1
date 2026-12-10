namespace ASFuelControl.Windows.UI.Controls
{
    partial class TankControlSmall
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
            }
            base.Dispose(disposing);
        }

        #region Component Designer generated code

        /// <summary> 
        /// Required method for Designer support - do not modify 
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            this.titleRow = new System.Windows.Forms.Panel();
            this.tankIcon = new System.Windows.Forms.PictureBox();
            this.selectTank = new System.Windows.Forms.CheckBox();
            this.fuelLabel = new System.Windows.Forms.Label();
            this.separator = new System.Windows.Forms.Panel();
            this.spaceCaption = new System.Windows.Forms.Label();
            this.quantityRow = new System.Windows.Forms.FlowLayoutPanel();
            this.spaceLabel = new System.Windows.Forms.Label();
            this.unitLabel = new System.Windows.Forms.Label();
            this.statusRow = new System.Windows.Forms.FlowLayoutPanel();
            this.statusLabel = new System.Windows.Forms.Label();
            this.SuspendLayout();
            this.titleRow.Dock = System.Windows.Forms.DockStyle.Top;
            this.titleRow.Height = 28;
            this.tankIcon.Image = Properties.Resources.Tank_48;
            this.tankIcon.SizeMode = System.Windows.Forms.PictureBoxSizeMode.Zoom;
            this.tankIcon.Dock = System.Windows.Forms.DockStyle.Left;
            this.tankIcon.Width = 22;
            this.tankIcon.TabStop = false;
            this.selectTank.Dock = System.Windows.Forms.DockStyle.Fill;
            this.selectTank.CheckAlign = System.Drawing.ContentAlignment.MiddleRight;
            this.selectTank.Padding = new System.Windows.Forms.Padding(5, 0, 0, 0);
            this.selectTank.Font = TitleFont;
            this.titleRow.Controls.Add(this.selectTank);
            this.titleRow.Controls.Add(this.tankIcon);
            this.fuelLabel.Dock = System.Windows.Forms.DockStyle.Top;
            this.fuelLabel.Height = 25;
            this.fuelLabel.AutoEllipsis = true;
            this.fuelLabel.ForeColor = Muted;
            this.fuelLabel.Font = BodyFont;
            this.separator.Dock = System.Windows.Forms.DockStyle.Top;
            this.separator.Height = 1;
            this.separator.BackColor = Edge;
            this.spaceCaption.Dock = System.Windows.Forms.DockStyle.Top;
            this.spaceCaption.Height = 24;
            this.spaceCaption.TextAlign = System.Drawing.ContentAlignment.BottomLeft;
            this.spaceCaption.Text = "Διαθέσιμος χώρος";
            this.spaceCaption.ForeColor = Muted;
            this.spaceCaption.Font = BodyFont;
            this.quantityRow.Dock = System.Windows.Forms.DockStyle.Top;
            this.quantityRow.Height = 39;
            this.quantityRow.WrapContents = false;
            this.spaceLabel.Font = QuantityFont;
            this.spaceLabel.Margin = System.Windows.Forms.Padding.Empty;
            this.spaceLabel.AutoSize = true;
            this.unitLabel.Text = "L";
            this.unitLabel.Font = BodyFont;
            this.unitLabel.ForeColor = Muted;
            this.unitLabel.AutoSize = true;
            this.unitLabel.Margin = new System.Windows.Forms.Padding(3, 13, 0, 0);
            this.quantityRow.Controls.Add(this.spaceLabel);
            this.quantityRow.Controls.Add(this.unitLabel);
            this.statusRow.Dock = System.Windows.Forms.DockStyle.Top;
            this.statusRow.Height = 27;
            this.statusLabel.Font = BodyFont;
            this.statusLabel.AutoSize = true;
            this.statusLabel.Margin = System.Windows.Forms.Padding.Empty;
            this.statusLabel.Padding = new System.Windows.Forms.Padding(6, 2, 6, 2);
            this.statusRow.Controls.Add(this.statusLabel);
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 13F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.BackColor = System.Drawing.Color.White;
            this.ForeColor = Ink;
            this.Cursor = System.Windows.Forms.Cursors.Hand;
            this.Padding = new System.Windows.Forms.Padding(14, 11, 14, 10);
            this.Controls.Add(this.statusRow);
            this.Controls.Add(this.quantityRow);
            this.Controls.Add(this.spaceCaption);
            this.Controls.Add(this.separator);
            this.Controls.Add(this.fuelLabel);
            this.Controls.Add(this.titleRow);
            this.Size = new System.Drawing.Size(247, 182);
            this.ResumeLayout(false);
        }

        #endregion

        private System.Windows.Forms.CheckBox selectTank;
        private System.Windows.Forms.Label fuelLabel;
        private System.Windows.Forms.Label spaceLabel;
        private System.Windows.Forms.Panel titleRow;
        private System.Windows.Forms.PictureBox tankIcon;
        private System.Windows.Forms.Panel separator;
        private System.Windows.Forms.Label spaceCaption;
        private System.Windows.Forms.FlowLayoutPanel quantityRow;
        private System.Windows.Forms.Label unitLabel;
        private System.Windows.Forms.FlowLayoutPanel statusRow;
        private System.Windows.Forms.Label statusLabel;
    }
}
