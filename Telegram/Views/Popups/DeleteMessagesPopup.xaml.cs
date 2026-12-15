//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Converters;
using Telegram.Services;
using Telegram.Td;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.Supergroups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;

namespace Telegram.Views.Popups
{
    public sealed partial class DeleteMessagesPopup : ModalPopup
    {
        public SupergroupEditRestrictedViewModel ViewModel => DataContext as SupergroupEditRestrictedViewModel;

        private readonly IClientService _clientService;
        private readonly List<MessageSender> _senders;

        private readonly int _messagesCount;
        private int _deleteAllCount;

        private bool _updatingDeleteAll;

        private IList<MessageSender> _reportSpam;
        private IList<MessageSender> _deleteAllMessages;
        private IList<MessageSender> _deleteAllReactions;
        private IList<MessageSender> _banUser;

        private Task<CommunityMemberChats> _communityChats;
        private bool _confirming;

        public DeleteMessagesPopup(IClientService clientService, Chat chat, MessageTopic topic, IList<MessageWithOwner> messages, IDictionary<MessageId, MessageProperties> properties)
        {
            Theme.AddCheckBoxPalette(this, Windows.UI.Color.FromArgb(0xFF, 0xD1, 0x34, 0x38));

            InitializeComponent();

            DataContext = clientService.Session.Resolve<SupergroupEditRestrictedViewModel>();

            Title = messages.Count == 1
                ? topic is not MessageTopicSavedMessages ? Strings.DeleteSingleMessagesTitle : Strings.UnsaveSingleMessagesTitle
                : string.Format(topic is not MessageTopicSavedMessages ? Strings.DeleteMessagesTitle : Strings.UnsaveMessagesTitle, Locale.Declension(Strings.R.messages, messages.Count));
            PrimaryButtonText = topic is not MessageTopicSavedMessages ? Strings.Delete : Strings.Remove;
            SecondaryButtonText = Strings.Cancel;

            var supergroup = clientService.GetSupergroup(chat);
            var senders = messages
                .Select(x => x.SenderId)
                .Distinct(new MessageSenderEqualityComparer())
                .Where(x => !x.IsUser(clientService.Options.MyId) && !x.IsChat(chat.Id))
                .ToList();

            if (senders.Count > 1 && supergroup?.IsChannel is false && supergroup?.IsDirectMessagesGroup is false)
            {
                ReportSpamCheck.Content = Strings.DeleteReportSpam;
                DeleteAllMessagesCheck.Content = Strings.DeleteAllMessagesFromUsers;
                DeleteAllReactionsCheck.Content = Strings.DeleteAllReactionsFromUsers;
                BanUserCheck.Content = Strings.DeleteBanUsers;

                ReportSpamCount.Text =
                    DeleteAllMessagesCount.Text =
                    DeleteAllReactionsCount.Text =
                    BanUserCount.Text = senders.Count.ToString();

                PermissionsToggle.Content = Strings.DeleteToggleRestrictUsers;

                BanUserRoot.Visibility = supergroup.CanRestrictMembers()
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            else if (senders.Count > 0 && supergroup?.IsChannel is false && supergroup?.IsDirectMessagesGroup is false)
            {
                ReportSpamExpander.IsExpandable =
                    BanUserExpander.IsExpandable = false;

                DeleteAllMessagesExpander.Visibility =
                    DeleteAllReactionsExpander.Visibility = Visibility.Collapsed;
                DeleteAllExpander.Visibility = Visibility.Visible;

                ReportSpamCheck.Content = Strings.DeleteReportSpam;
                DeleteAllText.Text = string.Format(Strings.DeleteAllFrom, clientService.GetTitle(senders[0]));
                DeleteAllCount.Text = "0/2";
                BanUserCheck.Content = string.Format(Strings.DeleteBan, clientService.GetTitle(senders[0]));

                ReportSpamCount.Visibility =
                    BanUserCount.Visibility = Visibility.Collapsed;

                ReportSpamIcon.Visibility =
                    BanUserIcon.Visibility = Visibility.Collapsed;

                ReportSpamExpander.Margin =
                    BanUserExpander.Margin = new Thickness(0, 0, -72, 0);

                PermissionsToggle.Content = Strings.DeleteToggleRestrictUser;

                BanUserRoot.Visibility = supergroup.CanRestrictMembers()
                    ? Visibility.Visible
                    : Visibility.Collapsed;

                _messagesCount = messages.Count;
                clientService.Send(new SearchChatMessages(chat.Id, null, string.Empty, senders[0], 0, 0, 1, null), result =>
                {
                    if (result is FoundChatMessages found)
                    {
                        _deleteAllCount = found.TotalCount;
                    }
                });
            }
            else
            {
                AdditionalRoot.Visibility = Visibility.Collapsed;
                BasicRoot.Visibility = Visibility.Visible;

                RevokeCheck.Visibility = Visibility.Collapsed;

                var mapped = messages.ToDictionary(x => new MessageId(x));
                var scheduled = messages.Any(x => x.SchedulingState != null);

                var canBeDeletedForAllUsers = properties.Values.All(x => x.CanBeDeletedForAllUsers) && !scheduled;
                var canBeDeletedOnlyForSelf = properties.Values.All(x => x.CanBeDeletedOnlyForSelf);
                var anyCanBeDeletedForAllUsers = properties.Any(x => mapped[x.Key].IsOutgoing && x.Value.CanBeDeletedForAllUsers) && !scheduled;

                if (topic is MessageTopicSavedMessages)
                {
                    TextBlockHelper.SetMarkdown(Message, messages.Count == 1
                        ? Strings.AreYouSureUnsaveSingleMessage
                        : Strings.AreYouSureUnsaveFewMessages);
                }
                else if (chat.Type is ChatTypePrivate or ChatTypeBasicGroup)
                {
                    if (anyCanBeDeletedForAllUsers && !canBeDeletedForAllUsers && chat.LastMessage?.Content is not MessageContactRegistered)
                    {
                        User user = null;
                        TextBlockHelper.SetMarkdown(Message, chat.Type is ChatTypePrivate && clientService.TryGetUser(chat, out user)
                            ? string.Format(Strings.DeleteMessagesText, Locale.Declension(Strings.R.messages, messages.Count), user.FirstName)
                            : string.Format(Strings.DeleteMessagesTextGroup, Locale.Declension(Strings.R.messages, messages.Count)));

                        if (user?.Type is not UserTypeBot)
                        {
                            RevokeCheck.IsChecked = true;
                            RevokeCheck.Visibility = Visibility.Visible;
                            RevokeCheck.Content = Strings.DeleteMessagesOption;
                        }
                    }
                    else
                    {
                        User user = clientService.GetUser(chat);
                        TextBlockHelper.SetMarkdown(Message, messages.Count == 1
                            ? Strings.AreYouSureDeleteSingleMessage
                            : Strings.AreYouSureDeleteFewMessages);

                        if (canBeDeletedForAllUsers && chat.LastMessage?.Content is not MessageContactRegistered && user?.Type is not UserTypeBot)
                        {
                            RevokeCheck.IsChecked = true;
                            RevokeCheck.Visibility = Visibility.Visible;
                            RevokeCheck.Content = chat.Type is ChatTypePrivate && user != null
                                ? string.Format(Strings.DeleteMessagesOptionAlso, user.FirstName)
                                : Strings.DeleteForAll;
                        }
                    }
                }
                else if (chat.Type is ChatTypeSupergroup super && !super.IsChannel)
                {
                    TextBlockHelper.SetMarkdown(Message, messages.Count == 1
                        ? Strings.AreYouSureDeleteSingleMessageMega
                        : Strings.AreYouSureDeleteFewMessagesMega);
                }
                else
                {
                    var now = DateTime.Now.ToUnixTimeSeconds();
                    var paid = messages.FirstOrDefault(x => (x.IsPaidStarSuggestedPost || x.IsPaidGramSuggestedPost) && now < (int)clientService.Options.SuggestedPostLifetimeMin + x.GetDate());

                    if (paid != null && paid.IsPaidStarSuggestedPost)
                    {
                        Title = Strings.SuggestionStarsWillBeLost;
                        TextBlockHelper.SetMarkdown(Message, string.Format(Strings.SuggestionStarsWillBeLostInfo, (clientService.Options.SuggestedPostLifetimeMin / 3600.0).ToString("N0")));

                        PrimaryButtonText = Strings.SuggestionStarsWillBeLostDelete;
                    }
                    else if (paid != null && paid.IsPaidGramSuggestedPost)
                    {
                        Title = Strings.SuggestionTONWillBeLost;
                        TextBlockHelper.SetMarkdown(Message, string.Format(Strings.SuggestionTONWillBeLostInfo, (clientService.Options.SuggestedPostLifetimeMin / 3600.0).ToString("N0")));

                        PrimaryButtonText = Strings.SuggestionStarsWillBeLostDelete;
                    }
                    else if (messages.Count == 1 && messages[0].Content is MessageGiveaway giveaway)
                    {
                        Title = Strings.BoostingGiveawayDeleteMsgTitle;
                        TextBlockHelper.SetMarkdown(Message, string.Format(Strings.BoostingGiveawayDeleteMsgText, Formatter.DateAt(giveaway.Parameters.WinnersSelectionDate)));
                    }
                    else
                    {
                        TextBlockHelper.SetMarkdown(Message, messages.Count == 1
                            ? Strings.AreYouSureDeleteSingleMessage
                            : Strings.AreYouSureDeleteFewMessages);
                    }
                }
            }

            _clientService = clientService;
            _senders = senders;

            _reportSpam = Array.Empty<MessageSender>();
            _deleteAllMessages = Array.Empty<MessageSender>();
            _deleteAllReactions = Array.Empty<MessageSender>();
            _banUser = Array.Empty<MessageSender>();

            ViewModel.CanSendBasicMessages = chat.Permissions.CanSendBasicMessages;
            ViewModel.CanSendPhotos = chat.Permissions.CanSendPhotos;
            ViewModel.CanSendVideos = chat.Permissions.CanSendVideos;
            ViewModel.CanSendOtherMessages = chat.Permissions.CanSendOtherMessages;
            ViewModel.CanSendAudios = chat.Permissions.CanSendAudios;
            ViewModel.CanSendDocuments = chat.Permissions.CanSendDocuments;
            ViewModel.CanSendVoiceNotes = chat.Permissions.CanSendVoiceNotes;
            ViewModel.CanSendVideoNotes = chat.Permissions.CanSendVideoNotes;
            ViewModel.CanSendPolls = chat.Permissions.CanSendPolls;
            ViewModel.CanAddLinkPreviews = chat.Permissions.CanAddLinkPreviews;
            ViewModel.CanReactToMessages = chat.Permissions.CanReactToMessages;
            ViewModel.CanInviteUsers = chat.Permissions.CanInviteUsers;
            ViewModel.CanPinMessages = chat.Permissions.CanPinMessages;
            ViewModel.CanChangeInfo = chat.Permissions.CanChangeInfo;
            ViewModel.CanEditTag = chat.Permissions.CanEditTag;

            CanSendBasicMessages.IsEnabled = chat.Permissions.CanSendBasicMessages;
            CanSendPhotos.IsEnabled = chat.Permissions.CanSendPhotos;
            CanSendVideos.IsEnabled = chat.Permissions.CanSendVideos;
            CanSendOtherMessages.IsEnabled = chat.Permissions.CanSendOtherMessages;
            CanSendAudios.IsEnabled = chat.Permissions.CanSendAudios;
            CanSendDocuments.IsEnabled = chat.Permissions.CanSendDocuments;
            CanSendVoiceNotes.IsEnabled = chat.Permissions.CanSendVoiceNotes;
            CanSendVideoNotes.IsEnabled = chat.Permissions.CanSendVideoNotes;
            CanSendPolls.IsEnabled = chat.Permissions.CanSendPolls;
            CanAddLinkPreviews.IsEnabled = chat.Permissions.CanAddLinkPreviews;
            CanReactToMessages.IsEnabled = chat.Permissions.CanReactToMessages;
            CanInviteUsers.IsEnabled = chat.Permissions.CanInviteUsers;
            CanPinMessages.IsEnabled = chat.Permissions.CanPinMessages;
            CanChangeInfo.IsEnabled = chat.Permissions.CanChangeInfo;

            UpdatePermissions();

            // A member may own chats in the community, and banning them takes those out of it.
            if (senders.Count == 1
                && AdditionalRoot.Visibility == Visibility.Visible
                && clientService.TryGetCommunity(chat, out Community community)
                && community.CanBanMembers()
                && community.CanEditChatList())
            {
                CommunityId = community.Id;
                BanFromCommunityRoot.Visibility = Visibility.Visible;

                _communityChats = GetCommunityChatsAsync();
                UpdateCommunityChats();
            }
        }

        public DeleteMessagesPopup(IClientService clientService, GroupCall groupCall, GroupCallMessage message)
        {
            InitializeComponent();

            DataContext = clientService.Session.Resolve<SupergroupEditRestrictedViewModel>();

            Title = Strings.DeleteSingleMessagesTitle;
            PrimaryButtonText = Strings.Delete;
            SecondaryButtonText = Strings.Cancel;

            if (groupCall.CanDeleteMessages)
            {
                ReportSpamCheck.Content = Strings.DeleteReportSpam;
                DeleteAllMessagesCheck.Content = string.Format(Strings.DeleteAllFrom, clientService.GetTitle(message.SenderId));
                BanUserCheck.Content = string.Format(Strings.DeleteBan, clientService.GetTitle(message.SenderId));

                DeleteAllReactionsExpander.Visibility = Visibility.Collapsed;

                ReportSpamCount.Visibility =
                    DeleteAllMessagesCount.Visibility =
                    DeleteAllReactionsCount.Visibility = Visibility.Collapsed;
                BanUserCount.Visibility = Visibility.Collapsed;

                ReportSpamIcon.Visibility =
                    DeleteAllMessagesIcon.Visibility =
                    DeleteAllReactionsIcon.Visibility =
                    BanUserIcon.Visibility = Visibility.Collapsed;

                ReportSpamExpander.Margin =
                    DeleteAllMessagesExpander.Margin =
                    DeleteAllReactionsExpander.Margin =
                    BanUserExpander.Margin = new Thickness(0, 0, -72, 0);

                PermissionsToggle.Content = Strings.DeleteToggleRestrictUser;

                BanUserRoot.Visibility = Visibility.Collapsed;

                _messagesCount = 0;
            }
            else
            {
                AdditionalRoot.Visibility = Visibility.Collapsed;
                BasicRoot.Visibility = Visibility.Visible;

                RevokeCheck.Visibility = Visibility.Collapsed;

                TextBlockHelper.SetMarkdown(Message, Strings.AreYouSureDeleteSingleMessage);
            }

            _clientService = clientService;
            _senders = [message.SenderId];

            _reportSpam = Array.Empty<MessageSender>();
            _deleteAllMessages = Array.Empty<MessageSender>();
            _deleteAllReactions = Array.Empty<MessageSender>();
            _banUser = Array.Empty<MessageSender>();
        }

        #region Binding

        private string ConvertCanSendCount(int count)
        {
            return $"{count}/10";
        }

        #endregion

        public bool Revoke
        {
            get => RevokeCheck.IsChecked ?? false;
            set => RevokeCheck.IsChecked = value;
        }

        public IList<MessageSender> BanUser => _banUser;

        public IList<MessageSender> BanFromCommunity => BanFromCommunityCheck.IsChecked == true
                    ? _senders
                    : Array.Empty<MessageSender>();

        public long CommunityId { get; }

        public IList<MessageSender> ReportSpam => _reportSpam;

        public IList<MessageSender> DeleteAllMessages => _deleteAllMessages;

        public IList<MessageSender> DeleteAllReactions => _deleteAllReactions;

        public ChatMemberStatus SelectedStatus => PermissionsPanel.Visibility == Visibility.Collapsed
                    ? new ChatMemberStatusBanned()
                    : ViewModel.SelectedStatus;

        private async Task<CommunityMemberChats> GetCommunityChatsAsync()
        {
            var response = await _clientService.SendAsync(new GetCommunityMemberChats(CommunityId, _senders[0]));
            return response as CommunityMemberChats;
        }

        private async void UpdateCommunityChats()
        {
            var chats = await _communityChats;
            if (chats == null || chats.JoinedChatIds.Count == 0)
            {
                return;
            }

            var formatted = ClientEx.ParseMarkdown(Locale.Declension(Strings.R.CommunityBanFromCommunityInfo, chats.JoinedChatIds.Count));
            var text = formatted.Text;

            var offset = 0;
            var length = text.Length;

            if (formatted.Entities.Count > 0)
            {
                offset = formatted.Entities[0].Offset;
                length = formatted.Entities[0].Length;
            }

            var hyperlink = new Hyperlink();
            hyperlink.Inlines.Add(new Run { Text = text.Substring(offset, length) });
            hyperlink.UnderlineStyle = UnderlineStyle.None;
            hyperlink.Click += CommunityChats_Click;

            BanFromCommunityInfo.Inlines.Add(new Run { Text = text.Substring(0, offset) });
            BanFromCommunityInfo.Inlines.Add(hyperlink);
            BanFromCommunityInfo.Inlines.Add(new Run { Text = text.Substring(offset + length) });
            BanFromCommunityInfo.Visibility = Visibility.Visible;
        }

        private async void CommunityChats_Click(Hyperlink sender, HyperlinkClickEventArgs args)
        {
            var chats = await _communityChats;
            var popup = new CommunityBanPopup(_clientService, _senders[0], chats.JoinedChatIds, CommunityBanMode.Joined);

            await popup.ShowAsync(XamlRoot);
        }

        private async void OnPrimaryButtonClick(ModalPopup sender, ModalPopupButtonClickEventArgs args)
        {
            if (BanFromCommunityCheck.IsChecked != true)
            {
                return;
            }

            // The buttons stay live while the deferral is pending.
            if (_confirming)
            {
                args.Cancel = true;
                return;
            }

            _confirming = true;

            var deferral = args.GetDeferral();

            var chats = await _communityChats;
            if (chats?.OwnedChatIds.Count > 0)
            {
                var popup = new CommunityBanPopup(_clientService, _senders[0], chats.OwnedChatIds, CommunityBanMode.ConfirmOwned);

                var confirm = await popup.ShowAsync(XamlRoot);
                args.Cancel = confirm != ModalPopupResult.Primary;
            }

            _confirming = false;
            deferral.Complete();
        }

        private void ReportSpam_Expanded(object sender, EventArgs e)
        {
            Populate(ReportSpamRoot, _reportSpam, ReportSpam_Checked);
        }

        private void DeleteAllMessages_Expanded(object sender, EventArgs e)
        {
            Populate(DeleteAllMessagesRoot, _deleteAllMessages, DeleteAllMessages_Checked);
        }

        private void DeleteAllReactions_Expanded(object sender, EventArgs e)
        {
            Populate(DeleteAllReactionsRoot, _deleteAllReactions, DeleteAllReactions_Checked);
        }

        private void BanUser_Expanded(object sender, EventArgs e)
        {
            Populate(BanUserRoot, _banUser, BanUser_Checked);
        }

        private void Populate(StackPanel root, IList<MessageSender> senders, RoutedEventHandler handler)
        {
            if (root.Children.Count > 0)
            {
                return;
            }

            foreach (var sender in _senders)
            {
                var photo = new ProfilePicture
                {
                    Size = 28,
                    Margin = new Thickness(0, -4, 8, 0),
                };

                photo.Source = ProfilePictureSource.MessageSender(_clientService, sender);

                var title = new TextBlock
                {
                    Text = _clientService.GetTitle(sender)
                };

                Grid.SetColumn(title, 1);

                var content = new Grid();
                content.ColumnDefinitions.Add(1, GridUnitType.Auto);
                content.ColumnDefinitions.Add(1, GridUnitType.Star);
                content.Children.Add(photo);
                content.Children.Add(title);

                var selector = new CheckBox
                {
                    Tag = sender,
                    Content = content,
                    IsChecked = senders.Contains(sender)
                };

                selector.Checked += handler;
                selector.Unchecked += handler;

                root.Children.Add(selector);
            }
        }

        private void ReportSpam_Checked(object sender, RoutedEventArgs e)
        {
            if ((CheckBox)sender == ReportSpamCheck)
            {
                _reportSpam = Toggle(ReportSpamCheck.IsChecked == true, ReportSpamRoot, ReportSpamCount, ReportSpam_Checked);
            }
            else
            {
                _reportSpam = UpdateSelection(ReportSpamRoot, ReportSpamCount, ReportSpamCheck, ReportSpam_Checked);
            }
        }

        private void DeleteAllMessages_Checked(object sender, RoutedEventArgs e)
        {
            if ((CheckBox)sender == DeleteAllMessagesCheck)
            {
                _deleteAllMessages = Toggle(DeleteAllMessagesCheck.IsChecked == true, DeleteAllMessagesRoot, DeleteAllMessagesCount, DeleteAllMessages_Checked);
            }
            else
            {
                _deleteAllMessages = UpdateSelection(DeleteAllMessagesRoot, DeleteAllMessagesCount, DeleteAllMessagesCheck, DeleteAllMessages_Checked);
            }

            UpdateTitle(DeleteAllMessagesCheck.IsChecked == true);
        }

        private void DeleteAll_Checked(object sender, RoutedEventArgs e)
        {
            if (_updatingDeleteAll)
            {
                return;
            }

            _updatingDeleteAll = true;
            DeleteAllMessagesItem.IsChecked =
                DeleteAllReactionsItem.IsChecked = DeleteAllCheck.IsChecked == true;
            _updatingDeleteAll = false;

            UpdateDeleteAll();
        }

        private void DeleteAllItem_Checked(object sender, RoutedEventArgs e)
        {
            if (_updatingDeleteAll)
            {
                return;
            }

            UpdateDeleteAll();
        }

        private void UpdateDeleteAll()
        {
            var messages = DeleteAllMessagesItem.IsChecked == true;
            var reactions = DeleteAllReactionsItem.IsChecked == true;
            var count = (messages ? 1 : 0) + (reactions ? 1 : 0);

            _deleteAllMessages = messages ? _senders.ToList() : Array.Empty<MessageSender>();
            _deleteAllReactions = reactions ? _senders.ToList() : Array.Empty<MessageSender>();

            DeleteAllCount.Text = $"{count}/2";

            _updatingDeleteAll = true;
            DeleteAllCheck.IsChecked = count == 2
                ? true
                : count == 0
                ? false
                : null;
            _updatingDeleteAll = false;

            UpdateTitle(messages);
        }

        private void UpdateTitle(bool deleteAllMessages)
        {
            if (_deleteAllCount > 0 && deleteAllMessages)
            {
                Title = string.Format(Strings.DeleteMessagesTitle, Locale.Declension(Strings.R.messages, _deleteAllCount));
            }
            else if (_messagesCount > 0)
            {
                Title = _messagesCount == 1
                    ? Strings.DeleteSingleMessagesTitle
                    : string.Format(Strings.DeleteMessagesTitle, Locale.Declension(Strings.R.messages, _messagesCount));
            }
        }

        private void DeleteAllReactions_Checked(object sender, RoutedEventArgs e)
        {
            if ((CheckBox)sender == DeleteAllReactionsCheck)
            {
                _deleteAllReactions = Toggle(DeleteAllReactionsCheck.IsChecked == true, DeleteAllReactionsRoot, DeleteAllReactionsCount, DeleteAllReactions_Checked);
            }
            else
            {
                _deleteAllReactions = UpdateSelection(DeleteAllReactionsRoot, DeleteAllReactionsCount, DeleteAllReactionsCheck, DeleteAllReactions_Checked);
            }
        }

        private void BanUser_Checked(object sender, RoutedEventArgs e)
        {
            if ((CheckBox)sender == BanUserCheck)
            {
                _banUser = Toggle(BanUserCheck.IsChecked == true, BanUserRoot, BanUserCount, BanUser_Checked);
            }
            else
            {
                _banUser = UpdateSelection(BanUserRoot, BanUserCount, BanUserCheck, BanUser_Checked);
            }

            UpdatePermissions();
        }

        private IList<MessageSender> Toggle(bool check, StackPanel root, AnimatedTextBlock count, RoutedEventHandler handler)
        {
            foreach (var child in root.Children)
            {
                if (child is CheckBox selector)
                {
                    selector.Checked -= handler;
                    selector.Unchecked -= handler;

                    selector.IsChecked = check;

                    selector.Checked += handler;
                    selector.Unchecked += handler;
                }
            }

            count.Text = _senders.Count.ToString();

            return check ? _senders.ToList() : Array.Empty<MessageSender>();
        }

        private IList<MessageSender> UpdateSelection(StackPanel root, AnimatedTextBlock count, CheckBox checkBox, RoutedEventHandler handler)
        {
            var totalCount = 0;
            var senders = new List<MessageSender>();

            foreach (var child in root.Children)
            {
                if (child is CheckBox selector && selector.Tag is MessageSender sender)
                {
                    if (selector.IsChecked == true)
                    {
                        totalCount++;
                        senders.Add(sender);
                    }
                }
            }

            count.Text = totalCount == 0
                ? _senders.Count.ToString()
                : totalCount.ToString();

            checkBox.Checked -= handler;
            checkBox.Unchecked -= handler;

            checkBox.IsChecked = totalCount == _senders.Count
                ? true
                : totalCount == 0
                ? false
                : null;

            checkBox.Checked += handler;
            checkBox.Unchecked += handler;

            return senders;
        }

        private void PermissionsToggle_Click(object sender, RoutedEventArgs e)
        {
            PermissionsPanel.Visibility = PermissionsPanel.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;

            UpdatePermissions();
        }

        private void UpdatePermissions()
        {
            PermissionsHeader.Text = _senders.Count == 1
                ? Strings.UserRestrictionsCanDo
                : Locale.Declension(Strings.R.UserRestrictionsCanDoUsers, _banUser.Count);

            PermissionsToggle.Content = PermissionsPanel.Visibility == Visibility.Visible
                ? _senders.Count == 1 ? Strings.DeleteToggleBanUser : Strings.DeleteToggleBanUsers
                : _senders.Count == 1 ? Strings.DeleteToggleRestrictUser : Strings.DeleteToggleRestrictUsers;

            BanUserCheck.Content = PermissionsPanel.Visibility == Visibility.Visible
                ? _senders.Count == 1 ? string.Format(Strings.DeleteRestrict, _clientService.GetTitle(_senders[0])) : Strings.DeleteRestrictUsers
                : _senders.Count == 1 ? string.Format(Strings.DeleteBan, _clientService.GetTitle(_senders[0])) : Strings.DeleteBanUsers;
        }
    }
}
