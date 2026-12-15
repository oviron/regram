//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Native.Calls;
using Telegram.Navigation.Services;
using Telegram.Services.Calls;
using Telegram.Services.Updates;
using Telegram.Td.Api;
using Telegram.Views.Calls.Popups;
using Windows.UI.Xaml.Controls;

namespace Telegram.Services
{
    public partial class VoipCoordinator
    {
        private readonly object _activeLock = new();
        private VoipCallBase _activeCall;

        public VoipCallBase ActiveCall
        {
            get
            {
                lock (_activeLock)
                {
                    return _activeCall;
                }
            }
        }

        #region Private

        /// <summary>
        /// Asks to end the call in progress, if any, and waits for it to end.
        /// </summary>
        /// <param name="source">What is about to start: a <see cref="User"/>, a <see cref="Chat"/>, an
        /// <see cref="InputGroupCall"/> to join, or the users to create a group call with.</param>
        /// <returns>True if the new call must not start.</returns>
        private async Task<bool> CheckActiveCallAsync(IClientService clientService, INavigationService navigation, object source)
        {
            // More than one round if another call takes the place of the one being asked about.
            while (true)
            {
                var activeCall = ActiveCall;
                if (activeCall == null)
                {
                    return false;
                }

                var same = await IsSameCallAsync(activeCall, clientService, source);
                if (same)
                {
                    if (activeCall is VoipCall { IsInvitation: true } invitation)
                    {
                        // Joining from the message that is ringing.
                        if (invitation.State is CallStatePending)
                        {
                            invitation.Accept(invitation.IsVideo);
                        }
                    }
                    else
                    {
                        activeCall.Show(navigation);
                    }

                    return true;
                }

                var activeName = await GetNameAsync(activeCall);
                var newName = await GetNameAsync(clientService, source);

                var message = activeCall switch
                {
                    VoipGroupCall { Chat: not null } => source is Chat
                        ? Strings.VoipOngoingChatAlert
                        : Strings.VoipOngoingChatAlert2,
                    VoipGroupCall => source is User
                        ? Strings.VoipOngoingConferenceChatAlert2
                        : Strings.VoipOngoingConferenceChatAlert,
                    _ => source is Chat
                        ? Strings.VoipOngoingAlert2
                        : Strings.VoipOngoingAlert
                };

                var title = activeCall is VoipGroupCall { Chat: not null }
                    ? Strings.VoipOngoingChatAlertTitle
                    : Strings.VoipOngoingAlertTitle;

                var confirm = await navigation.ShowPopupAsync(string.Format(message, activeName, newName), title, Strings.OK, Strings.Cancel);
                if (confirm != ModalPopupResult.Primary)
                {
                    return true;
                }

                var ended = await EndAsync(activeCall);
                if (ended is false)
                {
                    Logger.Error("The call in progress didn't end");
                    return true;
                }
            }
        }

        private async Task<bool> IsSameCallAsync(VoipCallBase activeCall, IClientService clientService, object source)
        {
            if (activeCall.ClientService != clientService)
            {
                return false;
            }

            if (activeCall is VoipCall { IsInvitation: true } invitation)
            {
                return source is InputGroupCallMessage ringing && IsRinging(clientService, ringing.ChatId, ringing.MessageId);
            }
            else if (activeCall is VoipCall privateCall)
            {
                return source is User user && user.Id == privateCall.UserId;
            }
            else if (activeCall is VoipGroupCall { Chat: not null } videoChat)
            {
                return source is Chat chat && chat.Id == videoChat.Chat.Id;
            }
            else if (activeCall is VoipGroupCall groupCall)
            {
                if (source is InputGroupCallLink link)
                {
                    var slug = GetSlug(link.Link);
                    return slug == GetSlug(groupCall.InviteLink)
                        || (groupCall.InputId is InputGroupCallLink joined && slug == GetSlug(joined.Link));
                }
                else if (source is InputGroupCallMessage message)
                {
                    if (groupCall.InputId is InputGroupCallMessage joined && joined.ChatId == message.ChatId && joined.MessageId == message.MessageId)
                    {
                        return true;
                    }

                    var response = await clientService.SendAsync(new GetMessage(message.ChatId, message.MessageId));
                    return response is Message { Content: MessageGroupCall content } && content.UniqueId == groupCall.UniqueId;
                }
            }

            return false;
        }

        // The same call can be t.me/call/slug and tg://call?slug=slug.
        private static string GetSlug(string link)
        {
            return string.IsNullOrEmpty(link)
                ? null
                : link.Substring(link.LastIndexOfAny(new[] { '/', '=' }) + 1);
        }

