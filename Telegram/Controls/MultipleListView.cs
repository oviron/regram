//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Controls
{
    public partial class MultipleListView : ListView
    {
        protected override DependencyObject GetContainerForItemOverride()
        {
            return new MultipleListViewItem(this);
        }
    }

    public partial class MultipleListViewItem : TableListViewItem
    {
        private readonly ListViewBase _owner;
        private bool _selected;

        public MultipleListViewItem(ListViewBase owner)
        {
            DefaultStyleKey = typeof(MultipleListViewItem);

            _owner = owner;

            Connected += OnLoaded;
            RegisterPropertyChangedCallback(IsSelectedProperty, OnSelectedChanged);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // IsSelected may have changed before the container had a cell to show it.
            UpdateSelection(false);
        }

        private void OnSelectedChanged(DependencyObject sender, DependencyProperty dp)
        {
            UpdateSelection(IsConnected);
        }

        private void UpdateSelection(bool animate)
        {
            if (_selected != IsSelected && ContentTemplateRoot is IMultipleElement element)
            {
                _selected = IsSelected;
                element.UpdateState(_selected, animate, _owner.SelectionMode == ListViewSelectionMode.Multiple);
            }
        }
    }

    public interface IMultipleElement
    {
        void UpdateState(bool selected, bool animate, bool multiple);
    }
}
