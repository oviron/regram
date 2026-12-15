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
    /// An expanded post's pictures in a row. One keeps its aspect in the column; several share one
    /// height and run on past the column's edge, for the scroll viewer around this to scroll. Only
    /// the first <see cref="Count"/> children, all <see cref="NewsGalleryItem"/>s, are laid out.
    /// </summary>
    public partial class NewsGalleryPanel : Panel
    {
        private const double Gap = 4;

        // A single picture is never shorter than this, nor taller than either cap.
        private const double SingleMinHeight = 120;
        private const double SingleMaxHeight = 420;
        private const double SingleMaxRatio = 1.25;

        // Several share a height of three quarters of the column, up to the cap, and each is
        // between half and 1.6 times that wide, whatever its own shape.
        private const double StripMaxHeight = 220;
        private const double StripRatio = 0.75;
        private const double StripMinAspect = 0.5;
        private const double StripMaxAspect = 1.6;

        private double[] _widths = new double[4];
        private double _height;

        private int _count;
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

        private double _columnWidth;

        /// <summary>
        /// The width of the text column the pictures are sized against. The scroll viewer around
        /// this measures it at an infinite width, so it is set from outside.
        /// </summary>
        public double ColumnWidth
        {
            get => _columnWidth;
            set
            {
                if (_columnWidth != value)
                {
                    _columnWidth = value;
                    InvalidateMeasure();
                }
            }
        }

        private double _endPadding;

        /// <summary>
        /// Room after the last picture when they overflow the column, so scrolled to the end they
        /// stop where the column does.
        /// </summary>
        public double EndPadding
        {
            get => _endPadding;
            set
            {
                if (_endPadding != value)
                {
                    _endPadding = value;
                    InvalidateMeasure();
                }
            }
        }

        /// <summary>
        /// Where picture <paramref name="index"/> sits in the panel, as of the last measure.
        /// </summary>
        public Rect GetItemRect(int index)
        {
            var x = 0d;

            for (int i = 0; i < index; i++)
            {
                x += _widths[i] + Gap;
            }

            return new Rect((float)x, 0, (float)_widths[index], (float)_height);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var count = Math.Min(_count, Children.Count);
            var column = _columnWidth;

            if (count == 0 || column <= 0)
            {
                _height = 0;
                return new Size(0, 0);
            }

            if (_widths.Length < count)
            {
                _widths = new double[Math.Max(count, _widths.Length * 2)];
            }

            var total = 0d;

            if (count == 1)
            {
                var aspect = GetAspect(0);
                var height = Math.Min(column / aspect, Math.Min(SingleMaxHeight, column * SingleMaxRatio));

                _widths[0] = Math.Round(Math.Min(column, height * aspect));
                _height = Math.Round(Math.Max(height, SingleMinHeight));

                total = _widths[0];
            }
            else
            {
                _height = Math.Round(Math.Min(StripMaxHeight, column * StripRatio));

                for (int i = 0; i < count; i++)
                {
                    var width = Math.Max(_height * StripMinAspect, Math.Min(_height * StripMaxAspect, _height * GetAspect(i)));

                    _widths[i] = Math.Round(Math.Min(column, width));
                    total += _widths[i] + (i > 0 ? Gap : 0);
                }
            }

            for (int i = 0; i < count; i++)
            {
                Children[i].Measure(new Size((float)_widths[i], (float)_height));
            }

            if (total > column)
            {
                total += _endPadding;
            }

            return new Size((float)total, (float)_height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var count = Math.Min(_count, Children.Count);
            var x = 0d;

            for (int i = 0; i < count; i++)
            {
                Children[i].Arrange(new Rect((float)x, 0, (float)_widths[i], (float)_height));
                x += _widths[i] + Gap;
            }

            return finalSize;
        }

        private double GetAspect(int index)
        {
            return Children[index] is NewsGalleryItem item && item.Aspect > 0
                ? item.Aspect
                : 1;
        }
    }
}