        private static async Task<string> GetNameAsync(VoipCallBase call)
        {
            if (call is VoipCall privateCall)
            {
                return privateCall.GetTitle();
            }
            else if (call is VoipGroupCall { Chat: null } groupCall)
            {
                var senders = new List<MessageSender>();

                var participants = await groupCall.Participants.GetParticipantsAsync(0, 3);
                foreach (var participant in participants.Participants)
                {
                    if (!participant.IsCurrentUser)
                    {
                        senders.Add(participant.ParticipantId);
                    }
                }

                if (senders.Count > 0)
                {
                    return GetNames(call.ClientService, senders, groupCall.ParticipantCount - 1);
                }

                foreach (var invitation in groupCall.Invitations.GetInvitations())
                {
                    if (invitation.IsCalling)
                    {
                        senders.Add(new MessageSenderUser(invitation.UserId));
                    }
                }

                return GetNames(call.ClientService, senders, senders.Count);
            }

            return await GetNameAsync(call.ClientService, (call as VoipGroupCall)?.Chat);
        }

        private static async Task<string> GetNameAsync(IClientService clientService, object source)
        {
            if (source is User user)
            {
                return user.FullName();
            }
            else if (source is Chat chat)
            {
                return clientService.GetTitle(chat);
            }
            else if (source is IList<long> userIds)
            {
                var senders = new List<MessageSender>(userIds.Count);

                foreach (var userId in userIds)
                {
                    senders.Add(new MessageSenderUser(userId));
                }

                return GetNames(clientService, senders, senders.Count);
            }
            else if (source is InputGroupCall groupCall)
            {
                var response = await clientService.SendAsync(new GetGroupCallParticipants(groupCall, 3));
                if (response is GroupCallParticipants participants)
                {
                    return GetNames(clientService, participants.ParticipantIds, participants.TotalCount);
                }
            }

            return Strings.ConferenceChat;
        }

        private static string GetNames(IClientService clientService, IReadOnlyList<MessageSender> senders, int totalCount)
        {
            if (senders.Count == 0)
            {
                return Strings.ConferenceChat;
            }

            var names = clientService.GetTitle(senders[0], true);
            var count = 1;

            if (senders.Count > 1)
            {
                names += ", " + clientService.GetTitle(senders[1], true);
                count = 2;
            }

            return totalCount > count
                ? names + " " + Locale.Declension(Strings.R.AndOther, totalCount - count)
                : names;
        }

        private const int EndTimeoutMs = 10000;

        // Completed whenever _activeCall changes, for whoever is waiting for a call to end.
        private TaskCompletionSource<bool> _activeCallChanged;

        // This method expects _activeLock to be locked
        private void SetActiveCall(VoipCallBase call)
        {
            _activeCall = call;

            _activeCallChanged?.TrySetResult(true);
            _activeCallChanged = null;
        }

        /// <summary>
        /// Ends the call and waits until it has. Starting another one before that would have it
        /// turned away as busy, or leave this one running with nothing to end it.
        /// </summary>
        private async Task<bool> EndAsync(VoipCallBase call)
        {
            Task changed;

            lock (_activeLock)
            {
                if (_activeCall != call)
                {
                    return true;
                }

                _activeCallChanged ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                changed = _activeCallChanged.Task;
            }

            call.Discard();

            var completed = await Task.WhenAny(changed, Task.Delay(EndTimeoutMs));
            return completed == changed;
        }

        private static void PublishActiveCall()
        {
            foreach (var aggregator in LifetimeService.Current.ResolveAll<IEventAggregator>())
            {
                aggregator.Publish(new UpdateActiveCall());
            }
        }

        public void StartPrivateCall(IClientService clientService, INavigationService navigation, Chat chat, bool video)
        {
            if (chat == null)
            {
                return;
            }

            if (clientService.TryGetUser(chat, out User user))
            {
                StartPrivateCall(clientService, navigation, user, video);
            }
        }

