using System;
using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using ASFuelControl.Data.Implementation;

namespace ASFuelControl.Windows.Threads
{
    internal static class ThermalPrinterAlignment
    {
        internal static float CenteredLeft(RectangleF printableArea, float pageWidth, decimal offsetMm)
        {
            // The caller has already compensated for the hard margin. Both
            // horizontal coordinates are now in hundredths of an inch from the paper edge.
            float offset = (float)(offsetMm / 0.254m);
            return printableArea.Left + (printableArea.Width - pageWidth) / 2F + offset;
        }

        internal static string OffsetKey(string queue)
        {
            if (string.IsNullOrWhiteSpace(queue))
                throw new ArgumentException("Επιλέξτε εκτυπωτή.");
            string identity = Environment.MachineName + "\n" + queue.Trim().ToUpperInvariant();
            byte[] bytes = Encoding.UTF8.GetBytes(identity);
            using (var hash = SHA256.Create())
            {
                byte[] digest = hash.ComputeHash(bytes);
                string suffix = BitConverter.ToString(digest).Replace("-", "");
                return "ThermalOffsetMm." + suffix;
            }
        }

        internal static decimal LoadOffset(string queue)
        {
            string key = OffsetKey(queue);
            return OptionHandler.Instance.GetDecimalOption(key, 0m);
        }

        internal static void SaveOffset(string queue, decimal offsetMm)
        {
            string key = OffsetKey(queue);
            string value = offsetMm.ToString(System.Globalization.CultureInfo.InvariantCulture);
            OptionHandler.Instance.SetOption(key, value);
        }

        internal static void PrintCalibration(SharedPrinterProfile profile, decimal offsetMm)
        {
            byte[] page = RenderCalibration(profile, offsetMm);
            byte[][] pages = { page };
            SharedInvoicePrinting.PrintPages(profile, SharedInvoicePrinting.Format, pages, "Thermal calibration", offsetMm);
        }

        internal static byte[] RenderCalibration(SharedPrinterProfile profile, decimal offsetMm)
        {
            int dpi = profile.ThermalDpi;
            int width = (int)Math.Round(profile.WidthHundredths * dpi / 100D);
            int height = (int)Math.Ceiling(42D * dpi / 25.4D);
            using (var bitmap = new Bitmap(width, height))
            {
                bitmap.SetResolution(dpi, dpi);
                using (var graphics = Graphics.FromImage(bitmap))
                using (var pen = new Pen(Color.Black, 0.25F))
                using (var font = new Font("Tahoma", 8F))
                using (var centered = new StringFormat { Alignment = StringAlignment.Center })
                {
                    graphics.Clear(Color.White);
                    graphics.PageUnit = GraphicsUnit.Millimeter;
                    float middle = width * 12.7F / dpi;
                    var heading = new PointF(middle, 4F);
                    graphics.DrawString("ΔΟΚΙΜΗ – ΜΗ ΦΟΡΟΛΟΓΙΚΟ", font, Brushes.Black, heading, centered);
                    var caption = new PointF(middle, 11F);
                    string value = string.Format("72 mm   /   μετατόπιση {0:+0.0;-0.0;0.0} mm", offsetMm);
                    graphics.DrawString(value, font, Brushes.Black, caption, centered);
                    graphics.DrawLine(pen, middle - 36F, 26F, middle + 36F, 26F);
                    foreach (float position in new[] { middle - 36F, middle, middle + 36F })
                        graphics.DrawLine(pen, position, 22F, position, 30F);
                }
                return SharedInvoicePrinting.EncodePagePng(bitmap, 0);
            }
        }
    }
}
