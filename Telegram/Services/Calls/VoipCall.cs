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
using Telegram.Native.Calls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Td.Api;
using Telegram.Views.Calls;
using Windows.ApplicationModel.Calls;
using Windows.Graphics.Capture;
using Windows.UI.Xaml;

namespace Telegram.Services.Calls
{
    public partial class VoipCall : VoipCallBase
    {
        public bool IsVideo { get; private set; }

        /// <summary>
        /// True, if the call is outgoing.
        /// </summary>
        public bool IsOutgoing { get; }

        /// <summary>
        /// User identifier of the other call participant.
        /// </summary>
        public long UserId { get; }

        /// <summary>
        /// Call identifier, not persistent.
        /// </summary>
        public int Id { get; }

        public CallState State { get; private set; }

        public int Duration
        {
            get
            {
                if (_readyTime is DateTime startedAt)
                {
                    return (int)(DateTime.Now - startedAt).TotalSeconds;
                }

                return 0;
            }
        }

        public bool IsScreenSharing
        {
            get
            {
                lock (_managerLock)
                {
                    return _camera is VoipScreenCapture && _videoState != VoipVideoState.Inactive;
                }
            }
        }

        public MediaDeviceTracker Devices => _devices;

        private string _videoInputId = "";
        public override string VideoInputId
        {
            get
            {
                lock (_managerLock)
                {
                    return _videoInputId;
                }
            }
            set
            {
                lock (_managerLock)
                {
                    _devices.Track(MediaDeviceClass.VideoInput, value);

                    if (_camera is VoipVideoCapture camera)
                    {
                        camera.SwitchToDevice(_videoInputId = value);
                    }
                }
            }
        }

        private string _audioInputId = "";
        public override string AudioInputId
        {
            get
            {
                lock (_managerLock)
                {
                    return _audioInputId;
                }
            }
            set
            {
                lock (_managerLock)
                {
                    _devices.Track(MediaDeviceClass.AudioInput, value);
                    _manager?.SetAudioInputDevice(_audioInputId = value);
                }
            }
        }

        private string _audioOutputId = "";
        public override string AudioOutputId
        {
            get
            {
                lock (_managerLock)
                {
                    return _audioOutputId;
                }
            }
            set
            {
                lock (_managerLock)
                {
                    _devices.Track(MediaDeviceClass.AudioOutput, value);
                    _manager?.SetAudioOutputDevice(_audioOutputId = value);
                }
            }
        }

        private VoipState _state = VoipState.None;
        private VoipReadyState _readyState = VoipReadyState.Reconnecting;
        private VoipConnectionState _connectionState = VoipConnectionState.Pending;

        private DateTime? _readyTime;

        private readonly object _stateLock = new();

        private readonly MediaDeviceTracker _devices = new();

        private VoipVideoState _videoState = VoipVideoState.Inactive;
        private VoipAudioState _audioState = VoipAudioState.Active;

        public event EventHandler<VoipCall, VoipCallStateChangedEventArgs> StateChanged;
        public event EventHandler<VoipCall, VoipCallConnectionStateChangedEventArgs> ConnectionStateChanged;
        public event EventHandler<VoipCall, VoipCallMediaStateChangedEventArgs> RemoteMediaStateChanged;
        public event EventHandler<VoipCall, VoipCallRemoteBatteryLevelIsLowChangedEventArgs> RemoteBatteryLevelIsLowChanged;
        public event EventHandler<VoipCall, VoipCallAudioLevelUpdatedEventArgs> AudioLevelUpdated;
        public event EventHandler<VoipCall, VoipCallSignalBarsUpdatedEventArgs> SignalBarsUpdated;

        public event EventHandler<VoipCall, VoipCallMediaStateChangedEventArgs> MediaStateChanged;

        public event EventHandler<VoipCall, EventArgs> VideoFailed;

        // TODO: this isn't safe
        private readonly VoipCallAudioLevelUpdatedEventArgs _audioLevelUpdatedArgs = new(0);
        private readonly VoipCallSignalBarsUpdatedEventArgs _signalBarsUpdatedArgs = new(0);

        private volatile VoipAudioState _remoteAudioState = VoipAudioState.Muted;
        private volatile VoipVideoState _remoteVideoState = VoipVideoState.Inactive;

        public VoipCall(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, Call call, VoipState state)
            : base(clientService, settingsService, aggregator)
        {
            IsVideo = call.IsVideo;
            IsOutgoing = call.IsOutgoing;
            UserId = call.UserId;
            Id = call.Id;

            Update(call, state);
        }

        /// <summary>
        /// An invitation to a group call, which rings as a call from whoever sent it. Accepting it
        /// turns this into the group call, the way the other party upgrading a private call does.
        /// </summary>
        /// <param name="title">Who is in the group call, or null to use the name of the user.</param>
        /// <param name="timeout">How long it still has to ring.</param>
        public VoipCall(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, long userId, Message message, MessageGroupCall content, string title, TimeSpan timeout)
            : base(clientService, settingsService, aggregator)
        {
            IsVideo = content.IsVideo;
            UserId = userId;
            UniqueId = content.UniqueId;

            _title = title;
            _invitations = new List<InputGroupCallMessage>
            {
                new InputGroupCallMessage(message.ChatId, message.Id)
            };

            // Nothing on the server ends the ringing.
            _ringTimeout = new Timer(OnRingTimeout, null, timeout, Timeout.InfiniteTimeSpan);

            Update(CreateInvitationCall(new CallStatePending(true, true)), VoipState.Ringing);
        }