        public async void StartPrivateCall(IClientService clientService, INavigationService navigation, User user, bool video)
        {
            if (MediaDevicePermissions.IsUnsupported(navigation.XamlRoot))
            {
                return;
            }

            if (user == null)
            {
                return;
            }

            var activeCall = await CheckActiveCallAsync(clientService, navigation, user);
            if (activeCall)
            {
                return;
            }

            var fullInfo = clientService.GetUserFull(user.Id);
            if (fullInfo != null && fullInfo.HasPrivateCalls)
            {
                await navigation.ShowPopupAsync(string.Format(Strings.CallNotAvailable, user.FirstName), Strings.VoipFailed, Strings.OK);
                return;
            }

            var permissions = await MediaDevicePermissions.CheckAccessAsync(navigation.XamlRoot, video ? MediaDeviceAccess.AudioAndVideo : MediaDeviceAccess.Audio);
            if (permissions == false)
            {
                return;
            }

            var protocol = VoipManager.Protocol.ToTd();

            var response = await clientService.SendAsync(new CreateCall(user.Id, protocol, video));
            if (response is Error error)
            {
                if (error.Code == 400 && error.Message.Equals("PARTICIPANT_VERSION_OUTDATED"))
                {
                    var message = video
                        ? Strings.VoipPeerVideoOutdated
                        : Strings.VoipPeerOutdated;
                    await navigation.ShowPopupAsync(string.Format(message, user.FirstName), Strings.AppName, Strings.OK);
                }
                else if (error.Code == 400 && error.Message.Equals("USER_PRIVACY_RESTRICTED"))
                {
                    await navigation.ShowPopupAsync(string.Format(Strings.CallNotAvailable, user.FullName()), Strings.AppName, Strings.OK);
                }
            }
        }

        #endregion

        #region Group

        public async void JoinGroupCall(IClientService clientService, INavigationService navigation, InputGroupCall groupCall)
        {
            var xamlRoot = navigation.XamlRoot;

            var available = await CheckGroupCallAsync(clientService, navigation, groupCall);
            if (available)
            {
                StartGroupCall(clientService, (settings, aggregator) => new VoipGroupCall(clientService, settings, aggregator, xamlRoot, groupCall));
            }
        }

        public async void CreateGroupCall(IClientService clientService, INavigationService navigation, IList<long> userIds)
        {
            var xamlRoot = navigation.XamlRoot;

            var available = await CheckGroupCallAsync(clientService, navigation, userIds);
            if (available)
            {
                StartGroupCall(clientService, (settings, aggregator) => new VoipGroupCall(clientService, settings, aggregator, xamlRoot, userIds));
            }
        }

        private async Task<bool> CheckGroupCallAsync(IClientService clientService, INavigationService navigation, object source)
        {
            if (MediaDevicePermissions.IsUnsupported(navigation.XamlRoot))
            {
                return false;
            }

            // Before the call in progress, which must not end for one that can't start.
            var permissions = await MediaDevicePermissions.CheckAccessAsync(navigation.XamlRoot, MediaDeviceAccess.Audio);
            if (permissions == false)
            {
                return false;
            }

            var activeCall = await CheckActiveCallAsync(clientService, navigation, source);
            return !activeCall;
        }

        private void StartGroupCall(IClientService clientService, Func<ISettingsService, IEventAggregator, VoipGroupCall> create)
        {
            ThreadPool.QueueUserWorkItem(state =>
            {
                lock (_activeLock)
                {
                    if (_activeCall != null)
                    {
                        // A call has come in since the check, or the same one was asked for twice.
                        Logger.Info("Another call has started");
                        return;
                    }

                    var settings = clientService.Session.Resolve<ISettingsService>();
                    var aggregator = clientService.Session.Resolve<IEventAggregator>();

                    SetActiveCall(create(settings, aggregator));
                }

                PublishActiveCall();
            });
        }

        public async void JoinGroupCall(IClientService clientService, INavigationService navigation, long chatId, string inviteHash)
        {
            if (MediaDevicePermissions.IsUnsupported(navigation.XamlRoot))
            {
                return;
            }

            var chat = clientService.GetChat(chatId);
            if (chat == null || chat.VideoChat.GroupCallId == 0)
            {
                return;
            }

            var activeCall = await CheckActiveCallAsync(clientService, navigation, chat);
            if (activeCall)
            {
                return;
            }

            var response = await clientService.SendAsync(new GetGroupCall(chat.VideoChat.GroupCallId));
            if (response is GroupCall groupCall)
            {
                await JoinAsyncInternal(clientService, navigation, chat, groupCall, null, inviteHash, false);
            }
        }

