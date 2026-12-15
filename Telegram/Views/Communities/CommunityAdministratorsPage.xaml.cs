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
using Telegram.Td.Api;
using Telegram.ViewModels.Communities;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace Telegram.Views.Communities
{
    public sealed partial class CommunityAdministratorsPage : HostedPage
    {
        public CommunityAdministratorsViewModel ViewModel => DataContext as CommunityAdministratorsViewModel;

        public CommunityAdministratorsPage()
        {
            InitializeComponent();
            Title = Strings.CommunityAdministrators;
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.Add();
        }

        private void OnItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is CommunityAdministrator administrator)
            {
                ViewModel.Edit(administrator);
            }
        }

        private Visibility ConvertPromoteMembers(Community community)
        {
            return community != null && community.CanPromoteMembers() ? Visibility.Visible : Visibility.Collapsed;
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
            else if (args.ItemContainer.ContentTemplateRoot is ProfileCell content && args.Item is CommunityAdministrator administrator)
            {
                var subtitle = administrator.Status is CommunityMemberStatusCreator
                    ? Strings.ChannelCreator
                    : Strings.ChannelAdmin;

                content.UpdateCommunityMember(ViewModel.ClientService, new MessageSenderUser(administrator.UserId), subtitle, args, OnContainerContentChanging);
            }
        }

        private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
        {
            if (ScrollingHost.ItemFromContainer(sender) is not CommunityAdministrator administrator || administrator.Status is not CommunityMemberStatusAdministrator { CanBeEdited: true })
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(ViewModel.Edit, administrator, Strings.EditAdminRights, Icons.ShieldStar);
            flyout.CreateFlyoutItem(ViewModel.Dismiss, administrator, Strings.ChannelRemoveUserAdmin, Icons.SubtractCircle, destructive: true);
            flyout.ShowAt(sender, args);
        }
    }
}