        #region Invitation

        private readonly string _title;
        private readonly Timer _ringTimeout;

        // The same call can be joined from any of them: more than one participant can invite the
        // same user. Only touched under VoipCoordinator's lock, or once this is no longer its
        // active call.
        private readonly List<InputGroupCallMessage> _invitations;

        /// <summary>
        /// True if this is an invitation to a group call: TDLib has no call for it, only messages.
        /// </summary>
        public bool IsInvitation => _invitations != null;

        /// <summary>
        /// Unique identifier of the group call this is an invitation to.
        /// </summary>
        public long UniqueId { get; }

        public InputGroupCallMessage Invitation => _invitations[0];

        public bool HasInvitation(long chatId, long messageId)
        {
            return IndexOfInvitation(chatId, messageId) != -1;
        }

        public void AddInvitation(long chatId, long messageId)
        {
            if (IndexOfInvitation(chatId, messageId) == -1)
            {
                _invitations.Add(new InputGroupCallMessage(chatId, messageId));
            }
        }

        /// <returns>True if it was the last one, so there is nothing left to ring for.</returns>
        public bool RemoveInvitation(long chatId, long messageId)
        {
            var index = IndexOfInvitation(chatId, messageId);
            if (index == -1)
            {
                return false;
            }

            // Kept when it is the last, for whoever still reads Invitation.
            if (_invitations.Count == 1)
            {
                return true;
            }

            _invitations.RemoveAt(index);
            return false;
        }

        public void DeclineInvitations()
        {
            if (_invitations == null)
            {
                return;
            }

            foreach (var invitation in _invitations)
            {
                ClientService.Send(new DeclineGroupCallInvitation(invitation.ChatId, invitation.MessageId));
            }
        }

        public void BeginAcceptInvitation()
        {
            lock (_upgradeLock)
            {
                _isUpgrading = true;
            }
        }

        /// <summary>
        /// Goes through the states of a private call that is answered and then upgraded.
        /// </summary>
        /// <remarks>
        /// Not under VoipCoordinator's lock, which the UI thread takes too: this can open the camera.
        /// </remarks>
        /// <returns>As <see cref="BeginUpgrade"/>, with the camera on only if the invitation was
        /// answered with video.</returns>
        public VoipCaptureBase CompleteAcceptInvitation()
        {
            var state = IsVideo
                ? VoipVideoState.Active
                : VoipVideoState.Inactive;

            if (_videoState != state)
            {
                SetVideoState(state);
            }

            var capture = DetachCapture();

            Update(CreateInvitationCall(new CallStateExchangingKeys()), VoipState.Connecting);
            EndInvitation(new CallDiscardReasonUpgradeToGroupCall(string.Empty));

            return capture;
        }

        public void EndInvitation(CallDiscardReason reason)
        {
            Update(CreateInvitationCall(new CallStateDiscarded(reason, false, false, false)), VoipState.Discarded);
        }

        private Call CreateInvitationCall(CallState state)
        {
            return new Call(0, UniqueId, UserId, false, IsVideo, state);
        }

        private int IndexOfInvitation(long chatId, long messageId)
        {
            for (int i = 0; i < _invitations.Count; i++)
            {
                if (_invitations[i].ChatId == chatId && _invitations[i].MessageId == messageId)
                {
                    return i;
                }
            }

            return -1;
        }

        private void OnRingTimeout(object state)
        {
            // Not Discard: answered at the last moment, that would end the group call.
            LifetimeService.Current.Voip.DeclineInvitation(this);
        }

        #endregion

        public string GetTitle()
        {
            if (_title != null)
            {
                return _title;
            }

            return ClientService.TryGetUser(UserId, out User user)
                ? user.FullName()
                : string.Empty;
        }

        private readonly Queue<byte[]> _signalingData = new();

        private readonly object _managerLock = new();
        private VoipManager _manager;
        private VoipCaptureBase _camera;

        public void NeedUpdates()
        {
            lock (_stateLock)
            {
                StateChanged?.Invoke(this, new VoipCallStateChangedEventArgs(_state, _readyState));
                ConnectionStateChanged?.Invoke(this, new VoipCallConnectionStateChangedEventArgs(_connectionState));
            }

            //RemoteMediaStateChanged?.Invoke(this, _remoteMediaStateUpdatedArgs);
            //AudioLevelUpdated?.Invoke(this, _audioLevelUpdatedArgs);
            //SignalBarsUpdated?.Invoke(this, _signalBarsUpdatedArgs);

            lock (_managerLock)
            {
                MediaStateChanged?.Invoke(this, new VoipCallMediaStateChangedEventArgs(_audioState, _videoState, IsScreenSharing));
            }
        }

        // Still true once the call is ending, which is not a reason to look like it is connecting.
        public bool IsConnected => _state > VoipState.Ready || (_state == VoipState.Ready && _readyState == VoipReadyState.Established);