        public async void CreateGroupCall(IClientService clientService, INavigationService navigation, long chatId)
        {
            if (MediaDevicePermissions.IsUnsupported(navigation.XamlRoot))
            {
                return;
            }

            var chat = clientService.GetChat(chatId);
            if (chat == null || chat.VideoChat.GroupCallId != 0)
            {
                return;
            }

            var activeCall = await CheckActiveCallAsync(clientService, navigation, chat);
            if (activeCall)
            {
                return;
            }

            MessageSenders availableAliases;
            availableAliases = await clientService.SendAsync(new GetVideoChatAvailableParticipants(chatId)) as MessageSenders;
            availableAliases ??= new MessageSenders(0, Array.Empty<MessageSender>());

            var popup = new VideoChatAliasesPopup(clientService, chat, true, availableAliases.Senders);

            // Close is the schedule button.
            var confirm = await popup.ShowQueuedAsync(navigation.XamlRoot);
            if (confirm is ModalPopupResult.Primary or ModalPopupResult.Close)
            {
                var alias = popup.SelectedSender ?? new MessageSenderUser(clientService.Options.MyId);
                var startDate = 0;

                if (confirm == ModalPopupResult.Close)
                {
                    var schedule = new ScheduleVideoChatPopup(chat.Type is ChatTypeSupergroup supergroup && supergroup.IsChannel);

                    var again = await schedule.ShowQueuedAsync(navigation.XamlRoot);
                    if (again != ModalPopupResult.Primary)
                    {
                        return;
                    }

                    startDate = schedule.Value.ToUnixTimeSeconds();
                }
                else if (popup.IsStartWithSelected)
                {
                    var streams = new VideoChatStreamsPopup(clientService, chat.Id, true);

                    var again = await streams.ShowQueuedAsync(navigation.XamlRoot);
                    if (again != ModalPopupResult.Primary)
                    {
                        return;
                    }

                    if (streams.IsScheduleSelected)
                    {
                        var schedule = new ScheduleVideoChatPopup(true);

                        var oneMore = await schedule.ShowQueuedAsync(navigation.XamlRoot);
                        if (oneMore != ModalPopupResult.Primary)
                        {
                            return;
                        }

                        startDate = schedule.Value.ToUnixTimeSeconds();
                    }
                }

                var response = await clientService.SendAsync(new CreateVideoChat(chat.Id, string.Empty, startDate, popup.IsStartWithSelected));
                if (response is GroupCallId groupCallId && clientService.TryGetGroupCall(groupCallId.Id, out GroupCall groupCall))
                {
                    await JoinAsyncInternal(clientService, navigation, chat, groupCall, alias, string.Empty, false);
                }
            }
        }

        private async Task JoinAsyncInternal(IClientService clientService, INavigationService navigation, Chat chat, GroupCall groupCall, MessageSender alias, string inviteHash, bool isLiveStory)
        {
            alias ??= chat.VideoChat.DefaultParticipantId;

            if (alias == null && !groupCall.IsRtmpStream)
            {
                MessageSenders availableAliases;
                availableAliases = await clientService.SendAsync(new GetVideoChatAvailableParticipants(chat.Id)) as MessageSenders;
                availableAliases ??= new MessageSenders(0, Array.Empty<MessageSender>());

                var popup = new VideoChatAliasesPopup(clientService, chat, false, availableAliases.Senders);

                var confirm = await popup.ShowQueuedAsync(navigation.XamlRoot);
                if (confirm != ModalPopupResult.Primary)
                {
                    return;
                }

                alias = popup.SelectedSender ?? new MessageSenderUser(clientService.Options.MyId);
            }

            if (!groupCall.IsRtmpStream)
            {
                var permissions = await MediaDevicePermissions.CheckAccessAsync(navigation.XamlRoot, MediaDeviceAccess.Audio);
                if (permissions == false)
                {
                    return;
                }
            }

            var xamlRoot = navigation.XamlRoot;

            ThreadPool.QueueUserWorkItem(state =>
            {
                var changed = false;

                lock (_activeLock)
                {
                    if (_activeCall != null)
                    {
                        // A call has come in since the check, or the same one was asked for twice.
                        Logger.Info("Another call has started");
                        return;
                    }

                    var settings = clientService.Session.Resolve<ISettingsService>();
                    var aggregator = clientService.Session.Resolve<IEventAggregator>();

                    SetActiveCall(new VoipGroupCall(clientService, settings, aggregator, xamlRoot, chat, groupCall, alias, inviteHash, isLiveStory));
                    changed = groupCall.ScheduledStartDate > 0;
                }

                PublishActiveCall();

                if (changed)
                {
                    var aggregator = clientService.Session.Resolve<IEventAggregator>();
                    aggregator.Publish(new UpdateGroupCall(new GroupCall(groupCall.Id, groupCall.UniqueId, groupCall.Title, groupCall.InviteLink, groupCall.PaidMessageStarCount, groupCall.ScheduledStartDate, groupCall.EnabledStartNotification, groupCall.IsActive, groupCall.IsVideoChat, groupCall.IsLiveStory, groupCall.IsRtmpStream, true, false, groupCall.IsOwned, groupCall.CanBeManaged, groupCall.ParticipantCount, groupCall.HasHiddenListeners, groupCall.LoadedAllParticipants, groupCall.MessageSenderId, groupCall.RecentSpeakers, groupCall.IsMyVideoEnabled, groupCall.IsMyVideoPaused, groupCall.CanEnableVideo, groupCall.MuteNewParticipants, groupCall.CanToggleMuteNewParticipants, groupCall.CanSendMessages, groupCall.AreMessagesAllowed, groupCall.CanToggleAreMessagesAllowed, groupCall.CanDeleteMessages, groupCall.RecordDuration, groupCall.IsVideoRecorded, groupCall.Duration)));
                }
            });
        }

