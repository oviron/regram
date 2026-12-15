//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Controls.Cells
{
    /// <summary>
    /// The compact row's pictures, as tall as the panel is given: one square, two narrower ones side
    /// by side, or for three a mosaic of one tall tile and two small ones stacked beside it. Only the
    /// first <see cref="Count"/> children are laid out.
    /// </summary>
    public partial class NewsThumbnailPanel : Panel
    {
        private const double Gap = 2;

        private int _count = 1;
        public int Count
        {
            get => _count;
            set
            {
                if (_count != value)
                {
                    _count = value;
                    InvalidateMeasure();
                }
            }
        }

        /// <summary>
        /// The width the pictures take at a height of <paramref name="side"/>.
        /// </summary>
        public double GetWidth(double side)
        {
            return _count == 2
                ? 2 * PairWidth(side) + Gap
                : side;
        }

        // Two thirds of the square, on whole pixels so the pair's gap stays sharp.
        private static double PairWidth(double side)
        {
            return Math.Round(side * 2 / 3);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var side = double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height;

            for (int i = 0; i < Children.Count && i < _count; i++)
            {
                var rect = GetTileRect(i, side);
                Children[i].Measure(new Size((float)rect.Width, (float)rect.Height));
            }

            return new Size((float)GetWidth(side), (float)side);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            for (int i = 0; i < Children.Count && i < _count; i++)
            {
                Children[i].Arrange(GetTileRect(i, finalSize.Height));
            }

            return finalSize;
        }

        private Rect GetTileRect(int index, double side)
        {
            if (_count == 2)
            {
                var width = PairWidth(side);
                return new Rect((float)(index * (width + Gap)), 0, (float)width, (float)side);
            }
            else if (_count >= 3)
            {
                var half = Math.Max(0, (side - Gap) / 2);
                return index switch
                {
                    0 => new Rect(0, 0, (float)half, (float)side),
                    1 => new Rect((float)(side - half), 0, (float)half, (float)half),
                    _ => new Rect((float)(side - half), (float)(side - half), (float)half, (float)half)
                };
            }

            return new Rect(0, 0, (float)side, (float)side);
        }
    }
}