        public VoipAudioState RemoteAudioState => _remoteAudioState;
        public VoipVideoState RemoteVideoState => _remoteVideoState;

        public VoipAudioState AudioState
        {
            get => _audioState;
            set => SetAudioState(value);
        }

        private void SetAudioState(VoipAudioState value)
        {
            lock (_managerLock)
            {
                if (_audioState == value)
                {
                    return;
                }

                _audioState = value;

                if (_manager != null && _manager.IsMuted != (value == VoipAudioState.Muted))
                {
                    _manager.IsMuted = value == VoipAudioState.Muted;
                    _coordinator?.TryNotifyMutedChanged(value == VoipAudioState.Muted);
                }
                else
                {
                    _coordinator?.TryNotifyMutedChanged(true);
                }

                MediaStateChanged?.Invoke(this, new VoipCallMediaStateChangedEventArgs(value, _videoState, IsScreenSharing));
            }

            VoipGroupCall groupCall;

            lock (_upgradeLock)
            {
                groupCall = _upgradedTo;
            }

            // Muted while the group call was taking over: it may have read the previous state. Out
            // of _managerLock, which the group call takes while holding its own.
            if (groupCall != null && groupCall.IsMuted != (value == VoipAudioState.Muted))
            {
                groupCall.IsMuted = value == VoipAudioState.Muted;
            }
        }

        public VoipVideoState VideoState
        {
            get => _videoState;
            set => SetVideoState(value);
        }

        public void SetVideoState(VoipVideoState value)
        {
            lock (_managerLock)
            {
                if (_videoState == value && _camera is VoipVideoCapture)
                {
                    return;
                }

                _videoState = value;

                if (value != VoipVideoState.Inactive && _camera is not VoipVideoCapture)
                {
                    DisposeCamera();

                    // TODO: device
                    _camera = new VoipVideoCapture(_videoInputId);
                    _camera.FatalErrorOccurred += OnFatalErrorOccurred;
                }

                _camera?.SetState(value);

                if (value == VoipVideoState.Inactive)
                {
                    _manager?.SetVideoCapture(null);
                }
                else
                {
                    _manager?.SetVideoCapture(_camera);
                }

                MediaStateChanged?.Invoke(this, new VoipCallMediaStateChangedEventArgs(_audioState, value, IsScreenSharing));
            }
        }

        public void SetLocalVideoOutput(VoipVideoOutput output)
        {
            lock (_managerLock)
            {
                _camera?.SetOutput(output?.Sink);
            }
        }

        public void SetRemoteVideoOutput(VoipVideoOutput output)
        {
            lock (_managerLock)
            {
                _manager?.SetIncomingVideoOutput(output?.Sink);
            }
        }

        public void ShareScreen(GraphicsCaptureItem item)
        {
            lock (_managerLock)
            {
                var state = IsScreenSharing
                    ? VoipVideoState.Active
                    : VoipVideoState.Inactive;

                DisposeCamera();

                var screen = new VoipScreenCapture(item);
                screen.FatalErrorOccurred += OnFatalErrorOccurred;
                screen.Paused += OnPaused;

                _camera = screen;
                _manager.SetVideoCapture(screen);

                if (state != VoipVideoState.Active)
                {
                    _videoState = VoipVideoState.Active;
                    MediaStateChanged?.Invoke(this, new VoipCallMediaStateChangedEventArgs(_audioState, VoipVideoState.Active, IsScreenSharing));
                }
            }
        }

        public void Accept(bool video)
        {
            var media = VoipPhoneCallMedia.Audio;
            if (video)
            {
                media |= VoipPhoneCallMedia.Video;
            }

            var systemCall = _systemCall;
            if (systemCall == null)
            {
                Accept();
                return;
            }

            try
            {
                systemCall.NotifyCallAccepted(media);
            }
            catch (Exception ex)
            {
                // Thrown when the system doesn't have the call any more, or has it as answered
                // already; accepting it again does nothing.
                Logger.Error(ex);
                Accept();
            }
        }

        public void Accept()
        {
            try
            {
                _systemCall?.TryShowAppUI();
            }
            catch
            {
                // All the remote procedure calls must be wrapped in a try-catch block
            }

            // NotifyCallActive causes the main app window to be focused
            // We call it immediately, so that the focus can move to the call window.
            _systemCall?.TryNotifyCallActive();

            if (IsInvitation)
            {
                LifetimeService.Current.Voip.AcceptInvitation(this);
                return;
            }

            ClientService.Send(new AcceptCall(Id, VoipManager.Protocol.ToTd()));

            // TODO: consider delivering a fake update to speed up initialization
        }

        public override void Discard()
        {
            bool upgrading;
            VoipGroupCall groupCall;

            lock (_upgradeLock)
            {
                upgrading = _isUpgrading;
                groupCall = _upgradedTo;

                // Ended before there is a group call to end: CompleteUpgrade won't build one.
                _endedWhileUpgrading |= upgrading && groupCall == null;
                _discarded |= !upgrading;
            }

            if (upgrading)
            {
                // The call itself is already over; what's left to end is the group call.
                groupCall?.Discard();
                return;
            }

            if (IsInvitation)
            {
                LifetimeService.Current.Voip.DiscardInvitation(this);
                return;
            }

            // TODO: dismiss reason
            ClientService.Send(new DiscardCall(Id, false, string.Empty, Duration, IsVideo, 0));
        }