        #endregion

        public void Handle(IClientService clientService, UpdateNewCallSignalingData update)
        {
            lock (_activeLock)
            {
                if (_activeCall is VoipCall privateCall && privateCall.Id == update.CallId && privateCall.ClientService == clientService)
                {
                    privateCall.ReceiveSignalingData(update.Data);
                }
            }
        }

        public void Handle(IClientService clientService, UpdateCall update)
        {
            var state = ToState(update.Call);
            if (state == VoipState.None)
            {
                return;
            }

            var changed = false;
            VoipGroupCall canceled = null;

            lock (_activeLock)
            {
                if (state == VoipState.Requesting || (state == VoipState.Ringing && !update.Call.IsOutgoing))
                {
                    if (_activeCall != null)
                    {
                        // Line is busy
                        clientService.Send(new DiscardCall(update.Call.Id, true, string.Empty, 0, false, 0));
                    }
                    else
                    {
                        var settings = clientService.Session.Resolve<ISettingsService>();
                        var aggregator = clientService.Session.Resolve<IEventAggregator>();

                        SetActiveCall(new VoipCall(clientService, settings, aggregator, update.Call, state));
                        changed = true;
                    }
                }
                else if (_activeCall is VoipCall privateCall && privateCall.Id == update.Call.Id && privateCall.ClientService == clientService)
                {
                    if (state is VoipState.HangingUp or VoipState.Discarded or VoipState.Error)
                    {
                        // Ended before the group call it was being turned into was there to
                        // replace it, or the other party has upgraded it first.
                        canceled = _startingCall;
                        _startingCall = null;
                    }

                    // Read before Update replaces it. A call that never got past ringing just
                    // ends: an upgrade must not pull someone into a group call they didn't answer.
                    var accepted = privateCall.ReportedState is VoipState.Connecting or VoipState.Ready;
                    var upgrade = accepted && update.Call.State is CallStateDiscarded { Reason: CallDiscardReasonUpgradeToGroupCall reason }
                        ? reason
                        : null;

                    // Before Update, which disposes the call's capture on the spot.
                    var capture = upgrade != null
                        ? privateCall.BeginUpgrade()
                        : null;

                    privateCall.Update(update.Call, state);

                    if (upgrade != null)
                    {
                        // _activeCall stays on the ended call until the group call replaces it,
                        // so a call arriving in between is still turned away as busy.
                        UpgradeToGroupCall(clientService, privateCall, new InputGroupCallLink(upgrade.InviteLink), capture);
                    }
                    else if (state is VoipState.Discarded or VoipState.Error)
                    {
                        SetActiveCall(null);
                        changed = true;
                    }
                    //else if (state is VoipState.Ready && update.Call.GroupCallId != 0)
                    //{
                    //    ClientService.Send(new GetGroupCall(update.Call.GroupCallId));
                    //}
                }
            }

            canceled?.CancelUpgrade();

            if (changed)
            {
                PublishActiveCall();
            }
        }

        // The group call a private call is being turned into from here, until it has been created
        // and replaces the private call, which goes on meanwhile, as the active one.
        private VoipGroupCall _startingCall;

        /// <summary>
        /// Turns a private call into a new group call with the other party and more people.
        /// </summary>
        /// <returns>Null if it went through, or if the private call ended meanwhile; otherwise why
        /// the group call couldn't be created, with the private call still going on.</returns>
        public async Task<Error> UpgradeAsync(VoipCall privateCall, IList<long> userIds, bool video, bool shareLink)
        {
            var groupCall = await Task.Run(() => StartUpgrade(privateCall, userIds, video, shareLink));
            if (groupCall == null)
            {
                return null;
            }

            return await groupCall.Upgraded;
        }

