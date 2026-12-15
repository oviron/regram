//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml;

namespace Telegram.ViewModels.News
{
    /// <summary>
    /// How long the posts on screen are read for, and how much of them, as TDLib's
    /// <see cref="SendMessageViewMetrics"/> asks. The list says what is on screen each time that
    /// changes; nothing runs in between, but for a timer set to the next time a read is due to end.
    /// </summary>
    public partial class NewsReadTracker
    {
        // Out of view this long ends a read, so that a post scrolled off and right back is one. A
        // read shorter than it is not reported.
        private const long Shortest = 300;

        private const long Longest = 300_000;

        // How long after an input the user is still taken to be reading.
        private const long ActiveFor = 15_000;

        private readonly IClientService _clientService;

        private readonly List<PostRead> _reads = new();
        private readonly Stack<PostRead> _pool = new();

        private DispatcherTimer _timer;
        private long _timerDue;

        private long _lastInput;
        private long _updated;

        public NewsReadTracker(IClientService clientService)
        {
            _clientService = clientService;
        }

        private readonly struct Part
        {
            public readonly double Top;
            public readonly double Bottom;

            public Part(double top, double bottom)
            {
                Top = top;
                Bottom = bottom;
            }
        }

        private sealed class PostRead
        {
            public long ChatId;
            public long MessageId;
            public long MediaAlbumId;
            public NewsfeedRecommendation Recommendation;
            public bool IsWhole;

            public long Started;
            public long InView;
            public long Active;

            // When the two above were last brought up to date.
            public long Counted;

            public bool IsOut;
            public long OutSince;

            // Reported at its longest with the user idle: kept only to know that the post is still
            // in view, for their next input to start another read of it.
            public bool IsParked;

            // Whether the update under way has found the post.
            public bool IsFound;

            public double Height;
            public double Viewport;

            // The parts of the post shown before the last jump, the one shown since, from when, and
            // what the last update showed of it.
            public readonly List<Part> Parts = new();
            public double Top;
            public double Bottom;
            public long PartSince;
            public double LastTop;
            public double LastBottom;
        }

        public bool IsActive { get; private set; }

        /// <summary>
        /// Whether the list is in front of the user. Every read ends as it no longer is. Coming back
        /// to it counts as an input.
        /// </summary>
        public void SetActive(bool active)
        {
            if (IsActive == active)
            {
                return;
            }

            IsActive = active;

            if (active)
            {
                _lastInput = Now();
            }
            else
            {
                EndAll();
            }
        }

        public void OnInput()
        {
            if (!IsActive)
            {
                return;
            }

            var now = Now();
            var resumed = false;

            foreach (var read in _reads)
            {
                // Against the previous input, hence before it changes.
                Count(read, now);
            }

            _lastInput = now;

            foreach (var read in _reads)
            {
                if (read.IsParked && !read.IsOut)
                {
                    Start(read, now);
                    resumed = true;
                }
            }

            if (resumed)
            {
                Schedule(now);
            }
        }

        /// <summary>
        /// Starts an update, which goes through <see cref="Show"/> for every post in view and ends
        /// with <see cref="EndUpdate"/>.
        /// </summary>
        public void BeginUpdate()
        {
            _updated = Now();
            EndDue(_updated);

            foreach (var read in _reads)
            {
                read.IsFound = false;
            }
        }

        /// <param name="whole">Whether the row shows all of the post. When it does not, the height of
        /// the post is not known.</param>
        /// <param name="top">The top of what is in view, from the top of the post.</param>
        /// <param name="bottom">The bottom of what is in view, from the top of the post.</param>
        public void Show(NewsFeedEntry entry, bool whole, double top, double bottom, double height, double viewport)
        {
            // An album is read as one post, under the lowest of its messages.
            var message = entry.Messages[0];
            var read = Find(message);

            // The same post for another reason, or in another shape, is another read.
            if (read != null && (read.Recommendation != entry.Recommendation || read.IsWhole != whole))
            {
                End(read, _updated);
                read = null;
            }

            if (read == null)
            {
                read = _pool.Count > 0 ? _pool.Pop() : new PostRead();
                read.ChatId = message.ChatId;
                read.MessageId = message.Id;
                read.MediaAlbumId = message.MediaAlbumId;
                read.Recommendation = entry.Recommendation;
                read.IsWhole = whole;
                read.LastTop = top;
                read.LastBottom = bottom;

                _reads.Add(read);
                Start(read, _updated);
            }
            else if (read.IsOut)
            {
                read.IsOut = false;
                read.Counted = _updated;
            }

            if (top > read.LastBottom || bottom < read.LastTop)
            {
                // Not scrolled there, but moved by the layout: what it showed before only counts if
                // there was the time to see it.
                if (_updated - read.PartSince >= Shortest)
                {
                    read.Parts.Add(new Part(read.Top, read.Bottom));
                }

                read.Top = top;
                read.Bottom = bottom;
                read.PartSince = _updated;
            }
            else
            {
                read.Top = Math.Min(read.Top, top);
                read.Bottom = Math.Max(read.Bottom, bottom);
            }

            read.LastTop = top;
            read.LastBottom = bottom;
            read.Height = height;
            read.Viewport = viewport;
            read.IsFound = true;
        }

