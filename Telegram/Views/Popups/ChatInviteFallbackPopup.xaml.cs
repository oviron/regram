//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Controls.Media;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views.Popups
{
    public sealed partial class ChatInviteFallbackPopup : ModalPopup
    {
        private readonly IClientService _clientService;
        private readonly string _inviteLink;

        public ChatInviteFallbackPopup(IClientService clientService, long chatId, Vector<FailedToAddMember> members)
        {
            InitializeComponent();

            var chat = clientService.GetChat(chatId);
            var channel = chat.Type is ChatTypeSupergroup { IsChannel: true };
            var users = clientService.GetUsers(members.Select(x => x.UserId)).ToList();

            ScrollingHost.ItemsSource = users;

            _clientService = clientService;
            _inviteLink = GetInviteLink(chat);

            string message;

            if (_inviteLink != null)
            {
                Title = Strings.ChannelInviteViaLink;
                message = users.Count == 1
                    ? string.Format(channel ? Strings.InviteChannelRestrictedUsersOne : Strings.InviteRestrictedUsersOne, users[0].FullName())
                    : Locale.Declension(channel ? Strings.R.InviteChannelRestrictedUsers : Strings.R.InviteRestrictedUsers, users.Count);

                PrimaryButtonText = Strings.SendInviteLink;
                SecondaryButtonText = Strings.ActionSkip;

                ScrollingHost.SelectionMode = ListViewSelectionMode.Multiple;
                ScrollingHost.SelectAll();
            }
            else
            {
                Title = Strings.ChannelInviteViaLinkRestricted;
                message = users.Count == 1
                    ? string.Format(channel ? Strings.InviteChannelRestrictedUsers2One : Strings.InviteRestrictedUsers2One, users[0].FullName())
                    : Locale.Declension(channel ? Strings.R.InviteChannelRestrictedUsers2 : Strings.R.InviteRestrictedUsers2, users.Count);

                PrimaryButtonText = Strings.Close;
                SecondaryButtonText = string.Empty;

                ScrollingHost.SelectionMode = ListViewSelectionMode.None;
            }

            TextBlockHelper.SetMarkdown(MessageLabel, message);
        }

        /// <summary>
        /// For people who can't be called into a group call, but can be sent the link to it.
        /// </summary>
        public ChatInviteFallbackPopup(IClientService clientService, IList<User> users, string inviteLink)
        {
            InitializeComponent();

            _clientService = clientService;
            _inviteLink = inviteLink;

            Title = Strings.CallInviteViaLinkTitle;
            PrimaryButtonText = Strings.SendInviteLink;
            SecondaryButtonText = Strings.ActionSkip;

            ScrollingHost.ItemsSource = users;
            ScrollingHost.SelectAll();

            TextBlockHelper.SetMarkdown(MessageLabel, users.Count == 1
                ? string.Format(Strings.InviteCallRestrictedUsersOne, users[0].FullName())
                : Locale.Declension(Strings.R.InviteCallRestrictedUsers, users.Count));
        }

        private string GetInviteLink(Chat chat)
        {
            if (_clientService.TryGetSupergroupFull(chat, out var supergroup))
            {
                return supergroup.InviteLink?.InviteLink;
            }
            else if (_clientService.TryGetBasicGroupFull(chat, out var basicGroup))
            {
                return basicGroup.InviteLink?.InviteLink;
            }

            return null;
        }

        private async void OnPrimaryButtonClick(ModalPopup sender, ModalPopupButtonClickEventArgs args)
        {
            if (_inviteLink == null)
            {
                return;
            }

            // Both read now: the popup is gone by the time the messages are sent.
            var users = ScrollingHost.SelectedItems.OfType<User>().ToList();
            var xamlRoot = XamlRoot;

            var deferral = args.GetDeferral();

            var starCounts = new long[users.Count];
            var responses = await Task.WhenAll(users.Select(x => _clientService.SendAsync(new CanSendMessageToUser(x.Id, false))));

            for (int i = 0; i < responses.Length; i++)
            {
                if (responses[i] is CanSendMessageToUserResultUserHasPaidMessages paidMessages)
                {
                    starCounts[i] = paidMessages.OutgoingPaidMessageStarCount;
                }
            }

            var confirm = await ConfirmPaidMessagesAsync(starCounts);

            args.Cancel = !confirm;
            deferral.Complete();

            if (confirm)
            {
                await SendInviteLinkAsync(xamlRoot, users, starCounts);
            }
        }

        private async Task<bool> ConfirmPaidMessagesAsync(long[] starCounts)
        {
            var starCount = starCounts.Sum();
            if (starCount == 0)
            {
                return true;
            }

            var chatCount = starCounts.Count(x => x > 0);

            var message1 = Locale.Declension(Strings.R.MessageLockedStarsConfirmMessageMulti1, chatCount);
            var message3 = Locale.Declension(Strings.R.MessageLockedStarsConfirmMessageMulti2Messages, chatCount);
            var message2 = Locale.Declension(Strings.R.MessageLockedStarsConfirmMessageMulti2, starCount, message3);

            var confirm = await MessagePopup.ShowNestedAsync(XamlRoot, string.Format("{0} {1}", message1, message2), Strings.MessageLockedStarsConfirmTitle, Icons.Premium16 + Icons.Spacing + starCount.ToString("N0"), Strings.Cancel, requestedTheme: RequestedTheme);
            return confirm == ModalPopupResult.Primary;
        }

        private async Task SendInviteLinkAsync(XamlRoot xamlRoot, IList<User> users, long[] starCounts)
        {
            var sent = new List<User>();

            for (int i = 0; i < users.Count; i++)
            {
                var response = await _clientService.SendAsync(new CreatePrivateChat(users[i].Id, false));
                if (response is Chat chat)
                {
                    var options = starCounts[i] > 0
                        ? new MessageSendOptions(null, false, false, starCounts[i], false, null, 0, 0, false)
                        : null;

                    response = await _clientService.SendAsync(new SendMessage(chat.Id, null, null, options, new InputMessageText(_inviteLink.AsFormattedText(), null, false)));
                }

                if (response is Message)
                {
                    sent.Add(users[i]);
                }
                else if (response is Error error)
                {
                    ToastPopup.ShowError(xamlRoot, error);
                }
            }

            if (sent.Count > 0)
            {
                ToastPopup.Show(xamlRoot, sent.Count == 1
                    ? string.Format(Strings.InviteLinkSentSingle, sent[0].FullName())
                    : Locale.Declension(Strings.R.InviteLinkSent, sent.Count), ToastPopupIcon.Success);
            }
        }

        private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            IsPrimaryButtonEnabled = ScrollingHost.SelectionMode == ListViewSelectionMode.Multiple
                && ScrollingHost.SelectedItems.Count > 0;
        }

        #region Recycle

        private void OnChoosingItemContainer(ListViewBase sender, ChoosingItemContainerEventArgs args)
        {
            if (args.ItemContainer == null)
            {
                args.ItemContainer = new MultipleListViewItem(sender);
                args.ItemContainer.Style = sender.ItemContainerStyle;
                args.ItemContainer.ContentTemplate = sender.ItemTemplate;
            }

            args.IsContainerPrepared = true;
        }

        private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue)
            {
                return;
            }
            else if (args.ItemContainer.ContentTemplateRoot is ChatShareCell content)
            {
                content.UpdateState(args.ItemContainer.IsSelected, false, true);
                content.UpdateUser(_clientService, args, OnContainerContentChanging);
            }
        }

        #endregion
    }
}
