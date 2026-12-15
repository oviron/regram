//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Converters;
using Telegram.Td.Api;
using Telegram.ViewModels.Communities;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;

namespace Telegram.Views.Popups
{
    public sealed partial class CommunityRequestsPopup : ModalPopup
    {
        public CommunityRequestsViewModel ViewModel => DataContext as CommunityRequestsViewModel;

        public CommunityRequestsPopup()
        {
            InitializeComponent();

            Title = Strings.CommunityPendingRequestsTitle;
        }

        private void OnPrimaryButtonClick(ModalPopup sender, ModalPopupButtonClickEventArgs args)
        {
            args.Cancel = true;
            ViewModel.ProcessAll(true);
        }

        private void OnSecondaryButtonClick(ModalPopup sender, ModalPopupButtonClickEventArgs args)
        {
            args.Cancel = true;
            ViewModel.ProcessAll(false);
        }

        #region Binding

        private string ConvertPrimaryButtonText(int totalCount)
        {
            return totalCount > 1 ? Strings.CommunityPendingRequestAddAll : string.Empty;
        }

        private string ConvertSecondaryButtonText(int totalCount)
        {
            return totalCount > 1 ? Strings.CommunityPendingRequestDeclineAll : string.Empty;
        }

        private Visibility ConvertHeaderVisibility(int totalCount)
        {
            return totalCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private string ConvertHeader(int totalCount)
        {
            return Locale.Declension(Strings.R.CommunityPendingRequestsSuggestedHeader, totalCount);
        }

        private string ConvertInfo(Community community)
        {
            return community != null && community.CanBanMembers()
                ? Strings.CommunityPendingRequestsInfo
                : Strings.CommunityPendingRequestsInfoNoChange;
        }

        #endregion

        private void OnSettingsClick(object sender, TextUrlClickEventArgs e)
        {
            ViewModel.OpenSettings();
        }

        private void OnItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is CommunityAddChatRequest request)
            {
                ViewModel.Open(request);
            }
        }

        private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue)
            {
                return;
            }

            var clientService = ViewModel.ClientService;

            if (args.ItemContainer.ContentTemplateRoot is not Grid content || args.Item is not CommunityAddChatRequest request || !clientService.TryGetChat(request.ChatId, out Chat chat))
            {
                return;
            }

            var photos = content.Children[0] as Grid;
            var photo = photos.Children[0] as ProfilePicture;
            var senderBadge = photos.Children[1] as Border;
            var senderPhoto = senderBadge.Child as ProfilePicture;
            var labels = content.Children[1] as Grid;
            var senderButton = labels.Children[0] as HyperlinkButton;
            var senderLabel = senderButton.Content as TextBlock;
            var time = labels.Children[1] as TextBlock;
            var title = labels.Children[2] as TextBlock;
            var hidden = content.Children[2] as StackPanel;
            var buttons = content.Children[3] as StackPanel;
            var add = buttons.Children[0] as Button;
            var decline = buttons.Children[1] as Button;

            senderButton.Tag = request;
            add.Tag = request;
            decline.Tag = request;

            photo.Source = clientService.TryGetUser(chat, out User bot)
                ? ProfilePictureSource.User(clientService, bot)
                : ProfilePictureSource.Chat(clientService, chat);

            title.Text = chat.Title;
            time.Text = Formatter.DateExtended(request.Date);
            hidden.Visibility = request.IsHidden ? Visibility.Visible : Visibility.Collapsed;

            var name = chat.Title;
            var suggested = CommunityHelper.IsBot(chat.Type)
                ? Strings.CommunityPendingRequestSuggestedBot
                : CommunityHelper.IsChannel(chat.Type)
                ? Strings.CommunityPendingRequestSuggestedChannel
                : Strings.CommunityPendingRequestSuggestedGroup;

            if (clientService.TryGetUser(request.SenderUserId, out User user))
            {
                var label = SetSender(senderLabel, suggested, user.FullName(true));

                senderPhoto.Source = ProfilePictureSource.User(clientService, user);
                senderBadge.Visibility = Visibility.Visible;
                senderButton.Visibility = Visibility.Visible;

                AutomationProperties.SetName(senderButton, label);

                name += ", " + label;
            }
            else
            {
                senderBadge.Visibility = Visibility.Collapsed;
                senderButton.Visibility = Visibility.Collapsed;
            }

            if (request.IsHidden)
            {
                name += ", " + Strings.CommunityPendingRequestOnlyVisibleToMembers;
            }

            // Every row repeats the same two labels, so the name is the only thing telling a
            // screen reader which request a button belongs to.
            AutomationProperties.SetName(args.ItemContainer, name + ", " + Formatter.LongDateAt(request.Date));
            AutomationProperties.SetName(add, Strings.Add + ", " + chat.Title);
            AutomationProperties.SetName(decline, Strings.Decline + ", " + chat.Title);

            args.Handled = true;
        }

        // The name is colored rather than bold, so the string is split around it here.
        private static string SetSender(TextBlock label, string format, string name)
        {
            format = format.Replace("**", string.Empty);

            var prefix = string.Empty;
            var suffix = string.Empty;

            var index = format.IndexOf("{0}", StringComparison.Ordinal);
            if (index >= 0)
            {
                prefix = format.Substring(0, index);
                suffix = format.Substring(index + 3);
            }

            SetText(label.Inlines[0], prefix);
            SetText(label.Inlines[1], name);
            SetText(label.Inlines[2], suffix);

            return prefix + name + suffix;
        }

        private static void SetText(Inline inline, string text)
        {
            if (inline is Run run)
            {
                run.Text = text;
            }
        }

        private void Sender_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: CommunityAddChatRequest request })
            {
                ViewModel.OpenSender(request);
            }
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            Process(sender, true);
        }

        private void Decline_Click(object sender, RoutedEventArgs e)
        {
            Process(sender, false);
        }

        private void Process(object sender, bool approve)
        {
            if (sender is FrameworkElement { Tag: CommunityAddChatRequest request })
            {
                // The row is about to go, and the focus with it.
                var index = ViewModel.Items.IndexOf(request);
                var neighbor = ScrollingHost.ContainerFromIndex(index + 1) as Control
                    ?? ScrollingHost.ContainerFromIndex(index - 1) as Control;

                neighbor?.Focus(FocusState.Programmatic);

                ViewModel.Process(request, approve);
            }
        }
    }
}
