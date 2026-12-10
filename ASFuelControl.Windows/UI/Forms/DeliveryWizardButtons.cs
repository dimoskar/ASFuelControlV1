using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Telerik.WinControls;
using Telerik.WinControls.Layouts;
using Telerik.WinControls.Primitives;
using Telerik.WinControls.UI;

namespace ASFuelControl.Windows.UI.Forms
{
    internal static class DeliveryWizardButtons
    {
        private static readonly Color Blue = Color.FromArgb(9, 96, 164);
        private static readonly Color HoverBlue = Color.FromArgb(7, 81, 137);
        private static readonly Color HoverLight = Color.FromArgb(234, 245, 254);
        private static readonly Color DisabledFill = Color.FromArgb(213, 224, 236);
        private static readonly Color DisabledText = Color.FromArgb(73, 97, 122);
        private static readonly Font ButtonFont = new Font("Segoe UI", 10F);

        internal static Button Create(string caption, bool primary)
        {
            var button = new Button
            {
                Text = caption,
                Font = ButtonFont,
                AutoSize = true,
                MinimumSize = new Size(80, 34),
                Padding = new Padding(10, 2, 10, 2),
                Margin = new Padding(7, 0, 0, 0),
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                Cursor = Cursors.Hand
            };
            button.FlatAppearance.MouseOverBackColor = primary ? HoverBlue : HoverLight;
            button.FlatAppearance.MouseDownBackColor = primary ? HoverBlue : HoverLight;
            UpdateColors(button, EventArgs.Empty);
            button.EnabledChanged += UpdateColors;
            return button;

            void UpdateColors(object sender, EventArgs e)
            {
                bool enabled = button.Enabled;
                button.BackColor = GetFill(primary, enabled);
                button.ForeColor = GetText(primary, enabled);
                button.FlatAppearance.BorderColor = enabled ? Blue : DisabledFill;
            }
        }

        internal static void Apply(RadButtonElement button, bool primary)
        {
            button.Font = ButtonFont;
            button.Shape = new RoundRectShape(0);
            button.ShowBorder = true;
            button.UseDefaultDisabledPaint = false;
            var fill = button.Children.OfType<FillPrimitive>().Single();
            fill.GradientStyle = GradientStyles.Solid;
            var border = button.Children.OfType<BorderPrimitive>().Single();
            border.GradientStyle = GradientStyles.Solid;
            border.Width = 1;
            var focus = button.Children.OfType<FocusPrimitive>().Single();
            var content = button.Children.OfType<ImageAndTextLayoutPanel>().Single();
            var label = content.Children.OfType<TextPrimitive>().Single();
            UpdateColors(button, EventArgs.Empty);
            button.EnabledChanged += UpdateColors;
            button.MouseEnter += UpdateColors;
            button.MouseLeave += UpdateColors;

            void UpdateColors(object sender, EventArgs e)
            {
                bool enabled = button.Enabled;
                fill.BackColor = enabled && button.IsMouseOver ? (primary ? HoverBlue : HoverLight) : GetFill(primary, enabled);
                border.ForeColor = enabled ? Blue : DisabledFill;
                Color textColor = GetText(primary, enabled);
                button.ForeColor = textColor;
                // TelerikMetroBlue sets its own label color on the child element.
                label.ForeColor = textColor;
                focus.ForeColor = enabled && primary ? Color.White : GetText(false, enabled);
            }
        }

        private static Color GetFill(bool primary, bool enabled)
        {
            if (!enabled)
                return DisabledFill;
            return primary ? Blue : Color.White;
        }

        private static Color GetText(bool primary, bool enabled)
        {
            if (!enabled)
                return DisabledText;
            return primary ? Color.White : Blue;
        }
    }
}
