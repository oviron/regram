//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Native.Calls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Td.Api;
using Telegram.Views.Calls;
using Telegram.Views.Calls.Popups;
using Windows.ApplicationModel.Calls;
using Windows.Data.Json;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Services.Calls
{
    public enum VoipGroupCallStreamState
    {
        Unknown,
        NotAvailable,
        Available
    }

    public partial class VoipGroupCall : VoipCallBase
    {
        private readonly IViewService _viewService;

        private readonly Chat _chat;
        private readonly string _inviteHash;
        private readonly bool _isLiveStory;

        private InputGroupCall _inputGroupCall;
        private IList<long> _inviteUserIds;
        private readonly bool _inviteVideo;

        private TaskCompletionSource<InputGroupCall> _inputGroupCallTask;
        private int _creating;

        private readonly TaskCompletionSource<VoipGroupCallInviteResult> _initialInvite;
        private int _initialInviteTaken;

        private MessageSender _alias;
        private MessageSenders _availableAliases;
        private TaskCompletionSource<MessageSenders> _availableAliasesTask;

        private GroupCallParticipant _currentUser;

        // Guards _manager and _screenManager against Dispose. Both are reached from more
        // than one thread — the UI thread calls in while Update, and so Dispose, arrives
        // on TDLib's update thread — and stopping a manager frees the tgcalls instance
        // that another thread may be part way through calling into.
        //
        // Held only around calls that reach that instance. The IsMuted and
        // IsNoiseSuppressionEnabled getters read a native field and are safe without it.
        private readonly object _managerLock = new();

        private VoipGroupManager _manager;
        private VoipVideoCapture _capturer;
        private int _source;

        private VoipGroupManager _screenManager;
        private VoipScreenCapture _screenCapturer;
        //private EventDebouncer<bool> _screenDebouncer;
        private int _screenSource;

        private readonly MediaDeviceTracker _devices = new();

        private readonly List<PaidReactor> _topDonors = new();
        private readonly object _topDonorsLock = new();

        private long _totalStarCount;

        private readonly List<GroupCallMessage> _messages = new();
        private readonly List<GroupCallMessage> _pinnedMessages = new();
        private readonly object _messagesLock = new();

        private Timer _pinnedMessagesTimer;

        private GroupCallParticipant _streamer;
        private readonly object _streamerLock = new();

        private VoipCallCoordinator _coordinator;
        private VoipPhoneCall _systemCall;

        // Set for a call a private call was upgraded into: its window becomes this call's, and its
        // engine keeps running until this one can be heard.
        private bool _isUpgrade;
        private VoipCall _upgradedFrom;

        // Set for an upgrade started from here: the private call goes on until this one has been
        // created and can replace it, and then its other party is expected to join.
        private VoipCall _replacing;
        private readonly TaskCompletionSource<Error> _upgraded;
        private long _expectedUserId;

        private int _shareLink;

        private int _closedLocally;

        private bool _isScheduled;
        private bool _isConnected;
        // Volatile because JoinAsync reads it after awaiting the system call
        // reservation, by which point Dispose may have run on another thread.
        private volatile bool _isClosed;

        // Left from here: the update that closes the call is still to come.
        private volatile bool _isLeaving;

        // The server may not know whether this is muted, for lack of a participant to tell it about.
        private bool _syncMuted;

        // Only touched on TDLib's thread.
        private List<Td.Api.Object> _deferred;

        private VoipGroupCallStreamState _streamState;
        private readonly object _streamStateLock = new();

        public VoipGroupCall(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, XamlRoot xamlRoot, Chat chat, GroupCall groupCall, MessageSender alias, string inviteHash, bool isLiveStory)
            : base(clientService, settingsService, aggregator)
        {
            Participants = new VoipGroupCallParticipants(this);
            Invitations = new VoipGroupCallInvitations(this);

            Duration = groupCall.Duration;
            IsVideoRecorded = groupCall.IsVideoRecorded;
            RecordDuration = groupCall.RecordDuration;
            CanToggleMuteNewParticipants = groupCall.CanToggleMuteNewParticipants;
            CanSendMessages = groupCall.CanSendMessages;
            AreMessagesAllowed = groupCall.AreMessagesAllowed;
            CanToggleAreMessagesAllowed = groupCall.CanToggleAreMessagesAllowed;
            CanDeleteMessages = groupCall.CanDeleteMessages;
            MuteNewParticipants = groupCall.MuteNewParticipants;
            CanEnableVideo2 = groupCall.CanEnableVideo;
            IsMyVideoPaused = groupCall.IsMyVideoPaused;
            IsMyVideoEnabled = groupCall.IsMyVideoEnabled;
            RecentSpeakers = groupCall.RecentSpeakers;
            LoadedAllParticipants = groupCall.LoadedAllParticipants;
            MessageSenderId = groupCall.MessageSenderId;
            HasHiddenListeners = groupCall.HasHiddenListeners;
            ParticipantCount = groupCall.ParticipantCount;
            CanBeManaged = groupCall.CanBeManaged;
            NeedRejoin = groupCall.NeedRejoin;
            IsJoined = groupCall.IsJoined;
            IsRtmpStream = groupCall.IsRtmpStream;
            IsLiveStory = groupCall.IsLiveStory;
            IsActive = groupCall.IsActive;
            EnabledStartNotification = groupCall.EnabledStartNotification;
            ScheduledStartDate = groupCall.ScheduledStartDate;
            Title = groupCall.Title;
            IsOwned = groupCall.IsOwned;
            IsVideoChat = groupCall.IsVideoChat;
            InviteLink = groupCall.InviteLink;
            PaidMessageStarCount = groupCall.PaidMessageStarCount;
            UniqueId = groupCall.UniqueId;
            Id = groupCall.Id;

            _chat = chat;
            _inviteHash = inviteHash ?? string.Empty;
            _isLiveStory = isLiveStory;

            _isScheduled = groupCall.ScheduledStartDate > 0;

            _devices.Changed += OnDeviceChanged;

            StartMemorySampling();

            var descriptor = new VoipGroupDescriptor
            {
                IsConference = false,
                IsStream = groupCall.IsRtmpStream,
                //AudioInputId = _inputWatcher.GetAndUpdateAsync().Result,
                //AudioOutputId = _outputWatcher.GetAndUpdateAsync().Result,
                IsNoiseSuppressionEnabled = AppSettings.VoIP.IsNoiseSuppressionEnabled,
                IsReferenceImpl = UseReferenceImpl,
                OpusDnnWeightsPath = OpusDnnWeights.GetPath(ClientService),
                DredFixedPacketLossPercent = DredFixedPacketLossPercent
            };

            lock (_managerLock)
            {
                _manager = new VoipGroupManager(descriptor);
                _manager.NetworkStateUpdated += OnNetworkStateUpdated;
                _manager.AudioLevelsUpdated += OnAudioLevelsUpdated;
                _manager.BroadcastTimeRequested += OnBroadcastTimeRequested;
                _manager.AudioBroadcastPartRequested += OnAudioBroadcastPartRequested;
                _manager.VideoBroadcastPartRequested += OnVideoBroadcastPartRequested;
                _manager.RejoinRequested += OnRejoinRequested;
                _manager.MediaChannelDescriptionsRequested += OnMediaChannelDescriptionsRequested;
            }

            if (_isLiveStory)
            {
                Aggregator.Subscribe<UpdateGroupCall>(this, Handle, EventType.GroupCall, Id)
                    .Subscribe<UpdateGroupCallParticipant>(Handle)
                    .Subscribe<UpdateGroupCallVerificationState>(Handle)
                    .Subscribe<UpdateGroupCallMessageSendFailed>(Handle)
                    .Subscribe<UpdateGroupCallMessagesDeleted>(Handle)
                    .Subscribe<UpdateNewGroupCallMessage>(Handle)
                    .Subscribe<UpdateNewGroupCallPaidReaction>(Handle)
                    .Subscribe<UpdateLiveStoryTopDonors>(Handle);
            }

            _ = JoinAsync(groupCall.Id, groupCall.Title, alias, groupCall.ScheduledStartDate > 0);
        }

        /// <summary>
        /// The tail of the constructor, from the system call reservation onwards.
        ///
        /// Reserving it blocked the constructor, which VoipCoordinator runs inside its
        /// _activeLock. The UI thread takes that lock through VoipCoordinator.ActiveCall,
        /// so it froze for as long as the reservation took. Nothing here needs the
        /// constructor to have returned, so it runs after instead of during.
        /// </summary>
        private async Task JoinAsync(int callId, string callTitle, MessageSender alias, bool scheduled)
        {
            if (!_isLiveStory)
            {
                await InitializeSystemCallAsync(callId, callTitle);

                // Left before the reservation completed. Dispose ran with _systemCall
                // still null and had nothing to release, so this has to, or Windows is
                // left holding a call that can no longer be ended.
                if (_isClosed)
                {
                    DisposeSystemCall();
                    return;
                }

                await CreateWindowAsync(false);

                NotifyMutedChanged();
            }

            if (scheduled)
            {
                IsJoined = true;
                ClientService.Send(new SetVideoChatDefaultParticipant(_chat.Id, alias));
            }
            else
            {
                Rejoin(alias);
            }
        }

        /// <summary>
        /// <see cref="JoinAsync"/> for the two conference constructors, which have no
        /// group call to name and always rejoin as the current user.
        /// </summary>
        private async Task JoinConferenceAsync()
        {
            var presented = await PresentConferenceAsync();
            if (presented)
            {
                Rejoin(ClientService.MyId);
            }
        }

        /// <summary>
        /// Reserves the system call and opens the window, or takes over the private call's.
        /// </summary>
        /// <returns>False if the call has ended meanwhile.</returns>
        private async Task<bool> PresentConferenceAsync()
        {
            await InitializeSystemCallAsync(0, Strings.VoipInConferenceCallBranding);

            if (_isClosed || _isLeaving)
            {
                DisposeSystemCall();

                if (_isUpgrade)
                {
                    CloseUpgradedWindow();
                }

                return false;
            }

            // Awaited so that the private call's window has become this call's before anything
            // can end the call: a window swapped in for a call that has already ended would stay.
            await CreateWindowAsync(_isUpgrade);

            if (_isClosed)
            {
                DisposeSystemCall();
                return false;
            }

            NotifyMutedChanged();
            return true;
        }

        /// <summary>
        /// Hands the manager's mute state to the system call, once there is one to hand
        /// it to.
        ///
        /// The manager is read into a local because this now runs after an await, and
        /// Dispose clears the field from whichever thread ends the call.
        /// </summary>
        private void NotifyMutedChanged()
        {
            var manager = _manager;

            if (manager != null)
            {
                _coordinator?.TryNotifyMutedChanged(manager.IsMuted);
            }
        }

        /// <param name="upgradedFrom">The private call the other party turned into this group call, if any: its
        /// mute state, devices, window and, until this call connects, engine carry over.</param>
        /// <param name="capture">The private call's camera or shared screen, taken by
        /// <see cref="VoipCall.BeginUpgrade"/>; this call owns it from now on.</param>
        public VoipGroupCall(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, XamlRoot xamlRoot, InputGroupCall inputGroupCall, VoipCall upgradedFrom = null, VoipCaptureBase capture = null)
            : base(clientService, settingsService, aggregator)
        {
            Participants = new VoipGroupCallParticipants(this);
            Invitations = new VoipGroupCallInvitations(this);

            //Duration = groupCall.Duration;
            //IsVideoRecorded = groupCall.IsVideoRecorded;
            //RecordDuration = groupCall.RecordDuration;
            //CanToggleMuteNewParticipants = groupCall.CanToggleMuteNewParticipants;
            //MuteNewParticipants = groupCall.MuteNewParticipants;
            //CanEnableVideo2 = groupCall.CanEnableVideo;
            //IsMyVideoPaused = groupCall.IsMyVideoPaused;
            //IsMyVideoEnabled = groupCall.IsMyVideoEnabled;
            //RecentSpeakers = groupCall.RecentSpeakers;
            //LoadedAllParticipants = groupCall.LoadedAllParticipants;
            //HasHiddenListeners = groupCall.HasHiddenListeners;
            //ParticipantCount = groupCall.ParticipantCount;
            //CanBeManaged = groupCall.CanBeManaged;
            //NeedRejoin = groupCall.NeedRejoin;
            //IsJoined = groupCall.IsJoined;
            //IsRtmpStream = groupCall.IsRtmpStream;
            //IsActive = groupCall.IsActive;
            //EnabledStartNotification = groupCall.EnabledStartNotification;
            //ScheduledStartDate = groupCall.ScheduledStartDate;
            //Title = groupCall.Title;
            //IsOwned = groupCall.IsOwned;
            //IsVideoChat = groupCall.IsVideoChat;
            //InviteLink = groupCall.InviteLink;
            //Id = groupCall.Id;

            _inputGroupCall = inputGroupCall;

            _inputGroupCallTask = new TaskCompletionSource<InputGroupCall>();
            _inputGroupCallTask.SetResult(inputGroupCall);

            _isScheduled = false;

            _devices.Changed += OnDeviceChanged;

            StartMemorySampling();

            if (upgradedFrom != null)
            {
                _isUpgrade = true;
                _upgradedFrom = upgradedFrom;

                TakeDevices(upgradedFrom);
            }

            var descriptor = new VoipGroupDescriptor
            {
                IsConference = true,
                AudioInputId = _audioInputId,
                AudioOutputId = _audioOutputId,
                IsNoiseSuppressionEnabled = AppSettings.VoIP.IsNoiseSuppressionEnabled,
                IsReferenceImpl = UseReferenceImpl,
                OpusDnnWeightsPath = OpusDnnWeights.GetPath(ClientService),
                DredFixedPacketLossPercent = DredFixedPacketLossPercent
            };

            lock (_managerLock)
            {
                _manager = new VoipGroupManager(descriptor);
                _manager.NetworkStateUpdated += OnNetworkStateUpdated;
                _manager.AudioLevelsUpdated += OnAudioLevelsUpdated;
                _manager.BroadcastTimeRequested += OnBroadcastTimeRequested;
                _manager.AudioBroadcastPartRequested += OnAudioBroadcastPartRequested;
                _manager.VideoBroadcastPartRequested += OnVideoBroadcastPartRequested;
                _manager.RejoinRequested += OnRejoinRequested;
                _manager.MediaChannelDescriptionsRequested += OnMediaChannelDescriptionsRequested;
                _manager.SetEncryptDecrypt(EncryptData, DecryptData);

                if (upgradedFrom != null)
                {
                    // A new conference starts muted; someone who was talking keeps talking.
                    _manager.IsMuted = upgradedFrom.AudioState == VoipAudioState.Muted;
                }

                // Before the join, whose parameters say whether video is on.
                TakeCapture(capture);
            }

            _ = JoinConferenceAsync();
        }

        // This method expects _managerLock to be locked
        private void TakeCapture(VoipCaptureBase capture)
        {
            if (capture is VoipVideoCapture camera)
            {
                _capturer = camera;
                _manager.SetVideoCapture(camera);
            }
            else if (capture is VoipScreenCapture screen)
            {
                // Shared once the call has joined, by the RejoinScreenSharing in Rejoin. A
                // private call shares no audio with the screen, so neither does this.
                CreateScreenSharing(screen, 0);
            }
        }

        /// <param name="replacing">The private call to turn into this one, if any. It goes on until this
        /// call has been created; see <see cref="Upgraded"/>.</param>
        /// <param name="video">Whether to invite them to a video call.</param>
        /// <param name="shareLink">Whether the window opens with the invite link to share.</param>
        public VoipGroupCall(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, XamlRoot xamlRoot, IList<long> userIds, VoipCall replacing = null, bool video = false, bool shareLink = false)
            : base(clientService, settingsService, aggregator)
        {
            Participants = new VoipGroupCallParticipants(this);
            Invitations = new VoipGroupCallInvitations(this);

            //Duration = groupCall.Duration;
            //IsVideoRecorded = groupCall.IsVideoRecorded;
            //RecordDuration = groupCall.RecordDuration;
            //CanToggleMuteNewParticipants = groupCall.CanToggleMuteNewParticipants;
            //MuteNewParticipants = groupCall.MuteNewParticipants;
            //CanEnableVideo2 = groupCall.CanEnableVideo;
            //IsMyVideoPaused = groupCall.IsMyVideoPaused;
            //IsMyVideoEnabled = groupCall.IsMyVideoEnabled;
            //RecentSpeakers = groupCall.RecentSpeakers;
            //LoadedAllParticipants = groupCall.LoadedAllParticipants;
            //HasHiddenListeners = groupCall.HasHiddenListeners;
            //ParticipantCount = groupCall.ParticipantCount;
            //CanBeManaged = groupCall.CanBeManaged;
            //NeedRejoin = groupCall.NeedRejoin;
            //IsJoined = groupCall.IsJoined;
            //IsRtmpStream = groupCall.IsRtmpStream;
            //IsActive = groupCall.IsActive;
            //EnabledStartNotification = groupCall.EnabledStartNotification;
            //ScheduledStartDate = groupCall.ScheduledStartDate;
            //Title = groupCall.Title;
            //IsOwned = groupCall.IsOwned;
            //IsVideoChat = groupCall.IsVideoChat;
            //InviteLink = groupCall.InviteLink;
            //Id = groupCall.Id;

            _inviteUserIds = userIds;
            _inviteVideo = video;
            _shareLink = shareLink ? 1 : 0;
            _inputGroupCallTask = new TaskCompletionSource<InputGroupCall>();

            if (userIds.Count > 0)
            {
                _initialInvite = new TaskCompletionSource<VoipGroupCallInviteResult>();
            }

            if (replacing != null)
            {
                _replacing = replacing;
                _upgraded = new TaskCompletionSource<Error>(TaskCreationOptions.RunContinuationsAsynchronously);

                TakeDevices(replacing);
            }

            _isScheduled = false;

            _devices.Changed += OnDeviceChanged;

            StartMemorySampling();

            var descriptor = new VoipGroupDescriptor
            {
                IsConference = true,
                AudioInputId = _audioInputId,
                AudioOutputId = _audioOutputId,
                IsNoiseSuppressionEnabled = AppSettings.VoIP.IsNoiseSuppressionEnabled,
                IsReferenceImpl = UseReferenceImpl,
                OpusDnnWeightsPath = OpusDnnWeights.GetPath(ClientService),
                DredFixedPacketLossPercent = DredFixedPacketLossPercent
            };

            lock (_managerLock)
            {
                _manager = new VoipGroupManager(descriptor);
                _manager.NetworkStateUpdated += OnNetworkStateUpdated;
                _manager.AudioLevelsUpdated += OnAudioLevelsUpdated;
                _manager.BroadcastTimeRequested += OnBroadcastTimeRequested;
                _manager.AudioBroadcastPartRequested += OnAudioBroadcastPartRequested;
                _manager.VideoBroadcastPartRequested += OnVideoBroadcastPartRequested;
                _manager.RejoinRequested += OnRejoinRequested;
                _manager.MediaChannelDescriptionsRequested += OnMediaChannelDescriptionsRequested;
                _manager.SetEncryptDecrypt(EncryptData, DecryptData);

                if (replacing != null)
                {
                    // Without the camera or the screen, which the private call still needs.
                    _manager.IsMuted = replacing.AudioState == VoipAudioState.Muted;
                }
            }

            if (replacing != null)
            {
                Rejoin(ClientService.MyId);
            }
            else
            {
                _ = JoinConferenceAsync();
            }
        }

        private void TakeDevices(VoipCall call)
        {
            _devices.Track(MediaDeviceClass.AudioInput, _audioInputId = call.AudioInputId);
            _devices.Track(MediaDeviceClass.AudioOutput, _audioOutputId = call.AudioOutputId);
            _devices.Track(MediaDeviceClass.VideoInput, _videoInputId = call.VideoInputId);
        }

        /// <summary>
        /// For a call built to replace a private one: completes with null once it has, or when it
        /// was canceled, and with the error if it couldn't be created.
        /// </summary>
        public Task<Error> Upgraded => _upgraded?.Task;

        /// <summary>
        /// Takes what the private call has on at this point, which can have changed since this call
        /// was built. Called by <see cref="VoipCoordinator.CompleteUpgrade"/> under its lock, so
        /// before any update can end this call.
        /// </summary>
        public void TakeOver(VoipCall privateCall, VoipCaptureBase capture)
        {
            _isUpgrade = true;
            _upgradedFrom = privateCall;
            _expectedUserId = privateCall.UserId;

            GroupCallParticipant currentUser;
            bool muted;

            lock (_managerLock)
            {
                if (_audioInputId != privateCall.AudioInputId)
                {
                    _manager.SetAudioInputDevice(privateCall.AudioInputId);
                }

                if (_audioOutputId != privateCall.AudioOutputId)
                {
                    _manager.SetAudioOutputDevice(privateCall.AudioOutputId);
                }

                TakeDevices(privateCall);

                muted = privateCall.AudioState == VoipAudioState.Muted;
                currentUser = _currentUser;

                _manager.IsMuted = muted;
                _syncMuted = currentUser == null;

                TakeCapture(capture);
            }

            if (currentUser != null && currentUser.IsMutedForAllUsers != muted)
            {
                ClientService.Send(new ToggleGroupCallParticipantIsMuted(Id, currentUser.ParticipantId, muted));
            }
        }

        private bool CompleteUpgrade()
        {
            var privateCall = _replacing;
            _replacing = null;

            if (string.IsNullOrEmpty(InviteLink))
            {
                // There would be nowhere to send the other party.
                Logger.Error("The call has no invite link");

                _upgraded.TrySetResult(new Error(400, "INVITE_LINK_EMPTY"));
                CancelUpgrade();
                return false;
            }

            var completed = LifetimeService.Current.Voip.CompleteUpgrade(privateCall, this);
            if (completed is false)
            {
                CancelUpgrade();
                return false;
            }

            if (_capturer != null)
            {
                ClientService.Send(new ToggleGroupCallIsMyVideoEnabled(Id, true));
            }

            // Before the private call ends, which is what brings them here.
            Invitations.AddExpected(privateCall.UserId);
            privateCall.EndUpgrade(InviteLink);

            _upgraded.TrySetResult(null);
            _ = PresentConferenceAsync();

            return true;
        }

        /// <summary>
        /// Ends a call that never got to replace its private call, which has ended by itself.
        /// </summary>
        public void CancelUpgrade()
        {
            CloseLocally();

            // Otherwise it is still being created, and Rejoin leaves it as soon as it is.
            if (Id != 0)
            {
                ClientService.Send(new LeaveGroupCall(Id));
            }
        }

        /// <summary>
        /// True only once, if the window has to open with the invite link to share.
        /// </summary>
        public bool TakeShareLink()
        {
            return Interlocked.Exchange(ref _shareLink, 0) == 1;
        }

        public VoipGroupCallVerificationStateChangedEventArgs VerificationState { get; private set; }

        public IReadOnlyList<GroupCallMessage> Messages
        {
            get
            {
                lock (_messagesLock)
                {
                    // ToList, not a collection expression: targeting IReadOnlyList<T> the compiler
                    // synthesises its own type, which has no CCW and cannot cross to XAML.
                    return _messages.ToList();
                }
            }
        }

        public IReadOnlyList<GroupCallMessage> PinnedMessages
        {
            get
            {
                lock (_messagesLock)
                {
                    return _pinnedMessages.ToList();
                }
            }
        }

        public VoipGroupCallStreamState StreamState
        {
            get
            {
                lock (_streamStateLock)
                {
                    return _streamState;
                }
            }
        }

        public GroupCallParticipant Streamer
        {
            get
            {
                lock (_streamerLock)
                {
                    return _streamer;
                }
            }
        }

#if CSWINRT3_0
        private byte[] EncryptData(VoipDataChannel dataChannel, ReadOnlySpan<byte> data, int unencryptedPrefixSize) => EncryptData(dataChannel, data.ToArray(), unencryptedPrefixSize);

        private byte[] DecryptData(long userId, ReadOnlySpan<byte> data) => DecryptData(userId, data.ToArray());
#endif

        private byte[] EncryptData(VoipDataChannel dataChannel, byte[] data, int unencryptedPrefixSize)
        {
            return Transform(new EncryptGroupCallData(Id, null, data, unencryptedPrefixSize));
        }

        private byte[] DecryptData(long userId, byte[] data)
        {
            return Transform(new DecryptGroupCallData(Id, new MessageSenderUser(userId), new GroupCallDataChannelMain(), data));
        }

        // tgcalls transforms frames synchronously, so there is no way around blocking here
        // until TDLib answers. The wait is per invocation on purpose: tgcalls builds one
        // frame transformer per simulcast layer and one per incoming channel, each on its
        // own thread, so several of these run at once as soon as a call has two people in
        // it. A shared signal would pair a caller with someone else's answer.
        private byte[] Transform(Function request)
        {
            if (_disposing.IsCancellationRequested)
            {
                return Array.Empty<byte>();
            }

            var completed = new ManualResetEventSlim(false);
            Data response = null;

            ClientService.Send(request, result =>
            {
                response = result as Data;
                completed.Set();
            });

            // Never wait forever: this is a media thread, and an empty result is how
            // tgcalls is told to drop the frame — far better than wedging the call.
            // Deliberately not disposed, since a late answer would still Set() it.
            try
            {
                if (!completed.Wait(TransformTimeout, _disposing.Token))
                {
                    Logger.Error("Timed out waiting for TDLib to transform a frame");
                    return Array.Empty<byte>();
                }
            }
            catch (OperationCanceledException)
            {
                return Array.Empty<byte>();
            }

            return response?.DataValue ?? Array.Empty<byte>();
        }

        private static readonly TimeSpan TransformTimeout = TimeSpan.FromSeconds(5);

        // Cancelled as Dispose begins, and never disposed itself, since a media thread can
        // still be reading the token. Waiting out the timeout instead would hold Dispose and
        // the transform against each other: TDLib answers on the one thread Dispose runs on.
        private readonly CancellationTokenSource _disposing = new();

        public event EventHandler<VoipGroupCall, VoipGroupCallNetworkStateChangedEventArgs> NetworkStateChanged;
        public event EventHandler<VoipGroupCall, VoipGroupCallJoinedStateChangedEventArgs> JoinedStateChanged;

        public event EventHandler<VoipGroupCall, VoipGroupCallVerificationStateChangedEventArgs> VerificationStateChanged;

        public event EventHandler<VoipGroupCall, VoipGroupCallMessagesChangedEventArgs> MessagesChanged;
        public event EventHandler<VoipGroupCall, VoipGroupCallMessagesChangedEventArgs> PinnedMessagesChanged;
        public event EventHandler<VoipGroupCall, VoipGroupCallReactionsChangedEventArgs> ReactionsChanged;
        public event EventHandler<VoipGroupCall, VoipGroupCallTopDonorsChangedEventArgs> TopDonorsChanged;
        public event EventHandler<VoipGroupCall, VoipGroupCallTotalStarCountChangedEventArgs> TotalStarCountChanged;

        public event EventHandler<VoipGroupCall, VoipGroupCallStreamStateChangedEventArgs> StreamStateChanged;

        public event EventHandler<VoipGroupCall, VoipGroupCallStreamerChangedEventArgs> StreamerChanged;

        /// <summary>
        /// Every participant TDLib has told us about. Created with the call and kept for
        /// its whole life, rejoins included; views window over it, they don't own it.
        /// </summary>
        public VoipGroupCallParticipants Participants { get; }

        /// <summary>
        /// Whoever was invited from here and hasn't joined yet. Always empty for a call bound to a
        /// chat.
        /// </summary>
        public VoipGroupCallInvitations Invitations { get; }

        /// <summary>
        /// How the invitations the call was created with went, or null if there are none.
        /// </summary>
        public Task<VoipGroupCallInviteResult> InitialInvite => _initialInvite?.Task;

        /// <summary>
        /// True only once: the window reports <see cref="InitialInvite"/>, and there can be more
        /// than one in the life of the call.
        /// </summary>
        public bool TakeInitialInvite()
        {
            return Interlocked.Exchange(ref _initialInviteTaken, 1) == 0;
        }

        public async Task<bool> CanChooseAliasAsync()
        {
            if (Chat == null)
            {
                return false;
            }

            var aliases = _availableAliases;
            if (aliases != null)
            {
                return aliases.TotalCount > 1;
            }

            if (_availableAliasesTask != null)
            {
                var response = await _availableAliasesTask.Task;
                return response?.TotalCount > 1;
            }

            _availableAliasesTask = new TaskCompletionSource<MessageSenders>();

            var result = await CanChooseAliasAsyncInternal(Chat.Id);
            return result?.TotalCount > 1;
        }

        private async Task<MessageSenders> CanChooseAliasAsyncInternal(long chatId)
        {
            var response = await ClientService.SendAsync(new GetVideoChatAvailableParticipants(chatId));
            if (response is MessageSenders senders)
            {
                _availableAliases = senders;
                _availableAliasesTask?.TrySetResult(senders);
                return senders;
            }

            return null;
        }

        private async Task InitializeSystemCallAsync(int callId, string callTitle)
        {
            // Out of VoipCoordinator's _activeLock: the calls below are out of process and may hang.
            await Task.Yield();

            try
            {
                // GetDefault may throw already
                var coordinator = ApiInfo.IsVoipSupported ? VoipCallCoordinator.GetDefault() : null;
                var status = await coordinator.TryReserveCallResourcesAsync();

                if (status == VoipPhoneCallResourceReservationStatus.Success)
                {
                    _coordinator = coordinator;
                    _coordinator.MuteStateChanged += OnMuteStateChanged;

                    // I'm not sure if RequestNewOutgoingCall is the right method to call, but it seem to work.
                    // TODO: this moves the focus from the call window to the main window :(
                    _systemCall = _coordinator.RequestNewOutgoingCall($"{callId}", callTitle, Strings.AppName, VoipPhoneCallMedia.Audio | VoipPhoneCallMedia.Video);
                    _systemCall.TryNotifyCallActive();
                    _systemCall.EndRequested += OnEndRequested;
                }
                else
                {
                    Logger.Error(status);
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex);

                _coordinator?.MuteStateChanged -= OnMuteStateChanged;
                _coordinator = null;

                _systemCall = null;
            }
            WatchDog.TrackEvent("VoipGroupCall", new Properties
            {
                { "Requested", _systemCall != null },
                { "DeviceFamily", Windows.System.Profile.AnalyticsInfo.VersionInfo.DeviceFamily }
            });
        }

        private void OnMuteStateChanged(VoipCallCoordinator sender, MuteChangeEventArgs args)
        {
            IsMuted = args.Muted;
        }

        private void OnEndRequested(VoipPhoneCall sender, CallStateChangeEventArgs args)
        {
            Discard();
        }

        public async Task RejoinAsync(XamlRoot xamlRoot)
        {
            var available = await CanChooseAliasAsyncInternal(_chat.Id);
            if (available != null)
            {
                var popup = new VideoChatAliasesPopup(ClientService, _chat, false, available.Senders);
                popup.RequestedTheme = ElementTheme.Dark;

                var confirm = await popup.ShowQueuedAsync(xamlRoot);
                if (confirm == ModalPopupResult.Primary && (IsJoined || NeedRejoin))
                {
                    Rejoin(popup.SelectedSender);
                }
            }
        }

        private void Rejoin(MessageSender alias)
        {
            _alias = alias;

            lock (_managerLock)
            {
                _manager?.SetConnectionMode(VoipGroupConnectionMode.None, false);
                _manager?.EmitJoinPayload(async (ssrc, payload) =>
                {
                    if (_manager == null)
                    {
                        return;
                    }

                    // A new call has no link until CreateGroupCall answers, and the first attempt
                    // is what sends it: only a rejoin meanwhile waits, not to create a second call.
                    if (_inputGroupCall == null && _inputGroupCallTask != null && Interlocked.Exchange(ref _creating, 1) != 0)
                    {
                        await _inputGroupCallTask.Task;
                    }

                    // Dispose can have run meanwhile, and ends the wait before it clears the field.
                    var manager = _manager;
                    if (manager == null || _isClosed)
                    {
                        return;
                    }

                    var joinParameters = new GroupCallJoinParameters(ssrc, payload, manager.IsMuted, _capturer != null);
                    Function request = _inputGroupCall != null
                        ? new JoinGroupCall(_inputGroupCall, joinParameters)
                        : _inviteUserIds != null
                        ? new CreateGroupCall(joinParameters)
                        : _isLiveStory
                        ? new JoinLiveStory(Id, joinParameters)
                        : new JoinVideoChat(Id, alias, joinParameters, _inviteHash);

                    var response = await SendJoinAsync(request);

                    if (_isClosed)
                    {
                        // The answer itself can have closed it, with no update to tell the coordinator.
                        LifetimeService.Current.Voip.Release(this);

                        // Left while the join was in flight, and it went through anyway.
                        if (response is GroupCallInfo joined)
                        {
                            ClientService.Send(new LeaveGroupCall(joined.GroupCallId));
                        }

                        return;
                    }
                    else if (Id == 0 && response is Error error)
                    {
                        // A link call that never joined: no update will end it, so without this
                        // the window would wait for one forever. A joined call's updates end it.
                        Logger.Error(error.Message);

                        if (_upgraded != null)
                        {
                            // The private call goes on, and its window reports this.
                            _upgraded.TrySetResult(error);
                            CloseLocally();
                            return;
                        }

                        CloseLocally();
                        ShowJoinError(error);
                        return;
                    }

                    if (response is GroupCallInfo info)
                    {
                        response = new Text(info.JoinPayload);

                        if (_replacing != null)
                        {
                            var upgraded = CompleteUpgrade();
                            if (upgraded is false)
                            {
                                return;
                            }
                        }

                        if (_inviteUserIds != null)
                        {
                            InviteInitialUsers(_inviteUserIds);
                            _inviteUserIds = null;
                        }
                    }

                    if (response is Text json && _manager != null)
                    {
                        bool broadcast;
                        if (JsonObject.TryParse(json.TextValue, out JsonObject data))
                        {
                            broadcast = data.GetNamedBoolean("stream", false) || data.GetNamedBoolean("rtmp", false);
                        }
                        else
                        {
                            broadcast = false;
                        }

                        _source = ssrc;

                        // Taken again here: this runs after the awaits above, long after
                        // the lock around EmitJoinPayload was released.
                        lock (_managerLock)
                        {
                            _manager?.SetConnectionMode(broadcast ? VoipGroupConnectionMode.Broadcast : VoipGroupConnectionMode.Rtc, true);
                            _manager?.SetJoinResponsePayload(json.TextValue);
                        }

                        RejoinScreenSharing();
                    }

                    if (IsLiveStory && !IsRtmpStream)
                    {
                        InitializeStreamer();
                    }
                });
            }
        }

        private Task<Td.Api.Object> SendJoinAsync(Function request)
        {
            var completion = new TaskCompletionSource<Td.Api.Object>(TaskCreationOptions.RunContinuationsAsynchronously);

            // Not SendAsync: the updates that follow the answer come on the thread this is called
            // on, and are only recognized once the identifier is known.
            ClientService.Send(request, result =>
            {
                if (result is GroupCallInfo info && !_isClosed)
                {
                    OnIdentified(info.GroupCallId);
                }

                completion.TrySetResult(result);
            });

            return completion.Task;
        }

        private void OnIdentified(int groupCallId)
        {
            Id = groupCallId;

            if (ClientService.TryGetGroupCall(groupCallId, out GroupCall groupCall))
            {
                _inputGroupCall ??= new InputGroupCallLink(groupCall.InviteLink);
                _inputGroupCallTask.TrySetResult(_inputGroupCall);
                Update(groupCall, out _);
            }

            var deferred = _deferred;
            if (deferred == null)
            {
                return;
            }

            _deferred = null;

            foreach (var update in deferred)
            {
                if (update is UpdateGroupCallParticipant participant && participant.GroupCallId == groupCallId)
                {
                    UpdateParticipant(participant.Participant);
                }
                else if (update is UpdateGroupCallVerificationState verificationState && verificationState.GroupCallId == groupCallId)
                {
                    UpdateVerificationState(verificationState.Generation, verificationState.Emojis);
                }
            }
        }

        /// <summary>
        /// Keeps an update that came while this call has no identifier yet, because it may be about
        /// this one: TDLib can report the first participants before it answers the join.
        /// </summary>
        public void Defer(Td.Api.Object update)
        {
            _deferred ??= new();
            _deferred.Add(update);
        }

        private async void InviteInitialUsers(IList<long> userIds)
        {
            if (userIds.Count > 0)
            {
                var result = await Invitations.InviteAsync(userIds, _inviteVideo);
                _initialInvite.TrySetResult(result);
            }
        }

        private async void InitializeStreamer()
        {
            GroupCallParticipant streamerChanged = null;

            var response = await ClientService.SendAsync(new GetLiveStoryStreamer(Id));
            if (response is GroupCallParticipant participant)
            {
                lock (_streamerLock)
                {
                    _streamer = participant;
                    streamerChanged = participant;
                }
            }

            if (streamerChanged != null)
            {
                StreamerChanged?.Invoke(this, new VoipGroupCallStreamerChangedEventArgs(streamerChanged));
            }
        }

        #region Capturing

        public bool CanEnableVideo
        {
            get
            {
                if (CanEnableVideo2)
                {
                    var currentUser = _currentUser;
                    if (currentUser != null)
                    {
                        return !(currentUser.IsMutedForAllUsers && !currentUser.CanUnmuteSelf);
                    }
                }

                return false;
            }
        }

        public bool IsVideoEnabled => _capturer != null;

        public void ToggleCapturing()
        {
            lock (_managerLock)
            {
                if (_manager == null)
                {
                    return;
                }

                if (_capturer != null)
                {
                    _capturer.SetOutput(null);
                    _manager.SetVideoCapture(null);

                    _capturer.Stop();
                    _capturer = null;
                }
                else
                {
                    _capturer = new VoipVideoCapture(_videoInputId);
                    _manager.SetVideoCapture(_capturer);
                }
            }

            ClientService.Send(new ToggleGroupCallIsMyVideoEnabled(Id, _capturer != null));
        }

        #endregion

        #region Screencast

        public bool IsScreenSharing => _screenManager != null && _screenCapturer != null;

        public async void StartScreenSharing(XamlRoot xamlRoot)
        {
            if (_manager == null || _screenManager != null || !VoipScreenCapture.IsSupported())
            {
                return;
            }

            var item = await CaptureSessionService.ChooseAsync(xamlRoot, true);
            if (item == null || _manager == null || _screenManager != null)
            {
                return;
            }

            CreateScreenSharing(new VoipScreenCapture(item.CaptureItem), item.ProcessId);
            RejoinScreenSharing();
        }

        /// <param name="audioProcessId">Whose audio to share with the screen: 0 for none, -1 for
        /// the whole system but this app, otherwise that process and its children.</param>
        private void CreateScreenSharing(VoipScreenCapture capture, long audioProcessId)
        {
            _screenCapturer = capture;
            _screenCapturer.FatalErrorOccurred += OnFatalErrorOccurred;

            // TODO: currently Paused is triggered when frames are dropped as well.
            // This can happen because of high resource usage or even optimization (no changes on the screen => no frames available)
            //_screenDebouncer = new EventDebouncer<bool>(500,
            //    handler => _screenCapturer.Paused += new TypedEventHandler<VoipScreenCapture, bool>(handler),
            //    handler => _screenCapturer.Paused -= new TypedEventHandler<VoipScreenCapture, bool>(handler), true);
            //_screenDebouncer.Invoked += OnPaused;

            var descriptor = new VoipGroupDescriptor
            {
                IsConference = !IsVideoChat,
                VideoContentType = VoipVideoContentType.Screencast,
                VideoCapture = capture,
                AudioProcessId = audioProcessId,
                IsReferenceImpl = UseReferenceImpl
            };

            lock (_managerLock)
            {
                _screenManager = new VoipGroupManager(descriptor);
                _screenManager.SetEncryptDecrypt(EncryptData, DecryptData);
            }
        }

        private void OnPaused(object sender, bool paused)
        {
            ClientService.SendAsync(new ToggleGroupCallScreenSharingIsPaused(Id, paused));
        }

        private void OnFatalErrorOccurred(VoipCaptureBase sender, object args)
        {
            EndScreenSharing();
        }

        private void RejoinScreenSharing()
        {
            lock (_managerLock)
            {
                _screenManager?.SetConnectionMode(VoipGroupConnectionMode.None, false);
                _screenManager?.EmitJoinPayload(async (ssrc, payload) =>
                {
                    var response = await ClientService.SendAsync(new StartGroupCallScreenSharing(Id, ssrc, payload));
                    if (response is Text json)
                    {
                        // See Rejoin: the lock around EmitJoinPayload is long gone by the
                        // time this continuation runs.
                        lock (_managerLock)
                        {
                            if (_screenManager == null)
                            {
                                return;
                            }

                            _screenSource = ssrc;
                            _screenManager.SetConnectionMode(VoipGroupConnectionMode.Rtc, true);
                            _screenManager.SetJoinResponsePayload(json.TextValue);
                        }
                    }
                });
            }
        }

        public void EndScreenSharing()
        {
            // As in Dispose: the lock covers the fields, not the stopping.
            VoipGroupManager screenManager;

            lock (_managerLock)
            {
                screenManager = _screenManager;
                _screenManager = null;

                _screenSource = 0;
            }

            var screenCapturer = _screenCapturer;
            if (screenCapturer != null)
            {
                //_screenDebouncer.Invoked -= OnPaused;
                //_screenDebouncer = null;

                //_screenCapturer.SetOutput(null);
                screenCapturer.FatalErrorOccurred -= OnFatalErrorOccurred;

                _screenCapturer = null;
            }

            if (screenManager != null || screenCapturer != null)
            {
                StopOffThread(() =>
                {
                    if (screenManager != null)
                    {
                        screenManager.SetVideoCapture(null);
                        screenManager.Stop();

                        // Clearing the delegates breaks the native to managed cycle that would
                        // otherwise leak the call, but it has to happen after Stop: until the
                        // instance is gone tgcalls can still ask us to transform a frame.
                        screenManager.SetEncryptDecrypt(null, null);
                    }

                    screenCapturer?.Stop();
                });
            }

            ClientService.Send(new EndGroupCallScreenSharing(Id));
        }

        // Stopping a manager waits for the tgcalls threads behind it to wind down, and one of
        // them can be blocked in a frame transform. Dispose arrives on TDLib's update thread,
        // which is the thread that would answer that transform, and EndScreenSharing is called
        // from the UI thread, which nothing should keep waiting — so neither stops in place.
        private static void StopOffThread(Action teardown)
        {
            _ = Task.Run(teardown);
        }

        #endregion


        public void SetRequestedVideoChannels(IList<VoipVideoChannelInfo> descriptions)
        {
            lock (_managerLock)
            {
                _manager?.SetRequestedVideoChannels(descriptions);
            }
        }

        public void AddIncomingVideoOutput(string endpointId, VoipVideoOutputSink sink)
        {
            lock (_managerLock)
            {
                _manager?.AddIncomingVideoOutput(endpointId, sink);
            }
        }

        public void AddScreenSharingVideoOutput(string endpointId, VoipVideoOutputSink sink)
        {
            lock (_managerLock)
            {
                _screenManager?.AddIncomingVideoOutput(endpointId, sink);
            }
        }

        private async void OnBroadcastTimeRequested(VoipGroupManager sender, BroadcastTimeRequestedEventArgs args)
        {
            if (IsRtmpStream)
            {
                var streamStateChanged = VoipGroupCallStreamState.Unknown;

                var response = await ClientService.SendAsync(new GetGroupCallStreams(Id));
                if (response is GroupCallStreams streams && streams.Streams.Count > 0)
                {
                    // The edge is a part past the stream's last timestamp, read from channel 1 at scale 0, the one
                    // unified parts are fetched from: the list comes in no fixed order and may repeat a channel.
                    long timeOffset = -1;

                    foreach (var stream in streams.Streams)
                    {
                        if (stream.ChannelId == 1 && stream.Scale == 0)
                        {
                            timeOffset = Math.Max(timeOffset, stream.TimeOffset);
                        }
                    }

                    if (timeOffset < 0)
                    {
                        timeOffset = streams.Streams[0].TimeOffset;
                    }

                    args.Deferral(timeOffset + 1000);

                    lock (_streamStateLock)
                    {
                        if (_streamState != VoipGroupCallStreamState.Available)
                        {
                            _streamState = VoipGroupCallStreamState.Available;
                            streamStateChanged = VoipGroupCallStreamState.Available;
                        }
                    }
                }
                else
                {
                    // 0 is no stream yet, asked again in a second; an error falls back to the server's time.
                    args.Deferral(response is Error ? ClientService.UnixTimeMilliseconds : 0);

                    lock (_streamStateLock)
                    {
                        if (_streamState != VoipGroupCallStreamState.NotAvailable)
                        {
                            _streamState = VoipGroupCallStreamState.NotAvailable;
                            streamStateChanged = VoipGroupCallStreamState.NotAvailable;
                        }
                    }
                }

                if (streamStateChanged != VoipGroupCallStreamState.Unknown)
                {
                    StreamStateChanged?.Invoke(this, new VoipGroupCallStreamStateChangedEventArgs(streamStateChanged));
                }
            }
            else
            {
                args.Deferral(ClientService.UnixTimeMilliseconds);
            }
        }

        private async void OnAudioBroadcastPartRequested(VoipGroupManager sender, AudioBroadcastPartRequestedEventArgs args)
        {
            var response = await ClientService.SendAsync(new GetGroupCallStreamSegment(Id, args.Time, args.Scale, 0, null));
            AnswerBroadcastPart(args.Deferral, response);
        }

        private async void OnVideoBroadcastPartRequested(VoipGroupManager sender, VideoBroadcastPartRequestedEventArgs args)
        {
            GroupCallVideoQuality videoQuality = args.VideoQuality switch
            {
                VoipVideoChannelQuality.Thumbnail => new GroupCallVideoQualityThumbnail(),
                VoipVideoChannelQuality.Medium => new GroupCallVideoQualityMedium(),
                VoipVideoChannelQuality.Full => new GroupCallVideoQualityFull(),
                _ => null
            };

            var response = await ClientService.SendAsync(new GetGroupCallStreamSegment(Id, args.Time, args.Scale, args.ChannelId, videoQuality));
            AnswerBroadcastPart(args.Deferral, response);
        }

        private void AnswerBroadcastPart(BroadcastPartRequestedDeferral deferral, Object response)
        {
            if (response is Data data)
            {
                deferral(BroadcastPartStatus.Success, ClientService.UnixTimeMilliseconds, data.DataValue);
            }
            else
            {
                deferral(GetBroadcastPartStatus(response as Error), ClientService.UnixTimeMilliseconds, null);
            }
        }

        private static BroadcastPartStatus GetBroadcastPartStatus(Error error)
        {
            if (error == null)
            {
                return BroadcastPartStatus.ResyncNeeded;
            }

            // TIME_TOO_BIG is a part the server has not cut yet; a flood wait and an answer TDLib could not read
            // (the CDN redirect among them) are worth asking again too.
            if (error.Code == 429
                || error.Message.StartsWith("FLOOD_WAIT", StringComparison.Ordinal)
                || error.Message.Contains("TIME_TOO_BIG")
                || error.Message.Contains("Receive unexpected server response"))
            {
                return BroadcastPartStatus.NotReady;
            }

            if (error.Message.Contains("GROUPCALL_JOIN_MISSING"))
            {
                return BroadcastPartStatus.RejoinNeeded;
            }

            return BroadcastPartStatus.ResyncNeeded;
        }

        private void OnRejoinRequested(VoipGroupManager sender, object args)
        {
            // TDLib sees the same GROUPCALL_JOIN_MISSING and raises need_rejoin, which is what rejoins the call.
            Logger.Info("Broadcast asked to rejoin");
        }

        private async void OnMediaChannelDescriptionsRequested(VoipGroupManager sender, MediaChannelDescriptionsRequestedEventArgs args)
        {
            HashSet<int> unknownSources = null;

            var participants = Participants;
            var result = new List<VoipMediaChannelDescription>(args.AudioSourceIds.Count);

            foreach (var ssrc in args.AudioSourceIds)
            {
                if (participants.TryGetByAudioSource((int)ssrc, out GroupCallParticipant participant))
                {
                    result.Add(new VoipMediaChannelDescription
                    {
                        AudioSource = participant.AudioSourceId,
                        UserId = participant.ParticipantId.ToId()
                    });
                }
                else
                {
                    unknownSources ??= new HashSet<int>();
                    unknownSources.Add((int)ssrc);
                }
            }

            if (unknownSources?.Count > 0 && Id != 0)
            {
                // Currently tgcalls always passes a single ssrc requestMediaChannelDescriptions,
                // so it's fine to call SetGroupCallParticipantIsSpeaking that will load the participant if missing
                foreach (var ssrc in unknownSources)
                {
                    await ClientService.SendAsync(new SetGroupCallParticipantIsSpeaking(Id, ssrc, true));
                }

                // Only the ones that were missing: the first pass already added every
                // source it could resolve, and walking the whole list again would add
                // those a second time.
                foreach (var ssrc in unknownSources)
                {
                    if (participants.TryGetByAudioSource(ssrc, out GroupCallParticipant participant))
                    {
                        result.Add(new VoipMediaChannelDescription
                        {
                            AudioSource = participant.AudioSourceId,
                            UserId = participant.ParticipantId.ToId()
                        });
                    }
                }
            }

            args.Deferral(result);
        }

        private void OnNetworkStateUpdated(VoipGroupManager sender, GroupNetworkStateChangedEventArgs args)
        {
            //if (_isConnected && !connected)
            //{
            //    _connectingTimer.Change(5000, Timeout.Infinite);
            //}
            //else
            //{
            //    _connectingTimer.Change(Timeout.Infinite, Timeout.Infinite);
            //}

            Logger.Info(string.Format("Connected: {0}", args.IsConnected));

            _isConnected = args.IsConnected;

            // After an upgrade from here nobody else is in the call yet: the other party still needs
            // the private call's engine until they join, which UpdateParticipant sees.
            if (args.IsConnected && Volatile.Read(ref _expectedUserId) == 0)
            {
                EndHandover();
            }

            NetworkStateChanged?.Invoke(this, new VoipGroupCallNetworkStateChangedEventArgs(args.IsConnected, args.IsTransitioningFromBroadcastToRtc));
        }

        private Dictionary<int, SpeakingParticipant> _speakingParticipants = new();

        private readonly struct SpeakingParticipant
        {
            public readonly ulong Timestamp;
            public readonly float Level;

            public SpeakingParticipant(ulong timestamp, float level)
            {
                Timestamp = timestamp;
                Level = level;
            }
        }

        private void OnAudioLevelsUpdated(VoipGroupManager sender, IList<VoipGroupParticipant> levels)
        {
            const float speakingLevelThreshold = 0.1f;
            const int cutoffTimeout = 3000;
            const int silentTimeout = 2000;

            var timestamp = Logger.TickCount;

            Dictionary<int, SpeakingParticipant> validSpeakers = null;
            HashSet<int> silentParticipants = new();

            foreach (var level in levels)
            {
                if (level.Level > speakingLevelThreshold && level.IsSpeaking)
                {
                    validSpeakers ??= new();
                    validSpeakers[level.AudioSource] = new SpeakingParticipant(timestamp, level.Level);
                }
                else
                {
                    silentParticipants.Add(level.AudioSource);
                }
            }

            foreach (var item in _speakingParticipants)
            {
                if (validSpeakers != null && validSpeakers.ContainsKey(item.Key))
                {
                    continue;
                }

                var delta = timestamp - item.Value.Timestamp;

                if (silentParticipants != null && silentParticipants.Contains(item.Key))
                {
                    if (delta < silentTimeout)
                    {
                        validSpeakers ??= new();
                        validSpeakers[item.Key] = item.Value;
                    }
                }
                else if (delta < cutoffTimeout)
                {
                    validSpeakers ??= new();
                    validSpeakers[item.Key] = item.Value;
                }
            }

            foreach (var item in levels)
            {
                var prevSpeaking = _speakingParticipants != null && _speakingParticipants.ContainsKey(item.AudioSource);
                var nextSpeaking = validSpeakers != null && validSpeakers.ContainsKey(item.AudioSource);

                if (nextSpeaking != prevSpeaking)
                {
                    ClientService.Send(new SetGroupCallParticipantIsSpeaking(Id, item.AudioSource, nextSpeaking));
                }
            }

            if (validSpeakers != null)
            {
                _speakingParticipants = validSpeakers;
            }
            else
            {
                _speakingParticipants.Clear();
            }

            AudioLevelsUpdated?.Invoke(this, levels);
        }

        public override void Discard()
        {
            Discard(false);
        }

        public void Discard(bool end)
        {
            if (Id == 0 && _inputGroupCallTask != null)
            {
                // Not bound to a chat and not joined yet: TDLib has no call to leave, and would
                // send no update ending this one.
                CloseLocally();
            }
            else if (ScheduledStartDate > 0)
            {
                ThreadPool.QueueUserWorkItem(state => Aggregator.Publish(new UpdateGroupCall(new GroupCall(Id, UniqueId, Title, InviteLink, PaidMessageStarCount, ScheduledStartDate, EnabledStartNotification, IsActive, IsVideoChat, IsLiveStory, IsRtmpStream, false, false, IsOwned, CanBeManaged, ParticipantCount, HasHiddenListeners, LoadedAllParticipants, MessageSenderId, RecentSpeakers, IsMyVideoEnabled, IsMyVideoPaused, CanEnableVideo2, MuteNewParticipants, CanToggleMuteNewParticipants, CanSendMessages, AreMessagesAllowed, CanToggleAreMessagesAllowed, CanDeleteMessages, RecordDuration, IsVideoRecorded, Duration))));
            }
            else if (end)
            {
                _isLeaving = true;
                ClientService.Send(new EndGroupCall(Id));
            }
            else
            {
                _isLeaving = true;
                ClientService.Send(new LeaveGroupCall(Id));
            }
        }

        /// <summary>
        /// Ends a call TDLib has no joined call for: left before the join, or a join that failed.
        /// </summary>
        private void CloseLocally()
        {
            if (Interlocked.Exchange(ref _closedLocally, 1) != 0)
            {
                return;
            }

            Dispose();

            if (_inputGroupCall is InputGroupCallMessage invitation)
            {
                // Or whoever sent it keeps calling.
                ClientService.Send(new DeclineGroupCallInvitation(invitation.ChatId, invitation.MessageId));
            }

            // Closes the window, which checks IsClosed. Raised by hand because no update will.
            Volatile.Read(ref JoinedStateChanged)?.Invoke(this, new VoipGroupCallJoinedStateChangedEventArgs(false, false));

            if (_isUpgrade)
            {
                CloseUpgradedWindow();
            }

            LifetimeService.Current.Voip.Release(this);
        }

        private void EndHandover()
        {
            Interlocked.Exchange(ref _upgradedFrom, null)?.EndHandover();
        }

        private void Dispose()
        {
            //_call = null;
            //_chat = null;

            EndHandover();

            _isScheduled = false;
            _isConnected = false;
            _isClosed = true;

            // Before anything below can block: a frame transform waiting on TDLib would
            // never be answered, since this runs on the thread that answers.
            _disposing.Cancel();

            _alias = null;
            _availableAliases = null;
            _availableAliasesTask?.TrySetResult(null);

            // Lets go of a rejoin waiting for a call that will not be created any more.
            _inputGroupCallTask?.TrySetResult(null);

            _upgraded?.TrySetResult(null);

            Invitations.Close();

            _devices.Changed -= OnDeviceChanged;
            _devices.Stop();

            StopMemorySampling();

            // This runs on TDLib's update thread, not the UI thread, which is the whole
            // reason the lock exists: the UI thread calls into the manager meanwhile.
            // Only the fields are cleared under it — stopping takes as long as tgcalls
            // needs, and the UI thread would be waiting on the lock all the while.
            VoipGroupManager manager;
            VoipVideoCapture capturer;

            lock (_managerLock)
            {
                manager = _manager;
                _manager = null;

                capturer = _capturer;
                _capturer = null;

                _source = 0;
            }

            if (manager != null)
            {
                manager.NetworkStateUpdated -= OnNetworkStateUpdated;
                manager.AudioLevelsUpdated -= OnAudioLevelsUpdated;
                manager.BroadcastTimeRequested -= OnBroadcastTimeRequested;
                manager.AudioBroadcastPartRequested -= OnAudioBroadcastPartRequested;
                manager.VideoBroadcastPartRequested -= OnVideoBroadcastPartRequested;
                manager.RejoinRequested -= OnRejoinRequested;
                manager.MediaChannelDescriptionsRequested -= OnMediaChannelDescriptionsRequested;
            }

            // Nothing can reach either of them through the fields any more, so the rest of
            // the teardown is safe to finish on its own thread. See StopOffThread.
            if (manager != null || capturer != null)
            {
                StopOffThread(() =>
                {
                    if (manager != null)
                    {
                        manager.SetVideoCapture(null);
                        manager.Stop();

                        // See EndScreenSharing: the delegates have to outlive the instance.
                        manager.SetEncryptDecrypt(null, null);
                    }

                    if (capturer != null)
                    {
                        capturer.SetOutput(null);
                        capturer.Stop();
                    }
                });
            }

            EndScreenSharing();

            DisposeSystemCall();
        }

        /// <summary>
        /// Releases the system call registration. Does nothing when none was reserved,
        /// so it is safe both before <see cref="InitializeSystemCallAsync"/> has run and
        /// after a previous release.
        /// </summary>
        private void DisposeSystemCall()
        {
            try
            {
                if (_coordinator != null)
                {
                    _coordinator.MuteStateChanged -= OnMuteStateChanged;
                    _coordinator = null;
                }

                if (_systemCall != null)
                {
                    _systemCall.TryNotifyCallEnded();
                    _systemCall.EndRequested -= OnEndRequested;
                    _systemCall = null;
                }
            }
            catch
            {
                _coordinator = null;
                _systemCall = null;
            }
        }

        public MediaDeviceTracker Devices => _devices;

        private string _videoInputId = string.Empty;
        public override string VideoInputId
        {
            get => _videoInputId;
            set
            {
                _devices.Track(MediaDeviceClass.VideoInput, value);
                _capturer?.SwitchToDevice(_videoInputId = value);
            }
        }

        private string _audioInputId = string.Empty;
        public override string AudioInputId
        {
            get => _audioInputId;
            set
            {
                _devices.Track(MediaDeviceClass.AudioInput, value);

                lock (_managerLock)
                {
                    _manager?.SetAudioInputDevice(_audioInputId = value);
                }
            }
        }

        private string _audioOutputId = string.Empty;
        public override string AudioOutputId
        {
            get => _audioOutputId;
            set
            {
                _devices.Track(MediaDeviceClass.AudioOutput, value);

                lock (_managerLock)
                {
                    _manager?.SetAudioOutputDevice(_audioOutputId = value);
                }
            }
        }

        private void OnDeviceChanged(object sender, MediaDeviceChangedEventArgs e)
        {
            lock (_managerLock)
            {
                switch (e.DeviceClass)
                {
                    case MediaDeviceClass.VideoInput:
                        _capturer?.SwitchToDevice(_videoInputId = e.DeviceId);
                        break;
                    case MediaDeviceClass.AudioInput:
                        _manager?.SetAudioInputDevice(_audioInputId = e.DeviceId);
                        break;
                    case MediaDeviceClass.AudioOutput:
                        _manager?.SetAudioOutputDevice(_audioOutputId = e.DeviceId);
                        break;
                }
            }
        }

        public bool IsMuted
        {
            get => _manager?.IsMuted ?? true;
            set
            {
                GroupCallParticipant currentUser;
                bool changed;

                lock (_managerLock)
                {
                    currentUser = _currentUser;
                    changed = _manager != null && _manager.IsMuted != value && (currentUser != null || _chat == null);

                    if (changed)
                    {
                        _manager.IsMuted = value;
                        _syncMuted |= currentUser == null;
                        Volatile.Read(ref _upgradedFrom)?.MuteHandover(value);
                    }
                }

                if (changed)
                {
                    if (currentUser != null)
                    {
                        ClientService.Send(new ToggleGroupCallParticipantIsMuted(Id, currentUser.ParticipantId, value));
                    }

                    MutedChanged?.Invoke(this, EventArgs.Empty);

                    _coordinator?.TryNotifyMutedChanged(value);
                }
                else
                {
                    _coordinator?.TryNotifyMutedChanged(true);
                }
            }
        }

        public event EventHandler<VoipGroupCall, EventArgs> MutedChanged;
        public event EventHandler<VoipGroupCall, IList<VoipGroupParticipant>> AudioLevelsUpdated;

        public bool IsNoiseSuppressionEnabled
        {
            get => _manager?.IsNoiseSuppressionEnabled ?? false;
            set
            {
                lock (_managerLock)
                {
                    _manager?.IsNoiseSuppressionEnabled = value;
                }

                AppSettings.VoIP.IsNoiseSuppressionEnabled = value;
            }
        }

        private double _volumeLevel = 1;
        public double VolumeLevel
        {
            get => _volumeLevel;
            set
            {
                lock (_managerLock)
                {
                    _manager?.SetVolume(1, _volumeLevel = value);
                }
            }
        }

        public bool IsClosed => _isClosed;

        public void Handle(UpdateGroupCall update)
        {
            Update(update.GroupCall, out bool closed);

            if (closed)
            {
                Aggregator.Unsubscribe(this);
            }
        }

        public void Handle(UpdateGroupCallParticipant update)
        {
            UpdateParticipant(update.Participant);
        }

        public void Handle(UpdateGroupCallVerificationState update)
        {
            UpdateVerificationState(update.Generation, update.Emojis);
        }

        public void Handle(UpdateGroupCallMessageSendFailed update)
        {
            Logger.Info(update);
        }

        public void Handle(UpdateGroupCallMessagesDeleted update)
        {
            UpdateMessagesDeleted(update.MessageIds);
        }

        public void Handle(UpdateNewGroupCallMessage update)
        {
            UpdateNewMessage(update.Message);
        }

        public void Handle(UpdateNewGroupCallPaidReaction update)
        {
            ReactionsChanged?.Invoke(this, new VoipGroupCallReactionsChangedEventArgs(update.SenderId, update.StarCount));
        }

        public void Handle(UpdateLiveStoryTopDonors update)
        {
            var topDonorsChanged = default(Vector<PaidReactor>);
            var totalStarCountChanged = -1L;

            lock (_topDonorsLock)
            {
                var prevSorted = _topDonors.Where(x => x.IsTop).OrderByDescending(x => x.StarCount).ToVector();
                var nextSorted = update.Donors.TopDonors.Where(x => x.IsTop).OrderByDescending(x => x.StarCount).ToVector();

                if (prevSorted.Count == nextSorted.Count)
                {
                    for (int i = 0; i < prevSorted.Count; i++)
                    {
                        if (!prevSorted[i].SenderId.AreTheSame(nextSorted[i].SenderId))
                        {
                            topDonorsChanged = nextSorted;
                            break;
                        }
                    }
                }
                else
                {
                    topDonorsChanged = nextSorted;
                }

                if (topDonorsChanged != null)
                {
                    _topDonors.Clear();
                    _topDonors.AddRange(nextSorted);
                }

                if (_totalStarCount != update.Donors.TotalStarCount)
                {
                    _totalStarCount = update.Donors.TotalStarCount;
                    totalStarCountChanged = update.Donors.TotalStarCount;
                }
            }

            if (topDonorsChanged != null)
            {
                TopDonorsChanged?.Invoke(this, new VoipGroupCallTopDonorsChangedEventArgs(topDonorsChanged));
            }

            if (totalStarCountChanged != -1)
            {
                TotalStarCountChanged?.Invoke(this, new VoipGroupCallTotalStarCountChangedEventArgs(totalStarCountChanged));
            }
        }

        public void Update(GroupCall call, out bool closed)
        {
            closed = false;

            var isJoined = IsJoined;
            var needRejoin = NeedRejoin;

            Duration = call.Duration;
            IsVideoRecorded = call.IsVideoRecorded;
            RecordDuration = call.RecordDuration;
            CanToggleMuteNewParticipants = call.CanToggleMuteNewParticipants;
            CanSendMessages = call.CanSendMessages;
            AreMessagesAllowed = call.AreMessagesAllowed;
            CanToggleAreMessagesAllowed = call.AreMessagesAllowed;
            MuteNewParticipants = call.MuteNewParticipants;
            CanEnableVideo2 = call.CanEnableVideo;
            IsMyVideoPaused = call.IsMyVideoPaused;
            IsMyVideoEnabled = call.IsMyVideoEnabled;
            RecentSpeakers = call.RecentSpeakers;
            LoadedAllParticipants = call.LoadedAllParticipants;
            HasHiddenListeners = call.HasHiddenListeners;
            ParticipantCount = call.ParticipantCount;
            CanBeManaged = call.CanBeManaged;
            NeedRejoin = call.NeedRejoin;
            IsJoined = call.IsJoined;
            IsRtmpStream = call.IsRtmpStream;
            IsActive = call.IsActive;
            EnabledStartNotification = call.EnabledStartNotification;
            ScheduledStartDate = call.ScheduledStartDate;
            MessageSenderId = call.MessageSenderId;
            PaidMessageStarCount = call.PaidMessageStarCount;
            Title = call.Title;
            IsOwned = call.IsOwned;
            InviteLink = call.InviteLink;
            UniqueId = call.UniqueId;
            Id = call.Id;

            if (_inputGroupCall is InputGroupCallLink link && !string.IsNullOrEmpty(call.InviteLink) && link.Link != call.InviteLink)
            {
                // The owner revoked the link this joined with: a rejoin needs the new one.
                _inputGroupCall = new InputGroupCallLink(call.InviteLink);
            }

            if (call.IsJoined || call.NeedRejoin || _isScheduled != (call.ScheduledStartDate > 0))
            {
                if (call.NeedRejoin || _isScheduled != (call.ScheduledStartDate > 0))
                {
                    Rejoin(_alias);
                }

                _isScheduled = call.ScheduledStartDate > 0;
            }
            else if (call.IsJoined != (isJoined || needRejoin))
            {
                Dispose();
                Discard();
                closed = true;
            }

            if (isJoined != IsJoined || needRejoin != NeedRejoin)
            {
                JoinedStateChanged?.Invoke(this, new VoipGroupCallJoinedStateChangedEventArgs(IsJoined, NeedRejoin));
            }

            RaiseChanged();
        }

        public void UpdateParticipant(GroupCallParticipant participant)
        {
            // From here on, the merged instance: the one every view is bound to, so that
            // CurrentUser and the row in the list are the same object. The merge has
            // already overwritten the previous state, so what went away is only readable
            // off the diff.
            var changed = Participants.Update(participant);
            participant = changed.Participant;

            if (changed.Order.Length > 0 && participant.ParticipantId is MessageSenderUser user)
            {
                Invitations.Remove(user.UserId);

                if (user.UserId == _expectedUserId)
                {
                    // Once: every later update about them would put it off again.
                    Volatile.Write(ref _expectedUserId, 0);
                    Volatile.Read(ref _upgradedFrom)?.EndHandoverSoon();
                }
            }

            if (participant.IsCurrentUser)
            {
                // User got muted by admins, update local state
                if (participant.IsMutedForAllUsers && !participant.CanUnmuteSelf)
                {
                    lock (_managerLock)
                    {
                        // Was an unconditional dereference: this runs on TDLib's update
                        // thread and Dispose can have cleared the field already.
                        if (_manager != null)
                        {
                            _manager.IsMuted = true;
                        }

                        if (changed.RemovedVideoInfo?[1] != null && participant.VideoInfo == null && _capturer != null)
                        {
                            _capturer.SetOutput(null);
                            _manager?.SetVideoCapture(null);

                            _capturer.Stop();
                            _capturer = null;
                        }
                    }

                    if (changed.RemovedVideoInfo?[0] != null && participant.ScreenSharingVideoInfo == null && _screenCapturer != null)
                    {
                        EndScreenSharing();
                    }
                }
                else if (changed.RemovedVideoInfo?[0] != null && participant.ScreenSharingVideoInfo == null && _screenCapturer != null)
                {
                    RejoinScreenSharing();
                }

                bool syncMuted;
                bool muted;

                lock (_managerLock)
                {
                    _currentUser = participant;

                    muted = _manager?.IsMuted ?? true;
                    syncMuted = _syncMuted && participant.IsMutedForAllUsers != muted;

                    _syncMuted = false;
                }

                if (syncMuted)
                {
                    ClientService.Send(new ToggleGroupCallParticipantIsMuted(Id, participant.ParticipantId, muted));
                }

                RaiseChanged();
            }

            // Reading into a local kept this from throwing, but not from calling into an
            // instance Dispose had already stopped.
            lock (_managerLock)
            {
                if (_manager == null)
                {
                    return;
                }

                var volume = participant.IsMutedForCurrentUser
                    ? 0
                    : participant.VolumeLevel / 10000d;

                _manager.SetVolume(participant.AudioSourceId, volume);
                _manager.SetVolume(participant.ScreenSharingAudioSourceId, volume);
            }
        }

        public void UpdateVerificationState(int generation, Vector<string> emojis)
        {
            VerificationState = new VoipGroupCallVerificationStateChangedEventArgs(generation, emojis);
            VerificationStateChanged?.Invoke(this, new VoipGroupCallVerificationStateChangedEventArgs(generation, emojis));
        }

        public void UpdateMessagesDeleted(Vector<int> messageIds)
        {
            var hash = messageIds.ToHashSet();

            var deleted = default(List<GroupCallMessage>);
            var added = default(List<GroupCallMessage>);
            var removed = default(List<GroupCallMessage>);

            lock (_messagesLock)
            {
                for (int i = 0; i < _messages.Count; i++)
                {
                    var message = _messages[i];
                    if (hash.Contains(message.MessageId))
                    {
                        deleted ??= [];
                        deleted.Add(message);

                        _messages.Remove(message);
                        UpdatePinnedMessagesLocked(message, true, out var addedTemp, out var removedTemp);

                        if (removedTemp != null)
                        {
                            removed ??= [];
                            removed.Add(removedTemp);
                        }

                        if (addedTemp != null)
                        {
                            added ??= [];
                            added.Add(addedTemp);
                        }

                        i--;
                    }
                }
            }

            if (deleted != null)
            {
                foreach (var message in deleted)
                {
                    MessagesChanged?.Invoke(this, new VoipGroupCallMessagesChangedEventArgs(message, true));
                }
            }

            if (removed != null)
            {
                foreach (var message in removed)
                {
                    PinnedMessagesChanged?.Invoke(this, new VoipGroupCallMessagesChangedEventArgs(message, true));
                }
            }

            if (added != null)
            {
                foreach (var message in added)
                {
                    PinnedMessagesChanged?.Invoke(this, new VoipGroupCallMessagesChangedEventArgs(message, false));
                }
            }
        }

        public void UpdateNewMessage(GroupCallMessage message)
        {
            GroupCallMessage added;
            GroupCallMessage removed;

            lock (_messagesLock)
            {
                UpdatePinnedMessagesLocked(message, false, out added, out removed);

                _messages.Add(message);
            }

            MessagesChanged?.Invoke(this, new VoipGroupCallMessagesChangedEventArgs(message, false));

            if (removed != null)
            {
                PinnedMessagesChanged?.Invoke(this, new VoipGroupCallMessagesChangedEventArgs(removed, true));
            }

            if (added != null)
            {
                PinnedMessagesChanged?.Invoke(this, new VoipGroupCallMessagesChangedEventArgs(added, false));
            }
        }

        private void UpdatePinnedMessagesLocked(GroupCallMessage message, bool expired, out GroupCallMessage added, out GroupCallMessage removed)
        {
            added = null;
            removed = null;

            var now = ClientService.UnixTime;

            if (expired)
            {
                _pinnedMessages.Remove(message);
                removed = message;

                var prev = _messages.FirstOrDefault(x => x.SenderId.AreTheSame(message.SenderId));
                if (prev != null)
                {
                    var expiration = GetExpiration(prev.Date, prev.PaidMessageStarCount);
                    if (expiration > now)
                    {
                        _pinnedMessages.Add(prev);
                        added = prev;
                    }
                }
            }
            else
            {
                var prev = _pinnedMessages.FirstOrDefault(x => x.SenderId.AreTheSame(message.SenderId));
                var prevExpiration = prev != null ? GetExpiration(prev.Date, prev.PaidMessageStarCount) : now;

                var expiration = GetExpiration(message.Date, message.PaidMessageStarCount);
                if (expiration > prevExpiration && expiration > now)
                {
                    if (prev != null)
                    {
                        _pinnedMessages.Remove(prev);
                        removed = prev;
                    }

                    _pinnedMessages.Add(message);
                    added = message;
                }
            }

            if (_pinnedMessages.Empty())
            {
                _pinnedMessagesTimer?.Dispose();
                _pinnedMessagesTimer = null;
            }
            else if (_pinnedMessagesTimer == null)
            {
                _pinnedMessagesTimer = new Timer(OnPinnedMessagesTick);
                _pinnedMessagesTimer.Change(1000, 1000);
            }
        }

        private void OnPinnedMessagesTick(object state)
        {
            var now = ClientService.UnixTime;

            var deleted = default(List<GroupCallMessage>);

            lock (_messagesLock)
            {
                for (int i = 0; i < _pinnedMessages.Count; i++)
                {
                    var message = _pinnedMessages[i];
                    var expiration = GetExpiration(message.Date, message.PaidMessageStarCount);

                    if (expiration < now)
                    {
                        deleted ??= [];
                        deleted.Add(message);

                        _pinnedMessages.Remove(message);
                        i--;
                    }
                }

                if (_pinnedMessages.Empty())
                {
                    _pinnedMessagesTimer?.Dispose();
                    _pinnedMessagesTimer = null;
                }
            }

            if (deleted != null)
            {
                foreach (var message in deleted)
                {
                    PinnedMessagesChanged?.Invoke(this, new VoipGroupCallMessagesChangedEventArgs(message, true));
                }
            }
        }

        private long GetExpiration(int date, long starCount)
        {
            if (ClientService.TryGetGroupCallMessageLevel(starCount, out GroupCallMessageLevel level))
            {
                if (level.PinDuration > 0)
                {
                    return date + level.PinDuration;
                }
            }

            return 0;
        }

        public void SendMessage(FormattedText text, long paidMessageStarCount = 0)
        {
            ClientService.Send(new SendGroupCallMessage(Id, text, paidMessageStarCount));
        }

        public string GetTitle()
        {
            if (_chat != null)
            {
                if (string.IsNullOrEmpty(Title))
                {
                    return _chat.Title;
                }

                return Title;
            }

            return Strings.ConferenceChat;
        }

        public Chat Chat => _chat;
        public bool IsChannel => IsRtmpStream is true || (_chat?.Type is ChatTypeSupergroup super && super.IsChannel);
        //public GroupCall Call => _call;
        public GroupCallParticipant CurrentUser => _currentUser;

        /// <summary>
        /// True, if the current user can invite people to the video chat of a group. Who joined as
        /// a chat can't: the server refuses it.
        /// </summary>
        public bool CanInviteMembers => _chat != null
            && !IsChannel
            && _currentUser?.ParticipantId is MessageSenderUser
            && _chat.CanSendBasicMessages(ClientService);

        /// <summary>
        /// Call duration, in seconds; for ended calls only.
        /// </summary>
        public int Duration { get; private set; }

        /// <summary>
        /// True, if a video file is being recorded for the call.
        /// </summary>
        public bool IsVideoRecorded { get; private set; }

        /// <summary>
        /// Duration of the ongoing group call recording, in seconds; 0 if none. An updateGroupCall
        /// update is not triggered when value of this field changes, but the same recording
        /// goes on.
        /// </summary>
        public int RecordDuration { get; private set; }

        /// <summary>
        /// True, if the current user can enable or disable MuteNewParticipants setting.
        /// </summary>
        public bool CanToggleMuteNewParticipants { get; private set; }

        /// <summary>
        /// True, if users can send messages to the group call.
        /// </summary>
        public bool CanSendMessages { get; private set; }

        /// <summary>
        /// True, if users can send messages to the group call.
        /// </summary>
        public bool AreMessagesAllowed { get; private set; }

        /// <summary>
        /// True, if the current user can enable or disable sending messages in the group
        /// call.
        /// </summary>
        public bool CanToggleAreMessagesAllowed { get; private set; }

        public bool CanDeleteMessages { get; private set; }

        /// <summary>
        /// True, if only group call administrators can unmute new participants.
        /// </summary>
        public bool MuteNewParticipants { get; private set; }

        /// <summary>
        /// True, if the current user can broadcast video or share screen.
        /// </summary>
        public bool CanEnableVideo2 { get; private set; }

        /// <summary>
        /// True, if the current user's video is paused.
        /// </summary>
        public bool IsMyVideoPaused { get; private set; }

        /// <summary>
        /// True, if the current user's video is enabled.
        /// </summary>
        public bool IsMyVideoEnabled { get; private set; }

        /// <summary>
        /// At most 3 recently speaking users in the group call.
        /// </summary>
        public Vector<GroupCallRecentSpeaker> RecentSpeakers { get; private set; }

        /// <summary>
        /// True, if all group call participants are loaded.
        /// </summary>
        public bool LoadedAllParticipants { get; private set; }

        public MessageSender MessageSenderId { get; private set; }

        /// <summary>
        /// True, if group call participants, which are muted, aren't returned in participant
        /// list.
        /// </summary>
        public bool HasHiddenListeners { get; private set; }

        /// <summary>
        /// Number of participants in the group call.
        /// </summary>
        public int ParticipantCount { get; private set; }

        /// <summary>
        /// True, if the current user can manage the group call.
        /// </summary>
        public bool CanBeManaged { get; private set; }

        /// <summary>
        /// True, if user was kicked from the call because of network loss and the call needs
        /// to be rejoined.
        /// </summary>
        public bool NeedRejoin { get; private set; }

        /// <summary>
        /// True, if the call is joined.
        /// </summary>
        public bool IsJoined { get; private set; }

        /// <summary>
        /// True, if the chat is an RTMP stream instead of an ordinary video chat.
        /// </summary>
        public bool IsRtmpStream { get; private set; }

        /// <summary>
        /// True, if the call is active.
        /// </summary>
        public bool IsActive { get; private set; }

        /// <summary>
        /// True, if the group call is scheduled and the current user will receive a notification
        /// when the group call starts.
        /// </summary>
        public bool EnabledStartNotification { get; private set; }

        /// <summary>
        /// Point in time (Unix timestamp) when the group call is expected to be started
        /// by an administrator; 0 if it is already active or was ended.
        /// </summary>
        public int ScheduledStartDate { get; private set; }

        /// <summary>
        /// Group call title.
        /// </summary>
        public string Title { get; private set; }

        /// <summary>
        /// True, if the user is the owner of the call and can end the call, change volume
        /// level of other users, or ban users there; for group calls that aren't bound to
        /// a chat.
        /// </summary>
        public bool IsOwned { get; private set; }

        /// <summary>
        /// True, if the chat is bound to a chat.
        /// </summary>
        public bool IsVideoChat { get; private set; }

        public bool IsLiveStory { get; private set; }

        // The server can roll group calls back to the custom engine.
        private bool UseReferenceImpl => ClientService.Config.GetNamedBoolean("unigram_calls_group_reference_impl", true);

        // Either a switch or the figure itself.
        private int DredFixedPacketLossPercent => ClientService.Config.GetNamedValue("group_call_dred_loss")?.Value switch
        {
            JsonValueBoolean value => value.Value ? 25 : 0,
            JsonValueNumber value => (int)Math.Clamp(value.Value, 0, 100),
            _ => 25
        };

        /// <summary>
        /// Invite link for the group call; for group calls that aren't bound to a chat.
        /// </summary>
        public string InviteLink { get; private set; }

        public long PaidMessageStarCount { get; private set; }

        /// <summary>
        /// Group call identifier.
        /// </summary>
        public int Id { get; private set; }

        public long UniqueId { get; private set; }

        public InputGroupCall InputId => _inputGroupCall;

        public int Source => _source;

        public bool IsConnected => _isConnected;

        private async Task CreateWindowAsync(bool upgrade)
        {
            var found = false;

            if (upgrade)
            {
                var persistedId = IsRtmpStream ? "LiveStream" : "VideoChat";

                await WindowContext.ForEachAsync(window =>
                {
                    if (window.Content is VoipWindow voip)
                    {
                        found = true;

                        if (_isClosed || _isLeaving)
                        {
                            window.Close();
                            return;
                        }

                        // Replacing the content doesn't close the window, so nothing else would.
                        voip.Release();

                        window.Content = CreatePresentation(window);
                        window.PersistedId = persistedId;
                    }
                });
            }

            if (_isClosed || _isLeaving)
            {
                return;
            }

            // The private call's window can be gone already, closed while the group call was joining.
            if (!found)
            {
                var service = ClientService.Session.Resolve<IViewService>();
                var options = new ViewServiceOptions
                {
                    Width = 720,
                    Height = 540,
                    PersistedId = IsRtmpStream ? "LiveStream" : "VideoChat",
                    Content = CreatePresentation,
                };

                Logger.Info("Waiting for window creation");
                _ = service.OpenAsync(options);
            }
        }

        private static void ShowJoinError(Error error)
        {
            var text = error.Message == "GROUPCALL_INVALID"
                ? Strings.ConferenceClosed
                : Strings.ErrorOccurred + Environment.NewLine + error.Message;

            if (WindowContext.Main is WindowContext main)
            {
                main.Dispatcher.Dispatch(() =>
                {
                    if (main.Content?.XamlRoot is XamlRoot xamlRoot)
                    {
                        ToastPopup.Show(xamlRoot, text, ToastPopupIcon.Info);
                    }
                });
            }
        }

        private static void CloseUpgradedWindow()
        {
            WindowContext.ForEach(window =>
            {
                if (window.Content is VoipWindow)
                {
                    window.Close();
                }
            });
        }

        private UIElement CreatePresentation(WindowContext window)
        {
            // Initialize video now, so that permissions are asked on the right window
            // TODO: this won't work for now, because WebRTC always initializes MediaCapture on the main thread

            lock (_managerLock)
            {
                //if (IsVideo && _camera == null)
                //{
                //    _camera = new VoipVideoCapture(_videoInputId);
                //    _camera.FatalErrorOccurred += OnFatalErrorOccurred;

                //    _videoState = VoipVideoState.Active;
                //}
            }

            return IsRtmpStream
                ? new LiveStreamWindow(window, this)
                : new GroupCallWindow(window, this);
        }

        public override async void Show(INavigationService navigationService)
        {
            var persistedId = IsRtmpStream ? "LiveStream" : "VideoChat";

            var previous = navigationService.Window;
            var found = false;

            await WindowContext.ForEachAsync(window =>
            {
                if (window.PersistedId == persistedId)
                {
                    _ = window.SwitchToAsync(previous);
                    found = true;
                }
            });

            if (found)
            {
                return;
            }

            var service = ClientService.Session.Resolve<IViewService>();
            var options = new ViewServiceOptions
            {
                Width = 720,
                Height = 540,
                PersistedId = persistedId,
                Content = CreatePresentation,
            };

            Logger.Info("Waiting for window creation");
            _ = service.OpenAsync(options);
        }

        public async Task ConsolidateAsync()
        {
            //using (await _updateLock.WaitAsync())
            //{
            //    //Aggregator.Publish(new UpdateCallDialog(_call, true));

            //    var lifetime = _lifetime;
            //    if (lifetime != null)
            //    {
            //        _lifetime = null;
            //        await lifetime.ConsolidateAsync();
            //    }
            //}
        }
    }
}