        public void ReceiveSignalingData(byte[] data)
        {
            lock (_managerLock)
            {
                if (_manager != null)
                {
                    _manager.ReceiveSignalingData(data);
                }
                else
                {
                    _signalingData.Enqueue(data);
                }
            }
        }

        // Transitions are applied one at a time, in the order TDLib reported them.
        //
        // TransitionToRequestingOrRinging awaits the system call reservation, and
        // VoipCoordinator calls Update from inside its _activeLock on the TdReceive
        // thread. Blocking on that reservation held the lock for its whole duration —
        // up to the 120 second ringing timeout of RequestNewIncomingCall — and the UI
        // thread takes the same lock through VoipCoordinator.ActiveCall, so it froze.
        //
        // Queueing preserves what blocking gave: a discard reported while the
        // reservation is in flight is applied once it completes, so DisposeImpl finds
        // _systemCall populated and releases it rather than orphaning the registration.
        private readonly Queue<(Call Call, VoipState State)> _pending = new();
        private bool _transitioning;

        /// <summary>
        /// The last state handed to <see cref="Update"/>. <see cref="VoipCoordinator"/> reads it
        /// while deciding what a discard means, which the queue has not applied yet.
        /// </summary>
        public VoipState ReportedState => _reportedState;

        private volatile VoipState _reportedState;

        private readonly object _upgradeLock = new();
        private volatile bool _isUpgrading;
        private bool _endedWhileUpgrading;
        private bool _discarded;
        private VoipGroupCall _upgradedTo;

        /// <summary>
        /// True once either party has turned this call into a group call, which takes over
        /// its window; the call itself is ending.
        /// </summary>
        public bool IsUpgrading => _isUpgrading;

        /// <summary>
        /// Called by <see cref="VoipCoordinator"/> before it hands over the discard that upgrades
        /// this call, because handling that discard disposes the capture. Returns the camera or
        /// the screen being shared, for the group call to own, so nothing is captured twice;
        /// null when neither is on.
        /// </summary>
        public VoipCaptureBase BeginUpgrade()
        {
            lock (_upgradeLock)
            {
                _isUpgrading = true;
            }

            return DetachCapture();
        }

        /// <summary>
        /// Builds the group call, unless this call was ended since <see cref="BeginUpgrade"/>; from
        /// here on, ending this call (its window, the system call) ends the group call.
        /// </summary>
        /// <remarks>
        /// Built under the lock <see cref="Discard"/> takes, so a hang-up lands either before,
        /// and nothing is built, or after, and reaches the group call. Ending a group call that
        /// hasn't joined yet does nothing.
        /// </remarks>
        public VoipGroupCall CompleteUpgrade(Func<VoipGroupCall> create)
        {
            lock (_upgradeLock)
            {
                if (_endedWhileUpgrading)
                {
                    return null;
                }

                return _upgradedTo = create();
            }
        }

        /// <summary>
        /// Called by <see cref="VoipCoordinator"/> once the group call created from here is there to
        /// replace this one; from here on, ending this call ends the group call.
        /// </summary>
        /// <param name="capture">As <see cref="BeginUpgrade"/> returns it.</param>
        /// <returns>False if this call has ended, or is ending.</returns>
        public bool TryBeginUpgrade(VoipGroupCall groupCall, out VoipCaptureBase capture)
        {
            lock (_upgradeLock)
            {
                if (_isUpgrading || _discarded || _reportedState != VoipState.Ready)
                {
                    capture = null;
                    return false;
                }

                _isUpgrading = true;
                _upgradedTo = groupCall;
            }

            capture = DetachCapture();
            return true;
        }

        /// <summary>
        /// Ends this call after <see cref="TryBeginUpgrade"/>, sending the other party to the group
        /// call.
        /// </summary>
        public void EndUpgrade(string inviteLink)
        {
            var duration = Duration;

            ClientService.Send(new DiscardCall(Id, false, inviteLink, duration, IsVideo, 0), result =>
            {
                if (result is Error error)
                {
                    // Nothing here refers to this call any more, so it must not be left running.
                    Logger.Error(error.Message);
                    ClientService.Send(new DiscardCall(Id, false, string.Empty, duration, IsVideo, 0));
                }
            });

            // Not waiting for the update: VoipCoordinator's active call is the group call by now,
            // so it doesn't deliver this one's.
            var reason = new CallDiscardReasonUpgradeToGroupCall(inviteLink);
            var discarded = new CallStateDiscarded(reason, false, false, false);

            Update(new Call(Id, 0, UserId, IsOutgoing, IsVideo, discarded), VoipState.Discarded);
        }

        private VoipCaptureBase DetachCapture()
        {
            lock (_managerLock)
            {
                // A shared screen reports Paused while nothing on it changes, and is still shared.
                var capture = _camera switch
                {
                    VoipVideoCapture camera when _videoState == VoipVideoState.Active => camera,
                    VoipScreenCapture screen when _videoState != VoipVideoState.Inactive => screen,
                    _ => (VoipCaptureBase)null
                };

                if (capture == null)
                {
                    return null;
                }

                _manager?.SetVideoCapture(null);

                if (capture is VoipScreenCapture shared)
                {
                    shared.Paused -= OnPaused;
                }

                capture.FatalErrorOccurred -= OnFatalErrorOccurred;
                capture.SetOutput(null);

                _camera = null;
                _videoState = VoipVideoState.Inactive;

                return capture;
            }
        }