        private VoipGroupCall StartUpgrade(VoipCall privateCall, IList<long> userIds, bool video, bool shareLink)
        {
            lock (_activeLock)
            {
                if (_activeCall != privateCall || _startingCall != null || privateCall.ReportedState != VoipState.Ready)
                {
                    return null;
                }

                var settings = privateCall.ClientService.Session.Resolve<ISettingsService>();
                var aggregator = privateCall.ClientService.Session.Resolve<IEventAggregator>();

                return _startingCall = new VoipGroupCall(privateCall.ClientService, settings, aggregator, null, userIds, privateCall, video, shareLink);
            }
        }

        /// <summary>
        /// Called by the group call <see cref="UpgradeAsync"/> started once it has been created.
        /// </summary>
        /// <returns>False if the private call has ended or is ending.</returns>
        public bool CompleteUpgrade(VoipCall privateCall, VoipGroupCall groupCall)
        {
            lock (_activeLock)
            {
                if (_startingCall != groupCall)
                {
                    return false;
                }

                _startingCall = null;

                if (groupCall.IsClosed || _activeCall != privateCall || !privateCall.TryBeginUpgrade(groupCall, out VoipCaptureBase capture))
                {
                    return false;
                }

                groupCall.TakeOver(privateCall, capture);
                SetActiveCall(groupCall);
            }

            PublishActiveCall();
            return true;
        }

        private void UpgradeToGroupCall(IClientService clientService, VoipCall privateCall, InputGroupCall inputGroupCall, VoipCaptureBase capture)
        {
            // Off the update thread, as the other group call constructors are: building the
            // group call starts its engine.
            ThreadPool.QueueUserWorkItem(state =>
            {
                VoipGroupCall groupCall = null;

                lock (_activeLock)
                {
                    if (_activeCall == privateCall)
                    {
                        var settings = clientService.Session.Resolve<ISettingsService>();
                        var aggregator = clientService.Session.Resolve<IEventAggregator>();

                        groupCall = privateCall.CompleteUpgrade(() => new VoipGroupCall(clientService, settings, aggregator, null, inputGroupCall, privateCall, capture));
                        SetActiveCall(groupCall);
                    }
                }

                if (groupCall == null)
                {
                    // Hung up during the hand-over: nothing took the capture or the engine.
                    capture?.Stop();
                    privateCall.EndHandover();
                    privateCall.DeclineInvitations();
                }

                PublishActiveCall();
            });
        }

        #region Invitations

        /// <summary>
        /// Rings for an invitation to a group call, which comes as a message in the private chat
        /// with the user who sent it.
        /// </summary>
        public void Handle(IClientService clientService, Message message, MessageGroupCall content)
        {
            if (message.IsOutgoing || HasEnded(content) || !clientService.Options.CanAcceptCalls)
            {
                return;
            }

            if (message.SenderId is not MessageSenderUser sender)
            {
                return;
            }

            // Received late, after being offline: they have stopped calling by now.
            var timeout = VoipGroupCallInvitations.RingTimeout - TimeSpan.FromSeconds(Math.Max(0, clientService.UnixTime - message.Date));
            if (timeout <= TimeSpan.Zero)
            {
                return;
            }

            lock (_activeLock)
            {
                if (_activeCall is VoipCall { IsInvitation: true } invitation && invitation.UniqueId == content.UniqueId && invitation.ClientService == clientService)
                {
                    // Someone else in the same call. Once accepted there is nothing left to answer.
                    if (!invitation.IsUpgrading)
                    {
                        invitation.AddInvitation(message.ChatId, message.Id);
                    }

                    return;
                }
                else if (_activeCall is VoipGroupCall groupCall && groupCall.UniqueId == content.UniqueId && groupCall.ClientService == clientService)
                {
                    return;
                }
                else if (_activeCall != null)
                {
                    // Line is busy
                    clientService.Send(new DeclineGroupCallInvitation(message.ChatId, message.Id));
                    return;
                }

                var settings = clientService.Session.Resolve<ISettingsService>();
                var aggregator = clientService.Session.Resolve<IEventAggregator>();
                var title = GetInvitationTitle(clientService, sender, content);

                SetActiveCall(new VoipCall(clientService, settings, aggregator, sender.UserId, message, content, title, timeout));
            }

            PublishActiveCall();
        }

        private static bool HasEnded(MessageGroupCall content)
        {
            return content.IsActive || content.WasMissed || content.Duration > 0;
        }

        private static string GetInvitationTitle(IClientService clientService, MessageSenderUser sender, MessageGroupCall content)
        {
            var senders = new List<MessageSender> { sender };

            foreach (var participant in content.OtherParticipantIds)
            {
                if (participant is MessageSenderUser user && (user.UserId == sender.UserId || user.UserId == clientService.Options.MyId))
                {
                    continue;
                }

                senders.Add(participant);
            }

            return senders.Count > 1
                ? GetNames(clientService, senders, senders.Count)
                : null;
        }