        public void EndUpdate()
        {
            foreach (var read in _reads)
            {
                if (!read.IsFound && !read.IsOut)
                {
                    Count(read, _updated);
                    read.IsOut = true;
                    read.OutSince = _updated;
                }
            }

            Schedule(_updated);
        }

        /// <summary>
        /// Ends every read, for a list that is replaced by another.
        /// </summary>
        public void EndAll()
        {
            var now = Now();

            for (int i = _reads.Count - 1; i >= 0; i--)
            {
                End(_reads[i], now);
            }

            _timer?.Stop();
        }

        private PostRead Find(Message message)
        {
            foreach (var read in _reads)
            {
                if (read.ChatId == message.ChatId && (read.MessageId == message.Id || (read.MediaAlbumId != 0 && read.MediaAlbumId == message.MediaAlbumId)))
                {
                    return read;
                }
            }

            return null;
        }

        private static void Start(PostRead read, long now)
        {
            read.Started = now;
            read.Counted = now;
            read.InView = 0;
            read.Active = 0;
            read.IsOut = false;
            read.IsParked = false;

            read.Parts.Clear();
            read.Top = read.LastTop;
            read.Bottom = read.LastBottom;
            read.PartSince = now;
        }

        private void Count(PostRead read, long now)
        {
            if (read.IsOut || read.IsParked)
            {
                return;
            }

            read.InView += now - read.Counted;
            read.Active += Math.Max(0, Math.Min(now, _lastInput + ActiveFor) - read.Counted);
            read.Counted = now;
        }

        private void End(PostRead read, long now)
        {
            Count(read, now);
            Send(read);

            _reads.Remove(read);

            read.Recommendation = null;
            _pool.Push(read);
        }

        private void EndDue(long now)
        {
            for (int i = _reads.Count - 1; i >= 0; i--)
            {
                var read = _reads[i];
                if (read.IsOut)
                {
                    if (now - read.OutSince >= Shortest)
                    {
                        End(read, now);
                    }
                }
                else if (!read.IsParked && now - read.Started >= Longest)
                {
                    Count(read, now);
                    Send(read);

                    if (now - _lastInput > ActiveFor)
                    {
                        read.IsParked = true;
                    }
                    else
                    {
                        Start(read, now);
                    }
                }
            }
        }

        private void Send(PostRead read)
        {
            if (read.IsParked || read.InView < Shortest)
            {
                return;
            }

            var height = 0;
            var seen = 0;

            if (read.IsWhole && read.Height > 0 && read.Viewport > 0)
            {
                height = (int)Math.Round(read.Height / read.Viewport * 1000);
                seen = (int)Math.Min(1000, Math.Round(GetSeen(read) / read.Height * 1000));
            }

            _clientService.Send(new SendMessageViewMetrics(read.ChatId, read.MessageId,
                (int)Math.Min(read.InView, Longest), (int)Math.Min(read.Active, Longest),
                height, seen, new MessageSourceNewsfeed(), read.Recommendation));
        }

        private static readonly Comparison<Part> _compareParts = (x, y) => x.Top.CompareTo(y.Top);

        // How much of the post its parts cover together.
        private static double GetSeen(PostRead read)
        {
            if (read.Parts.Count == 0)
            {
                return Math.Max(0, Math.Min(read.Bottom, read.Height) - read.Top);
            }

            read.Parts.Add(new Part(read.Top, read.Bottom));
            read.Parts.Sort(_compareParts);

            var seen = 0d;
            var end = 0d;

            foreach (var part in read.Parts)
            {
                var top = Math.Max(part.Top, end);
                var bottom = Math.Min(part.Bottom, read.Height);

                if (bottom > top)
                {
                    seen += bottom - top;
                }

                end = Math.Max(end, bottom);
            }

            return seen;
        }

        private void Schedule(long now)
        {
            var due = long.MaxValue;

            foreach (var read in _reads)
            {
                if (read.IsOut)
                {
                    due = Math.Min(due, read.OutSince + Shortest);
                }
                else if (!read.IsParked)
                {
                    due = Math.Min(due, read.Started + Longest);
                }
            }

            if (due == long.MaxValue)
            {
                _timer?.Stop();
                return;
            }

            if (_timer == null)
            {
                _timer = new DispatcherTimer();
                _timer.Tick += OnTick;
            }
            else if (_timer.IsEnabled && _timerDue <= due)
            {
                // It finds nothing to end then, and is set again: this runs on every frame of a scroll.
                return;
            }

            _timerDue = due;
            _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, due - now));
            _timer.Start();
        }

        private void OnTick(object sender, object e)
        {
            _timer.Stop();

            var now = Now();
            EndDue(now);
            Schedule(now);
        }

        private static long Now()
        {
            return (long)Logger.TickCount;
        }
    }
}