        // The peer's engine may still be carrying the conversation while the group call
        // connects, so on an upgrade this call's engine outlives the call itself until then.
        // TDLib has discarded the call, so it can no longer exchange signaling, only media.
        private VoipManager _handoverManager;
        private Timer _handoverTimeout;
        private bool _handoverEnded;

        // Past this the peer has long stopped its own engine, and a group call that still
        // hasn't connected won't be helped by this one.
        private const int HandoverTimeoutMs = 15000;
        private const int HandoverJoinedMs = 2000;

        /// <summary>
        /// Stops the engine this call kept running for the group call it was upgraded to.
        /// Called by the group call once it has connected, or has ended; safe from any thread,
        /// more than once, and before the engine was kept.
        /// </summary>
        public void EndHandover()
        {
            VoipManager manager;
            Timer timeout;

            lock (_managerLock)
            {
                _handoverEnded = true;

                manager = _handoverManager;
                _handoverManager = null;

                timeout = _handoverTimeout;
                _handoverTimeout = null;
            }

            timeout?.Dispose();

            if (manager != null)
            {
                // Off the caller's thread, which can be one of the group engine's own.
                _ = Task.Run(() => StopManager(manager));
            }
        }

        /// <summary>
        /// <see cref="EndHandover"/>, once the other party has had the time to be heard in the group
        /// call they have just joined.
        /// </summary>
        public void EndHandoverSoon()
        {
            lock (_managerLock)
            {
                _handoverTimeout?.Change(HandoverJoinedMs, Timeout.Infinite);
            }
        }

        /// <summary>
        /// Mutes or unmutes the engine kept for the hand-over, following the group call's microphone.
        /// </summary>
        public void MuteHandover(bool muted)
        {
            lock (_managerLock)
            {
                if (_handoverManager != null)
                {
                    _handoverManager.IsMuted = muted;
                }
            }
        }

        private void OnHandoverTimeout(object state)
        {
            EndHandover();
        }

        public void Update(Call call, VoipState state)
        {
            _reportedState = state;

            lock (_stateLock)
            {
                _pending.Enqueue((call, state));

                // Already draining, and it will pick this up. Returning here is also
                // what makes a transition that reenters Update safe.
                if (_transitioning)
                {
                    return;
                }

                _transitioning = true;
            }

            _ = TransitionAsync();
        }

        /// <summary>
        /// Drains <see cref="_pending"/> until it is empty, never overlapping two
        /// transitions. Exactly one of these runs at a time; see <see cref="Update"/>.
        /// </summary>
        private async Task TransitionAsync()
        {
            while (true)
            {
                Call call;
                VoipState state;

                lock (_stateLock)
                {
                    if (_pending.Count == 0)
                    {
                        _transitioning = false;
                        return;
                    }

                    (call, state) = _pending.Dequeue();
                }

                try
                {
                    await UpdateImpl(call, state);
                }
                catch (Exception ex)
                {
                    // Caught per transition rather than around the loop: nothing else
                    // drains this queue, so abandoning it would leave the call unable to
                    // reach Discarded, and the system call registration would outlive it.
                    Logger.Error(ex);
                }
            }
        }

        private async Task UpdateImpl(Call call, VoipState state)
        {
            if (_state >= state)
            {
                return;
            }

            if (_state == VoipState.Ringing)
            {
                SoundEffects.Stop();
            }

            lock (_stateLock)
            {
                _state = state;
                State = call.State;
                StateChanged?.Invoke(this, new VoipCallStateChangedEventArgs(state, VoipReadyState.Reconnecting));

                UpdateConnectionState(VoipReadyState.Reconnecting, 0);
            }

            if (state == VoipState.Requesting || (state == VoipState.Ringing && !call.IsOutgoing))
            {
                await TransitionToRequestingOrRinging();
            }
            else if (state == VoipState.Ringing)
            {
                // This gets in only when the call is outgoing
                TransitionToRinging();
            }
            else if (state == VoipState.Connecting)
            {
                TransitionToConnecting();
            }
            // ...
            else if (state == VoipState.Ready)
            {
                TransitionToReady(call.State as CallStateReady);
            }
            else if (state == VoipState.Discarded)
            {
                TransitionToDiscarded(call.State as CallStateDiscarded);
            }
            else if (state == VoipState.Error)
            {
                TransitionToError(call.State as CallStateError);
            }
        }

        private void OnStateUpdated(VoipManager sender, VoipReadyState state)
        {
            if (state is VoipReadyState.WaitInit or VoipReadyState.WaitInitAck)
            {
                SoundEffects.Play(SoundEffect.VoipConnecting);
            }
            else if (state == VoipReadyState.Established)
            {
                SoundEffects.Stop();
            }

            lock (_stateLock)
            {
                if (_state != VoipState.Ready || _readyState != state)
                {
                    Logger.Info(state);

                    UpdateConnectionState(state, _signalBarsUpdatedArgs.Count);

                    if (state == VoipReadyState.Established)
                    {
                        _readyTime ??= DateTime.Now;
                    }

                    _readyState = state;
                    _state = VoipState.Ready;
                    StateChanged?.Invoke(this, new VoipCallStateChangedEventArgs(VoipState.Ready, state));
                }
            }
        }