        /// <summary>
        /// True if the message is the invitation the active call is ringing for.
        /// </summary>
        public bool IsRinging(IClientService clientService, Message message)
        {
            return IsRinging(clientService, message.ChatId, message.Id);
        }

        private bool IsRinging(IClientService clientService, long chatId, long messageId)
        {
            lock (_activeLock)
            {
                return _activeCall is VoipCall { IsInvitation: true } invitation
                    && invitation.ClientService == clientService
                    && invitation.HasInvitation(chatId, messageId);
            }
        }

        public void AcceptInvitation(VoipCall call)
        {
            // Called by the window and by the system call; ending the latter can block.
            ThreadPool.QueueUserWorkItem(state =>
            {
                InputGroupCallMessage invitation;

                lock (_activeLock)
                {
                    if (_activeCall != call || call.IsUpgrading)
                    {
                        return;
                    }

                    invitation = call.Invitation;
                    call.BeginAcceptInvitation();
                }

                var capture = call.CompleteAcceptInvitation();
                UpgradeToGroupCall(call.ClientService, call, invitation, capture);
            });
        }

        /// <summary>
        /// Declines an invitation that is ringing, or leaves the group call it was accepted into.
        /// </summary>
        public void DiscardInvitation(VoipCall call)
        {
            ThreadPool.QueueUserWorkItem(state =>
            {
                DeclineInvitation(call);

                // Accepted just before: it knows what to end by now.
                if (call.IsUpgrading)
                {
                    call.Discard();
                }
            });
        }

        /// <summary>
        /// Declines an invitation, unless it has been accepted.
        /// </summary>
        public void DeclineInvitation(VoipCall call)
        {
            lock (_activeLock)
            {
                if (_activeCall != call || call.IsUpgrading)
                {
                    return;
                }

                SetActiveCall(null);
            }

            call.DeclineInvitations();
            call.EndInvitation(new CallDiscardReasonHungUp());

            PublishActiveCall();
        }

        // Accepted or declined on another device, or canceled by whoever sent it.
        private void RemoveInvitation(IClientService clientService, long chatId, long messageId)
        {
            VoipCall invitation;

            lock (_activeLock)
            {
                invitation = _activeCall as VoipCall;

                if (invitation == null || !invitation.IsInvitation || invitation.IsUpgrading || invitation.ClientService != clientService)
                {
                    return;
                }

                var last = invitation.RemoveInvitation(chatId, messageId);
                if (last is false)
                {
                    return;
                }

                SetActiveCall(null);
            }

            invitation.EndInvitation(new CallDiscardReasonHungUp());

            PublishActiveCall();
        }

        #endregion

        /// <summary>
        /// For a call that ends without TDLib reporting it: a group call not bound to a chat that
        /// is left, or fails, before it has joined, so TDLib has no call to send updates about.
        /// </summary>
        public void Release(VoipCallBase call)
        {
            lock (_activeLock)
            {
                if (_startingCall == call)
                {
                    _startingCall = null;
                    return;
                }

                if (_activeCall != call)
                {
                    return;
                }

                SetActiveCall(null);
            }

            PublishActiveCall();
        }

