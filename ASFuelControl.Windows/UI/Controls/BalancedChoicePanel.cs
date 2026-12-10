using System;
using System.Drawing;
using System.Windows.Forms;

namespace ASFuelControl.Windows.UI.Controls
{
    internal sealed class BalancedChoicePanel : Panel
    {
        private readonly Panel canvas = new Panel();
        private bool arranging;
        internal Size CardSizeInTextLines { get; set; }

        internal Control.ControlCollection Choices
        {
            get
            {
                return canvas.Controls;
            }
        }

        internal BalancedChoicePanel()
        {
            CardSizeInTextLines = new Size(17, 8);
            AutoScroll = true;
            Dock = DockStyle.Fill;
            Controls.Add(canvas);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            if (arranging || canvas == null)
                return;
            arranging = true;
            try
            {
                base.OnLayout(e);
                int count = Choices.Count;
                if (count == 0)
                {
                    canvas.Size = Size.Empty;
                    return;
                }

                // Use the unscrolled viewport to determine whether a scrollbar is necessary.
                int width = ClientSize.Width;
                if (VerticalScroll.Visible)
                    width += SystemInformation.VerticalScrollBarWidth;
                int height = ClientSize.Height;
                int gap = Font.Height;
                Size card = new Size(CardSizeInTextLines.Width * gap, CardSizeInTextLines.Height * gap);
                int columns = Columns(width, card.Width, gap);
                int rows = (count + columns - 1) / columns;
                int gridHeight = rows * (card.Height + gap) - gap;
                if (gridHeight + 2 * gap > height)
                {
                    width -= SystemInformation.VerticalScrollBarWidth;
                    columns = Columns(width, card.Width, gap);
                    rows = (count + columns - 1) / columns;
                    gridHeight = rows * (card.Height + gap) - gap;
                }
                width = Math.Max(0, width);
                int canvasHeight = Math.Max(height, gridHeight + 2 * gap);
                canvas.Size = new Size(width, canvasHeight);
                int cardWidth = Math.Min(card.Width, width);
                int index = 0;
                int top = (canvasHeight - gridHeight) / 2;
                for (int row = 0; row < rows; row++)
                {
                    int rowCount = count / rows;
                    if (row < count % rows)
                        rowCount++;
                    int left = (width - rowCount * cardWidth - (rowCount - 1) * gap) / 2;
                    for (int column = 0; column < rowCount; column++)
                    {
                        Choices[index].SetBounds(left, top, cardWidth, card.Height);
                        index++;
                        left += cardWidth + gap;
                    }
                    top += card.Height + gap;
                }
                base.OnLayout(e);
            }
            finally
            {
                arranging = false;
            }
        }

        private static int Columns(int width, int cardWidth, int gap)
        {
            int fitting = (width - gap) / (cardWidth + gap);
            int capped = Math.Min(3, fitting);
            return Math.Max(1, capped);
        }
    }
}