        private void OnSignalBarsUpdated(VoipManager sender, int count)
        {
            lock (_stateLock)
            {
                if (_readyState == VoipReadyState.Reconnecting && _readyTime != null)
                {
                    count = 0;
                }

                if (_signalBarsUpdatedArgs.Count != count)
                {
                    Logger.Info(count);

                    _signalBarsUpdatedArgs.Count = count;
                    SignalBarsUpdated?.Invoke(this, _signalBarsUpdatedArgs);

                    UpdateConnectionState(_readyState, count);
                }
            }
        }

        private void OnAudioLevelUpdated(VoipManager sender, float audioLevel)
        {
            _audioLevelUpdatedArgs.AudioLevel = audioLevel;
            AudioLevelUpdated?.Invoke(this, _audioLevelUpdatedArgs);
        }

        private void UpdateConnectionState(VoipReadyState readyState, int signalBars)
        {
            VoipConnectionState state = VoipConnectionState.Pending;
            if (_state == VoipState.Ready)
            {
                if (readyState == VoipReadyState.Reconnecting && _readyTime != null)
                {
                    state = VoipConnectionState.Error;
                }
                else if (signalBars <= 1 && _readyTime != null)
                {
                    state = VoipConnectionState.Error;
                }
                else if (readyState == VoipReadyState.Established)
                {
                    state = VoipConnectionState.Ready;
                }
            }

            if (_connectionState != state)
            {
                _connectionState = state;
                ConnectionStateChanged?.Invoke(this, new VoipCallConnectionStateChangedEventArgs(state));
            }
        }

        private void OnRemoteMediaStateUpdated(VoipManager sender, RemoteMediaStateUpdatedEventArgs args)
        {
            if (_remoteAudioState != args.Audio || _remoteVideoState != args.Video)
            {
                _remoteAudioState = args.Audio;
                _remoteVideoState = args.Video;
                RemoteMediaStateChanged?.Invoke(this, new VoipCallMediaStateChangedEventArgs(args.Audio, args.Video, false));
            }
        }

        private void OnRemoteBatteryLevelIsLowUpdated(VoipManager sender, bool remoteBatteryLevelIsLow)
        {
            RemoteBatteryLevelIsLowChanged?.Invoke(this, new VoipCallRemoteBatteryLevelIsLowChangedEventArgs(remoteBatteryLevelIsLow));
        }

#if CSWINRT3_0
        private void OnSignalingDataEmitted(ReadOnlySpan<byte> data) => OnSignalingDataEmitted(data.ToArray());
#endif

        private void OnSignalingDataEmitted(byte[] data)
        {
            ClientService.Send(new SendCallSignalingData(Id, data));
        }

        private void OnDeviceChanged(object sender, MediaDeviceChangedEventArgs e)
        {
            switch (e.DeviceClass)
            {
                case MediaDeviceClass.VideoInput:
                    lock (_managerLock)
                    {
                        if (_camera is VoipVideoCapture camera)
                        {
                            camera.SwitchToDevice(_videoInputId = e.DeviceId);
                        }
                    }
                    break;
                case MediaDeviceClass.AudioInput:
                    lock (_managerLock)
                    {
                        _manager?.SetAudioInputDevice(_audioInputId = e.DeviceId);
                    }
                    break;
                case MediaDeviceClass.AudioOutput:
                    lock (_managerLock)
                    {
                        _manager?.SetAudioOutputDevice(_audioOutputId = e.DeviceId);
                    }
                    break;
            }
        }

        private async Task TransitionToRequestingOrRinging()
        {
            if (ClientService.TryGetUser(UserId, out User user))
            {
                Logger.Info("Waiting for call creation");
                await InitializeSystemCallAsync(user, IsOutgoing);
            }

            // If the system request fails, we still want to ring and show the call window
            if (_systemCall == null || IsOutgoing)
            {
                SoundEffects.Play(IsOutgoing ? SoundEffect.VoipRingback : SoundEffect.VoipIncoming);
                CreateWindow(IsOutgoing);
            }
        }

        private void TransitionToRinging()
        {
            SoundEffects.Play(SoundEffect.VoipRingback);
        }

        private void TransitionToConnecting()
        {
            if (IsInvitation)
            {
                // The group call is about to replace this one, and opens the window itself if the
                // ringing didn't need one.
                return;
            }

            SoundEffects.Play(SoundEffect.VoipConnecting);

            if (_systemCall == null || IsOutgoing)
            {
                return;
            }

            CreateWindow(true);
        }