        public bool Handle(IClientService clientService, UpdateGroupCall update)
        {
            var changed = false;
            var handled = true;

            lock (_activeLock)
            {
                var groupCall = FindGroupCall(clientService, update.GroupCall.Id);
                if (groupCall != null)
                {
                    groupCall.Update(update.GroupCall, out bool closed);
                    handled = false;

                    if (closed && groupCall == _startingCall)
                    {
                        _startingCall = null;
                    }
                    else if (closed)
                    {
                        SetActiveCall(null);
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                PublishActiveCall();
            }

            return handled;
        }

        // This method expects _activeLock to be locked
        private VoipGroupCall FindGroupCall(IClientService clientService, int groupCallId)
        {
            if (_activeCall is VoipGroupCall activeCall && activeCall.Id == groupCallId && activeCall.ClientService == clientService)
            {
                return activeCall;
            }
            else if (_startingCall != null && _startingCall.Id == groupCallId && _startingCall.ClientService == clientService)
            {
                return _startingCall;
            }

            return null;
        }

        /// <summary>
        /// The link call TDLib is still joining, whose identifier comes with the answer: an update
        /// about a call nobody knows can be about that one.
        /// </summary>
        // This method expects _activeLock to be locked
        private VoipGroupCall FindJoiningCall(IClientService clientService)
        {
            var groupCall = _startingCall ?? _activeCall as VoipGroupCall;
            return groupCall != null && groupCall.Id == 0 && groupCall.ClientService == clientService
                ? groupCall
                : null;
        }

        public bool Handle(IClientService clientService, UpdateGroupCallParticipant update)
        {
            lock (_activeLock)
            {
                var groupCall = FindGroupCall(clientService, update.GroupCallId);
                if (groupCall != null)
                {
                    groupCall.UpdateParticipant(update.Participant);
                    return false;
                }

                FindJoiningCall(clientService)?.Defer(update);
            }

            return true;
        }

        public bool Handle(IClientService clientService, UpdateGroupCallVerificationState update)
        {
            lock (_activeLock)
            {
                var groupCall = FindGroupCall(clientService, update.GroupCallId);
                if (groupCall != null)
                {
                    groupCall.UpdateVerificationState(update.Generation, update.Emojis);
                    return false;
                }

                FindJoiningCall(clientService)?.Defer(update);
            }

            return true;
        }

        public bool Handle(IClientService clientService, UpdateGroupCallMessageSendFailed update)
        {
            lock (_activeLock)
            {
                if (_activeCall is VoipGroupCall groupCall && groupCall.Id == update.GroupCallId && groupCall.ClientService == clientService)
                {
                    groupCall.Handle(update);
                    return false;
                }
            }

            return true;
        }

        public bool Handle(IClientService clientService, UpdateGroupCallMessagesDeleted update)
        {
            lock (_activeLock)
            {
                if (_activeCall is VoipGroupCall groupCall && groupCall.Id == update.GroupCallId && groupCall.ClientService == clientService)
                {
                    groupCall.UpdateMessagesDeleted(update.MessageIds);
                    return false;
                }
            }

            return true;
        }

        public bool Handle(IClientService clientService, UpdateNewGroupCallMessage update)
        {
            lock (_activeLock)
            {
                if (_activeCall is VoipGroupCall groupCall && groupCall.Id == update.GroupCallId && groupCall.ClientService == clientService)
                {
                    groupCall.UpdateNewMessage(update.Message);
                    return false;
                }
            }

            return true;
        }

        public bool Handle(IClientService clientService, UpdateNewGroupCallPaidReaction update)
        {
            lock (_activeLock)
            {
                if (_activeCall is VoipGroupCall groupCall && groupCall.Id == update.GroupCallId && groupCall.ClientService == clientService)
                {
                    groupCall.Handle(update);
                    return false;
                }
            }

            return true;
        }

        // These two come for every chat, so they don't take the lock unless an invitation is ringing:
        // those of a group call have their own, and ignore messages they don't know, as they do
        // everything once their call has ended.
        public void Handle(IClientService clientService, UpdateMessageContent update, MessageGroupCall content)
        {
            if (Volatile.Read(ref _activeCall) is VoipGroupCall groupCall && groupCall.ClientService == clientService)
            {
                groupCall.Invitations.UpdateMessageContent(update.ChatId, update.MessageId, content);
            }
            else if (Volatile.Read(ref _activeCall) is VoipCall { IsInvitation: true } && HasEnded(content))
            {
                RemoveInvitation(clientService, update.ChatId, update.MessageId);
            }
        }

        public void Handle(IClientService clientService, UpdateDeleteMessages update)
        {
            if (Volatile.Read(ref _activeCall) is VoipGroupCall groupCall && groupCall.ClientService == clientService)
            {
                groupCall.Invitations.UpdateDeleteMessages(update.ChatId, update.MessageIds);
            }
            else if (Volatile.Read(ref _activeCall) is VoipCall { IsInvitation: true })
            {
                foreach (var messageId in update.MessageIds)
                {
                    RemoveInvitation(clientService, update.ChatId, messageId);
                }
            }
        }

        private static VoipState ToState(Call call)
        {
            return call.State switch
            {
                CallStatePending { IsCreated: false, IsReceived: false } => VoipState.Requesting, // outgoing only
                CallStatePending { IsCreated: true, IsReceived: false } => VoipState.Waiting, // outgoing only
                CallStatePending { IsCreated: true, IsReceived: true } => VoipState.Ringing,
                CallStateExchangingKeys => VoipState.Connecting,
                CallStateReady => VoipState.Ready,
                CallStateHangingUp => VoipState.HangingUp,
                CallStateDiscarded => VoipState.Discarded,
                CallStateError => VoipState.Error,
                _ => VoipState.None
            };
        }
    }
}
