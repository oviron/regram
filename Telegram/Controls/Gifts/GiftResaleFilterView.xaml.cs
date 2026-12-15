//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections.Generic;
using System.Collections.ObjectModel;
using Telegram.Common;
using Telegram.Controls.Media;
using Telegram.Services;
using Telegram.Streams;
using Telegram.Td;
using Telegram.Td.Api;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;

namespace Telegram.Controls.Gifts
{
    /// <summary>
    /// The values a resale filter offers, and which of them are picked.
    /// </summary>
    public interface IGiftResaleFilterSource
    {
        IReadOnlyList<GiftResaleFilterRow> Rows { get; }

        /// <summary>
        /// Whether some value is left out, so that picking all of them again means something.
        /// </summary>
        bool CanSelectAll { get; }

        string EmptyText { get; }

        bool IsSelected(long id);

        void Toggle(long id);

        void SelectAll();
    }

    public sealed partial class GiftResaleFilterRow
    {
        public GiftResaleFilterRow(long id, string name, string text, Sticker sticker, UpgradedGiftBackdropColors colors)
        {
            Id = id;
            Name = name;
            Text = text;
            Sticker = sticker;
            Colors = colors;
        }

        public long Id { get; }

        /// <summary>
        /// What the search matches.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// What the row shows, as markdown.
        /// </summary>
        public string Text { get; }

        public Sticker Sticker { get; }

        public UpgradedGiftBackdropColors Colors { get; }
    }

    public sealed partial class GiftResaleFilterView : UserControl
    {
        private const long SelectAllId = -1;
        private const long EmptyId = -2;

        private readonly IClientService _clientService;
        private readonly IGiftResaleFilterSource _source;

        private readonly GiftResaleFilterRow _selectAll;

        private ObservableCollection<GiftResaleFilterRow> _items;
        private string _query;

        public GiftResaleFilterView(IClientService clientService, IGiftResaleFilterSource source)
        {
            InitializeComponent();

            _clientService = clientService;
            _source = source;
            _selectAll = new GiftResaleFilterRow(SelectAllId, null, Strings.SelectAll, null, null);

            if (source.Rows.Count <= 8)
            {
                SearchField.Visibility = Visibility.Collapsed;
            }

            Populate();
        }

        private void Populate()
        {
            var items = new List<GiftResaleFilterRow>();

            if (_source.CanSelectAll)
            {
                items.Add(_selectAll);
            }

            var found = false;

            foreach (var row in _source.Rows)
            {
                if (_query != null && !ClientEx.SearchByPrefix(row.Name, _query))
                {
                    continue;
                }

                items.Add(row);
                found = true;
            }

            if (!found)
            {
                items.Add(new GiftResaleFilterRow(EmptyId, null, _source.EmptyText, null, null));
            }

            // Built whole and handed over at once: the list takes one event per added row.
            _items = new ObservableCollection<GiftResaleFilterRow>(items);
            ScrollingHost.ItemsSource = _items;
        }

        private void SearchField_TextChanged(object sender, TextChangedEventArgs e)
        {
            _query = string.IsNullOrWhiteSpace(SearchField.Text)
                ? null
                : SearchField.Text;

            Populate();
        }

        private void OnItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not GiftResaleFilterRow row || row.Id == EmptyId)
            {
                return;
            }

            if (row.Id == SelectAllId)
            {
                _source.SelectAll();
            }
            else
            {
                _source.Toggle(row.Id);
            }

            UpdateSelectAll();
            UpdateChecks();
        }

        /// <summary>
        /// Added and removed in place rather than rebuilt, which would scroll back to the top.
        /// </summary>
        private void UpdateSelectAll()
        {
            var shown = _items.Count > 0 && _items[0] == _selectAll;
            if (shown == _source.CanSelectAll)
            {
                return;
            }

            if (shown)
            {
                _items.RemoveAt(0);
            }
            else
            {
                _items.Insert(0, _selectAll);
            }
        }

        private void UpdateChecks()
        {
            if (ScrollingHost.ItemsPanelRoot == null)
            {
                return;
            }

            foreach (var child in ScrollingHost.ItemsPanelRoot.Children)
            {
                if (child is SelectorItem container && container.ContentTemplateRoot is Grid content && ScrollingHost.ItemFromContainer(container) is GiftResaleFilterRow row)
                {
                    content.Children[4].Opacity = row.Id >= 0 && _source.IsSelected(row.Id) ? 1 : 0;
                }
            }
        }

        private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.ItemContainer.ContentTemplateRoot is not Grid content)
            {
                return;
            }

            var sticker = content.Children[0] as CustomEmojiIcon;

            if (args.InRecycleQueue)
            {
                sticker.Source = null;
                return;
            }

            if (args.Item is not GiftResaleFilterRow row)
            {
                return;
            }

            var swatch = content.Children[1] as Border;
            var glyph = content.Children[2] as TextBlock;
            var text = content.Children[3] as TextBlock;
            var check = content.Children[4];

            if (row.Sticker != null)
            {
                sticker.Source = DelayedFileSource.FromSticker(_clientService, row.Sticker);
                sticker.Visibility = Visibility.Visible;
            }
            else
            {
                sticker.Source = null;
                sticker.Visibility = Visibility.Collapsed;
            }

            if (row.Colors != null)
            {
                swatch.Background = new SolidColorBrush(row.Colors.CenterColor.ToColor());
                swatch.Visibility = Visibility.Visible;
            }
            else
            {
                swatch.Visibility = Visibility.Collapsed;
            }

            if (row.Id == SelectAllId)
            {
                glyph.Text = Icons.CheckmarkCircle;
                glyph.Visibility = Visibility.Visible;
            }
            else
            {
                glyph.Visibility = Visibility.Collapsed;
            }

            TextBlockHelper.SetMarkdown(text, row.Text);
            check.Opacity = row.Id >= 0 && _source.IsSelected(row.Id) ? 1 : 0;

            args.ItemContainer.IsEnabled = row.Id != EmptyId;
            args.Handled = true;
        }
    }
}