        private void TransitionToReady(CallStateReady ready)
        {
            //var logFile = Path.Combine(ApplicationData.Current.LocalFolder.Path, $"{SessionId}", $"voip{Id}.txt");
            //var statsDumpFile = Path.Combine(ApplicationData.Current.LocalFolder.Path, $"{SessionId}", "tgvoip.statsDump.txt");

            var call_packet_timeout_ms = ClientService.Options.CallPacketTimeoutMs;
            var call_connect_timeout_ms = ClientService.Options.CallConnectTimeoutMs;

            var descriptor = new VoipDescriptor
            {
                Version = ready.Protocol.LibraryVersions[0],
                CustomParameters = ready.CustomParameters,
                InitializationTimeout = call_packet_timeout_ms / 1000.0,
                ReceiveTimeout = call_connect_timeout_ms / 1000.0,
                Servers = ready.Servers.ToCalls(),
                EncryptionKey = ready.EncryptionKey,
                IsOutgoing = IsOutgoing,
                EnableP2p = ready.Protocol.UdpP2p && ready.AllowP2p,
                VideoCapture = _camera,
                AudioInputId = _audioInputId,
                AudioOutputId = _audioOutputId,
                OpusDnnWeightsPath = OpusDnnWeights.GetPath(ClientService)
            };

            var manager = new VoipManager();
            manager.StateUpdated += OnStateUpdated;
            manager.SignalBarsUpdated += OnSignalBarsUpdated;
            manager.AudioLevelUpdated += OnAudioLevelUpdated;
            manager.RemoteMediaStateUpdated += OnRemoteMediaStateUpdated;
            manager.RemoteBatteryLevelIsLowUpdated += OnRemoteBatteryLevelIsLowUpdated;

            // Before Start: the instance can emit signaling data the moment it exists.
            manager.SetSignalingDataEmitted(OnSignalingDataEmitted);
            manager.Start(descriptor);

            lock (_managerLock)
            {
                _manager = manager;

                if (_manager.IsMuted != (_audioState == VoipAudioState.Muted))
                {
                    _manager.IsMuted = _audioState == VoipAudioState.Muted;
                }

                while (_signalingData.TryDequeue(out var data))
                {
                    _manager.ReceiveSignalingData(data);
                }
            }

            _devices.Changed += OnDeviceChanged;

            StartMemorySampling();

            _coordinator?.TryNotifyMutedChanged(manager.IsMuted);
        }

        private void TransitionToDiscarded(CallStateDiscarded discarded)
        {
            DisposeImpl(_isUpgrading);

            if (_isUpgrading)
            {
                // The conversation goes on in the group call.
                return;
            }

            if (IsOutgoing && discarded?.Reason is CallDiscardReasonDeclined)
            {
                SoundEffects.Play(SoundEffect.VoipBusy);
            }
            else if (_readyTime != null)
            {
                // TODO: check if call was in progress
                SoundEffects.Play(SoundEffect.VoipEnd);
            }
            else
            {
                SoundEffects.Stop();
            }
        }

        private void TransitionToError(CallStateError error)
        {
            DisposeImpl();

            // TODO: check if call was in progress
            SoundEffects.Play(SoundEffect.VoipFailed);
        }

        private void CreateWindow(bool newOutgoingCall)
        {
            var service = ClientService.Session.Resolve<IViewService>();
            var options = new ViewServiceOptions
            {
                Width = newOutgoingCall ? 720 : 320,
                Height = newOutgoingCall ? 540 : 320,
                PersistedId = "Call",
                Content = CreatePresentation,
                ViewMode = newOutgoingCall
                    ? ViewServiceMode.Default
                    : ViewServiceMode.CompactOverlay,
            };

            Logger.Info("Waiting for window creation");
            _ = service.OpenAsync(options);
        }

        private UIElement CreatePresentation(WindowContext window)
        {
            // Initialize video now, so that permissions are asked on the right window
            // TODO: this won't work for now, because WebRTC always initializes MediaCapture on the main thread

            lock (_managerLock)
            {
                // Not once a group call has taken this over, along with the camera.
                if (IsVideo && _camera == null && !_isUpgrading)
                {
                    _camera = new VoipVideoCapture(_videoInputId);
                    _camera.FatalErrorOccurred += OnFatalErrorOccurred;

                    _videoState = VoipVideoState.Active;
                }
            }

            return new VoipWindow(window, this);
        }

