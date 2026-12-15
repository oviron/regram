//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Controls.Media;
using Telegram.Converters;
using Telegram.Navigation;
using Telegram.Td.Api;
using Telegram.ViewModels.Communities;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace Telegram.Views.Communities
{
    public sealed partial class CommunityBannedPage : HostedPage, ISearchablePage
    {
        public CommunityBannedViewModel ViewModel => DataContext as CommunityBannedViewModel;

        public CommunityBannedPage()
        {
            InitializeComponent();
            Title = Strings.CommunityRemovedUsers;
        }

        public void Search()
        {
            SearchField.StartBringIntoView();
            SearchField.Focus(FocusState.Keyboard);
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.Add();
        }

        private void OnItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is CommunityBannedMember member)
            {
                ViewModel.Open(member);
            }
        }

        private void OnChoosingItemContainer(ListViewBase sender, ChoosingItemContainerEventArgs args)
        {
            if (args.ItemContainer == null)
            {
                args.ItemContainer = new TableListViewItem();
                args.ItemContainer.Style = sender.ItemContainerStyle;
                args.ItemContainer.ContentTemplate = sender.ItemTemplate;
                args.ItemContainer.ContextRequested += OnContextRequested;
            }

            args.IsContainerPrepared = true;
        }

        private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue)
            {
                return;
            }
            else if (args.ItemContainer.ContentTemplateRoot is ProfileCell content && args.Item is CommunityBannedMember member)
            {
                content.UpdateCommunityMember(ViewModel.ClientService, member.MemberId, ConvertSubtitle(member), args, OnContainerContentChanging);
            }
        }

        private string ConvertSubtitle(CommunityBannedMember member)
        {
            var date = Formatter.DateExtended(member.BanDate);

            if (ViewModel.ClientService.TryGetUser(member.BannedByUserId, out User user))
            {
                return string.Format(Strings.UserRemovedBy, user.FullName()) + ", " + date;
            }

            return date;
        }

        private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
        {
            if (ScrollingHost.ItemFromContainer(sender) is not CommunityBannedMember member)
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(ViewModel.Unban, member, Strings.ChannelDeleteFromList, Icons.Delete, destructive: true);
            flyout.ShowAt(sender, args);
        }
    }
}