        public override async void Show(INavigationService navigationService)
        {
            var persistedId = "Call";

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

        /// <param name="keepEngine">For an upgrade: hand the engine to <see cref="EndHandover"/>
        /// rather than stopping it.</param>
        private void DisposeImpl(bool keepEngine = false)
        {
            _ringTimeout?.Dispose();

            if (_systemCall != null)
            {
                _systemCall.EndRequested -= OnEndRequested;
                _systemCall.AnswerRequested -= OnAnswerRequested;
                _systemCall.RejectRequested -= OnRejectRequested;
                _systemCall.TryNotifyCallEnded();
                _systemCall = null;
            }

            if (_coordinator != null)
            {
                _coordinator.MuteStateChanged -= OnMuteStateChanged;
                _coordinator = null;
            }

            _devices.Changed -= OnDeviceChanged;
            _devices.Stop();

            StopMemorySampling();

            VoipManager manager;

            lock (_managerLock)
            {
                DisposeCamera();

                manager = _manager;
                _manager = null;

                if (manager != null)
                {
                    manager.StateUpdated -= OnStateUpdated;
                    manager.SignalBarsUpdated -= OnSignalBarsUpdated;
                    manager.AudioLevelUpdated -= OnAudioLevelUpdated;
                    manager.RemoteMediaStateUpdated -= OnRemoteMediaStateUpdated;
                    manager.RemoteBatteryLevelIsLowUpdated -= OnRemoteBatteryLevelIsLowUpdated;

                    manager.SetVideoCapture(null);

                    if (keepEngine && !_handoverEnded)
                    {
                        _handoverManager = manager;
                        _handoverTimeout = new Timer(OnHandoverTimeout, null, HandoverTimeoutMs, Timeout.Infinite);

                        manager = null;
                    }
                }
            }

            if (manager != null)
            {
                StopManager(manager);
            }
        }

        private static void StopManager(VoipManager manager)
        {
            manager.Stop();

            // After Stop, and for the same reason as the group call's encrypt
            // delegates: it has to outlive the instance, and clearing it breaks
            // the native to managed cycle that would otherwise leak the call.
            manager.SetSignalingDataEmitted(null);
        }

        // This method expects _managerLock to be locked
        private void DisposeCamera()
        {
            if (_camera != null)
            {
                // Manager may be null if the call is not connected
                _manager?.SetVideoCapture(null);

                if (_camera is VoipScreenCapture screen)
                {
                    screen.Paused -= OnPaused;
                }

                _camera.FatalErrorOccurred -= OnFatalErrorOccurred;

                _camera.SetOutput(null);

                _camera.Stop();
                _camera = null;
            }
        }

        private void OnPaused(VoipScreenCapture sender, bool paused)
        {
            lock (_managerLock)
            {
                if (_camera == sender && _videoState != VoipVideoState.Inactive)
                {
                    var state = paused
                        ? VoipVideoState.Paused
                        : VoipVideoState.Active;

                    if (_videoState != state)
                    {
                        _videoState = state;
                        MediaStateChanged?.Invoke(this, new VoipCallMediaStateChangedEventArgs(_audioState, state, true));
                    }
                }
            }
        }

        private void OnFatalErrorOccurred(VoipCaptureBase sender, object args)
        {
            lock (_managerLock)
            {
                if (_camera == sender)
                {
                    DisposeCamera();

                    if (_videoState != VoipVideoState.Inactive)
                    {
                        _videoState = VoipVideoState.Inactive;
                        MediaStateChanged?.Invoke(this, new VoipCallMediaStateChangedEventArgs(_audioState, VoipVideoState.Inactive, false));
                    }

                    if (sender is VoipVideoCapture)
                    {
                        VideoFailed?.Invoke(this, EventArgs.Empty);
                    }
                }
            }
        }

        #region System call

        private VoipCallCoordinator _coordinator;
        private VoipPhoneCall _systemCall;

        private async Task InitializeSystemCallAsync(User user, bool outgoing)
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

                    if (outgoing)
                    {
                        // I'm not sure if RequestNewOutgoingCall is the right method to call, but it seem to work.
                        // TODO: this moves the focus from the call window to the main window :(
                        _systemCall = _coordinator.RequestNewOutgoingCall(
                            $"{user.Id}",
                            user.FullName(),
                            Strings.AppName,
                            VoipPhoneCallMedia.Audio | VoipPhoneCallMedia.Video);
                        _systemCall.TryNotifyCallActive();
                    }
                    else
                    {
                        static Uri GetPhoto(User user)
                        {
                            if (user.ProfilePhoto != null && user.ProfilePhoto.Small.Local.IsDownloadingCompleted)
                            {
                                return new Uri(user.ProfilePhoto.Small.Local.Path);
                            }

                            return null;
                        }

                        // TODO: this moves the focus from the call window to the main window :(
                        _systemCall = _coordinator.RequestNewIncomingCall(
                            $"{user.Id}",
                            GetTitle(),
                            IsInvitation ? Strings.ConferenceCallIncoming : user.PhoneNumber,
                            GetPhoto(user),
                            Strings.AppName,
                            new Uri(AppPaths.GetInstalledPath("Assets\\Logos\\LockScreenLogo.png")),
                            string.Empty,
                            null,
                            VoipPhoneCallMedia.Audio | VoipPhoneCallMedia.Video,
                            TimeSpan.FromSeconds(120));
                        _systemCall.AnswerRequested += OnAnswerRequested;
                        _systemCall.RejectRequested += OnRejectRequested;
                    }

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

            WatchDog.TrackEvent("VoipCall", new Properties
            {
                { "Requested", _systemCall != null },
                { "Outgoing", outgoing },
                { "DeviceFamily", Windows.System.Profile.AnalyticsInfo.VersionInfo.DeviceFamily }
            });
        }

        private void OnMuteStateChanged(VoipCallCoordinator sender, MuteChangeEventArgs args)
        {
            AudioState = args.Muted
                ? VoipAudioState.Muted
                : VoipAudioState.Active;
        }

        private void OnAnswerRequested(VoipPhoneCall sender, CallAnswerEventArgs args)
        {
            IsVideo = args.AcceptedMedia.HasFlag(VoipPhoneCallMedia.Video);
            Accept();
        }

        private void OnRejectRequested(VoipPhoneCall sender, CallRejectEventArgs args)
        {
            Discard();
        }

        private void OnEndRequested(VoipPhoneCall sender, CallStateChangeEventArgs args)
        {
            Discard();
        }

        #endregion
    }
}
