//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Numerics;
using Telegram.Navigation;
using Telegram.ViewModels;
using Windows.Foundation;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;

namespace Telegram.Views
{
    public sealed partial class ProfilePage
    {
        protected override ConnectedTransition CreateConnectedTransition(NavigationPage other, bool entering)
        {
            // The parameter of the page entering. The chat header opens a profile by chat id, and a
            // chat opened by id has no topic; topics, Saved Messages and direct messages pass
            // something else, and their profiles do not head with the chat.
            if (other is not ChatPage chatPage || ProfileHeader.Visibility != Visibility.Visible || Frame?.Parameter is not long chatId)
            {
                return null;
            }

            if (entering)
            {
                var dialog = chatPage.ViewModel;
                if (dialog?.Chat?.Id != chatId || dialog.Type != DialogType.History || dialog.TopicId != null)
                {
                    return null;
                }
            }
            // The chat page comes back with a new view model, which has no chat until it loads.
            else if (ViewModel == null || ViewModel.ChatId != chatId || ViewModel.IsSavedMessages || ViewModel.Topic != null || ScrollingHost.VerticalOffset > 0)
            {
                return null;
            }

            return new HeaderTransition(this, chatPage.View, chatId, entering);
        }

        // Measured on the way in. Going back, the chat view stays collapsed until its messages load,
        // and the transition plays from this rather than waiting for them.
        private ChatHeaderLayout _chatHeader;

        private void ResumeScrolling()
        {
            InitializeScrolling();
            ProfileHeader.ResumeBackground();
        }

        /// <summary>
        /// Where the chat header's parts are, in the profile page's space.
        /// </summary>
        private sealed class ChatHeaderLayout
        {
            public long ChatId;
            public Vector2 PageSize;
            public Rect Card;

            public Vector2 Photo;
            public float PhotoWidth;

            public Vector2 Title;
            public Vector2 TitleInRoot;

            public bool HasSubtitle;
            public Vector2 Subtitle;
            public Vector2 SubtitleInRow;

            public bool HasBackButton;
            public Vector2 BackButton;
            public float BackButtonWidth;
        }

        /// <summary>
        /// The chat header's card grows into the profile. The profile is clipped to the card and its
        /// backgrounds fade in over it, while the photo, title, status and back button move between
        /// their places in the two headers.
        /// </summary>
        /// <remarks>
        /// Every value is an expression over the frame's progress, which runs linearly here: each part
        /// eases over its own window of the time, forwards in both directions, so going back starts
        /// fast too and nothing starts or stops at full speed. The UI thread does no work per frame.
        /// The profile's scroll expressions are replaced for the duration and started again at the
        /// end; it only runs scrolled to the top, where they all rest.
        /// </remarks>
        private sealed class HeaderTransition : ConnectedTransition
        {
            private static readonly TimeSpan TransitionDuration = TimeSpan.FromMilliseconds(300);

            // How far into its window, from T to T + W, a part is.
            private const string Time = "Clamp((P.Progress - T) / W, 0, 1)";

            // A critically damped spring, divided by where it is at the window's end so that it
            // lands there: it leaves at rest, is fastest a seventh of the way in and settles over the rest.
            private const string Spring = "((1 - (1 + 7 * " + Time + ") * Pow(2.7182818, -7 * " + Time + ")) / 0.9927049)";

            private const string Smooth = "(Square(" + Time + ") * (3 - 2 * " + Time + "))";

            // How far toward the profile a part is: going back, F is 1 and it runs from 1 to 0.
            private const string Moved = "(F + (1 - 2 * F) * " + Spring + ")";
            private const string Faded = "(F + (1 - 2 * F) * " + Smooth + ")";

            // Where the profile's backgrounds are faint enough for the chat's colours to read.
            private const float CrossFadeStart = 0.15f;
            private const float CrossFadeEnd = 0.45f;

            // The profile's own parts come in once the header has made room for them, and going back
            // they all go first, so that what lands is the chat's header alone.
            private const float LeaveEnd = 0.3f;

            private readonly ProfilePage _profile;
            private readonly ChatView _chat;
            private readonly long _chatId;
            private readonly bool _entering;

            private readonly List<Visual> _faded = new();
            private readonly List<Visual> _moved = new();
            private readonly List<Visual> _scaled = new();

            private CompositionPropertySet _properties;

            private ExpressionAnimation _fade;
            private ExpressionAnimation _chatFade;
            private ExpressionAnimation _rise;
            private ExpressionAnimation _shift;
            private ExpressionAnimation _scale;
            private ExpressionAnimation _follow;
            private ExpressionAnimation _grow;

            private Visual _page;
            private CompositionClip _pageClip;
            private CompositionGeometricClip _clip;
            private CompositionRoundedRectangleGeometry _geometry;

            private Visual _buttons;
            private Vector3 _buttonsCenter;

            private bool _waiting;

            public HeaderTransition(ProfilePage profile, ChatView chat, long chatId, bool entering)
            {
                _profile = profile;
                _chat = chat;
                _chatId = chatId;
                _entering = entering;
            }

            public override TimeSpan Duration => TransitionDuration;

            protected override void OnBegin(CompositionPropertySet properties)
            {
                _properties = properties;
                _page = ElementComposition.GetElementVisual(_profile);

                // Not laid out, it would show whole and unclipped for a frame.
                if (_entering)
                {
                    _page.Opacity = 0;
                }
                else if (_profile._chatHeader is ChatHeaderLayout layout && layout.ChatId == _chatId && layout.PageSize == _profile.ActualSize)
                {
                    // The chat shows up under the profile whenever it has loaded.
                    Build(layout);
                    Start();
                    return;
                }

                _waiting = true;
                _profile.LayoutUpdated += OnLayoutUpdated;
            }

            private void OnLayoutUpdated(object sender, object e)
            {
                var header = _profile.ProfileHeader;

                // The page shown again, or just added, is laid out in this pass at the earliest, and
                // the profile's title arrives with its view model.
                if (_profile.ActualSize.X == 0
                    || _chat.Header.ActualSize.X == 0
                    || _chat.Title.ActualSize.X == 0
                    || header.HeaderPhoto.ActualSize.X == 0
                    || header.Title.ActualSize.X == 0)
                {
                    return;
                }

                StopWaiting();

                var layout = Measure();
                _profile._chatHeader = layout;

                Build(layout);
                Start();
            }

            private void StopWaiting()
            {
                if (_waiting)
                {
                    _waiting = false;
                    _profile.LayoutUpdated -= OnLayoutUpdated;
                }
            }

            private ChatHeaderLayout Measure()
            {
                var layout = new ChatHeaderLayout
                {
                    ChatId = _chatId,
                    PageSize = _profile.ActualSize,
                    Card = Bounds(_chat.Header),
                    Photo = Anchor(_chat.PhotoRoot, _profile, false),
                    PhotoWidth = Width(_chat.PhotoRoot),
                    Title = Anchor(_chat.Title, _profile, true),
                    TitleInRoot = Anchor(_chat.Title, _chat.TitleRoot, true),
                    HasSubtitle = IsShown(_chat.Subtitle),
                    HasBackButton = IsShown(_chat.BackButton)
                };

                if (layout.HasSubtitle)
                {
                    layout.Subtitle = Anchor(_chat.Subtitle, _profile, true);
                    layout.SubtitleInRow = Anchor(_chat.Subtitle, (FrameworkElement)_chat.Subtitle.Parent, true);
                }

                if (layout.HasBackButton)
                {
                    layout.BackButton = Anchor(_chat.BackButton, _profile, false);
                    layout.BackButtonWidth = Width(_chat.BackButton);
                }

                return layout;
            }

            private void Build(ChatHeaderLayout layout)
            {
                var compositor = _page.Compositor;
                var header = _profile.ProfileHeader;

                _fade = compositor.CreateExpressionAnimation(Faded);
                _chatFade = compositor.CreateExpressionAnimation("1 - " + Faded);
                _rise = compositor.CreateExpressionAnimation("D * (1 - " + Moved + ")");
                _shift = compositor.CreateExpressionAnimation("Vector3(V.X, V.Y, 0) * (1 - " + Moved + ")");
                _scale = compositor.CreateExpressionAnimation("Vector3(1 - K * (1 - " + Moved + "), 1 - K * (1 - " + Moved + "), 1)");
                _follow = compositor.CreateExpressionAnimation("Vector3(V.X, V.Y, 0) * " + Moved);
                _grow = compositor.CreateExpressionAnimation("Vector3(1 + K * " + Moved + ", 1 + K * " + Moved + ", 1)");

                // The card's shape, grown into the page's. It and everything shared move over the
                // whole time, as one.
                var card = layout.Card;
                var page = _profile.ActualSize;
                var radius = (float)_chat.HeaderCard.CornerRadius.TopLeft;

                _geometry = compositor.CreateRoundedRectangleGeometry();
                _clip = compositor.CreateGeometricClip(_geometry);

                var offset = compositor.CreateExpressionAnimation("V * (1 - " + Moved + ")");
                offset.SetVector2Parameter("V", new Vector2((float)card.X, (float)card.Y));
                Run(_geometry, "Offset", offset, 0, 1);

                var size = compositor.CreateExpressionAnimation("S - V * (1 - " + Moved + ")");
                size.SetVector2Parameter("S", page);
                size.SetVector2Parameter("V", page - new Vector2((float)card.Width, (float)card.Height));
                Run(_geometry, "Size", size, 0, 1);

                var corners = compositor.CreateExpressionAnimation("Vector2(D, D) * (1 - " + Moved + ")");
                corners.SetScalarParameter("D", radius);
                Run(_geometry, "CornerRadius", corners, 0, 1);

                _pageClip = _page.Clip;
                _page.Clip = _clip;
                _page.Opacity = 1;

                // Over the card, which shows through until they are in.
                Fade(_profile.PageBackground, 0, 0.5f);
                Fade(_profile.BackgroundRoot, 0, 0.5f);
                Fade(header.ClipperBackground, 0, 0.5f);
                Fade(header.HeaderBackground, 0, 0.5f);
                Arrive(header.GiftsCover, 0.45f, 1, 0);

                // It draws the pattern, tinted. The pattern element itself rests at opacity 0, as
                // the source the glow copies, and is left alone.
                Arrive(header.HeaderGlow, 0.45f, 1, 0);

                // The same picture in both headers: the chat's would show under the profile's while
                // the backgrounds are faint.
                Hide(_chat.PhotoRoot);
                Share(header.HeaderPhoto, header.HeaderPhoto, layout.Photo, layout.PhotoWidth / Width(header.HeaderPhoto), false);

                // The text is drawn in each header's own colours, white over a coloured profile
                // header: the chat's copy moves along with the profile's and the two cross-fade.
                var title = (float)(_chat.Title.FontSize / header.Title.FontSize);
                Share(header.TitleRoot, header.Title, layout.Title, title, true);
                Follow(_chat.TitleRoot, layout.TitleInRoot, layout.Title, Anchor(header.Title, _profile, true), title);
                CrossFade(header.TitleRoot, _chat.TitleRoot);

                var subtitleRow = (FrameworkElement)_chat.Subtitle.Parent;
                if (layout.HasSubtitle)
                {
                    var subtitle = (float)(_chat.Subtitle.FontSize / header.Subtitle.FontSize);
                    Share(header.SubtitleRoot, header.Subtitle, layout.Subtitle, subtitle, true);
                    Follow(subtitleRow, layout.SubtitleInRow, layout.Subtitle, Anchor(header.Subtitle, _profile, true), subtitle);
                    CrossFade(header.SubtitleRoot, subtitleRow);
                }
                else
                {
                    Arrive(header.SubtitleRoot, 0.4f, 0.95f, 0);
                    ChatFade(subtitleRow, CrossFadeStart, CrossFadeEnd);
                }

                if (layout.HasBackButton)
                {
                    Share(_profile.BackButton, _profile.BackButton, layout.BackButton, layout.BackButtonWidth / Width(_profile.BackButton), false);
                    CrossFade(_profile.BackButton, _chat.BackButton);
                }
                else
                {
                    Arrive(_profile.BackButton, 0.3f, 0.8f, 0);
                }

                // The chat's actions have no place to move to: they go under the backgrounds, and
                // the profile's own come in once those are.
                _buttons = ElementComposition.GetElementVisual(header.Buttons);
                _buttonsCenter = _buttons.CenterPoint;
                _buttons.CenterPoint = new Vector3(header.Buttons.ActualSize / 2, 0);

                _scale.SetScalarParameter("K", 0.1f);
                Run(_buttons, "Scale", _scale, LateStart(0.3f), LateEnd(0.8f));
                _scaled.Add(_buttons);

                Arrive(header.Buttons, 0.3f, 0.8f, 0);
                Arrive(header.FooterRoot, 0.3f, 0.8f, 0);
                Arrive(_profile.EditRoot, 0.3f, 0.8f, 0);

                Arrive(header.ControlsRoot, 0.4f, 0.95f, 32);
                Arrive(_profile.HeaderPanel, 0.5f, 1, 40);
                Arrive(_profile.MediaFrame, 0.5f, 1, 40);

                // The messages and the composer fade under the growing card, and going back come
                // in as it shrinks off them.
                ChatFade(_chat.RootGrid, _entering ? 0 : 0.1f, _entering ? 0.45f : 0.6f);
            }

            protected override void OnCompleted()
            {
                StopWaiting();

                if (_clip == null)
                {
                    return;
                }

                foreach (var visual in _faded)
                {
                    visual.StopAnimation("Opacity");
                    visual.Opacity = 1;
                }

                foreach (var visual in _moved)
                {
                    visual.StopAnimation("Translation");
                    visual.StopAnimation("Translation.Y");
                    visual.Properties.InsertVector3("Translation", Vector3.Zero);
                }

                foreach (var visual in _scaled)
                {
                    visual.StopAnimation("Scale");
                    visual.Scale = Vector3.One;
                }

                _buttons.CenterPoint = _buttonsCenter;

                _page.Clip = _pageClip;
                _clip.Dispose();
                _geometry.Dispose();

                if (_entering)
                {
                    _profile.ResumeScrolling();
                }
            }

            /// <summary>
            /// Runs <paramref name="animation"/> over the window from <paramref name="start"/> to
            /// <paramref name="end"/>, as fractions of the duration.
            /// </summary>
            private void Run(CompositionObject target, string property, ExpressionAnimation animation, float start, float end)
            {
                animation.SetReferenceParameter("P", _properties);
                animation.SetScalarParameter("T", start);
                animation.SetScalarParameter("W", end - start);
                animation.SetScalarParameter("F", _entering ? 0 : 1);
                target.StartAnimation(property, animation);
            }

            private float LateStart(float start) => _entering ? start : 0;

            private float LateEnd(float end) => _entering ? end : LeaveEnd;

            private void Fade(UIElement element, float start, float end)
            {
                var visual = ElementComposition.GetElementVisual(element);
                Run(visual, "Opacity", _fade, start, end);
                _faded.Add(visual);
            }

            private void ChatFade(UIElement element, float start, float end)
            {
                var visual = ElementComposition.GetElementVisual(element);
                Run(visual, "Opacity", _chatFade, start, end);
                _faded.Add(visual);
            }

            private void Hide(UIElement element)
            {
                var visual = ElementComposition.GetElementVisual(element);
                visual.Opacity = 0;
                _faded.Add(visual);
            }

            /// <summary>
            /// One of the profile's own parts, which fades in from <paramref name="start"/> to
            /// <paramref name="end"/>, rising <paramref name="distance"/> into place, and goes back
            /// out first.
            /// </summary>
            private void Arrive(UIElement element, float start, float end, float distance)
            {
                start = LateStart(start);
                end = LateEnd(end);

                Fade(element, start, end);

                if (distance != 0)
                {
                    ElementCompositionPreview.SetIsTranslationEnabled(element, true);

                    var visual = ElementComposition.GetElementVisual(element);
                    _rise.SetScalarParameter("D", distance);
                    Run(visual, "Translation.Y", _rise, start, end);
                    _moved.Add(visual);
                }
            }

            /// <summary>
            /// The profile's <paramref name="profile"/> comes in as the chat's <paramref name="chat"/>
            /// goes, both while the backgrounds behind them change.
            /// </summary>
            private void CrossFade(UIElement profile, UIElement chat)
            {
                Fade(profile, CrossFadeStart, CrossFadeEnd);
                ChatFade(chat, CrossFadeStart, CrossFadeEnd);
            }

            /// <summary>
            /// Moves <paramref name="moved"/> so that <paramref name="anchor"/>, inside it, starts
            /// over <paramref name="start"/> at <paramref name="scale"/> and comes to rest: by its
            /// leading edge for text, which the chat aligns left and the profile centres, else by its
            /// centre.
            /// </summary>
            private void Share(FrameworkElement moved, FrameworkElement anchor, Vector2 start, float scale, bool leading)
            {
                ElementCompositionPreview.SetIsTranslationEnabled(moved, true);

                var visual = ElementComposition.GetElementVisual(moved);
                var center = new Vector2(visual.CenterPoint.X, visual.CenterPoint.Y);

                var local = Anchor(anchor, moved, leading);
                var rest = Anchor(anchor, _profile, leading);

                // Composition scales about the centre point, then translates: this offset puts the
                // anchor over the start at the start scale, and eases to zero as the scale eases to 1.
                var shrink = 1 - scale;
                var shift = start - rest + shrink * (local - center);

                // A running expression on a channel would win over the vector.
                visual.StopAnimation("Translation.Y");

                _shift.SetVector2Parameter("V", shift);
                Run(visual, "Translation", _shift, 0, 1);
                _moved.Add(visual);

                _scale.SetScalarParameter("K", shrink);
                Run(visual, "Scale", _scale, 0, 1);
                _scaled.Add(visual);
            }

            /// <summary>
            /// The chat's side of <see cref="Share"/>: <paramref name="moved"/> rests with the point
            /// <paramref name="local"/> inside it at <paramref name="start"/>, and goes along with
            /// the profile's copy to <paramref name="target"/>, growing to its size.
            /// </summary>
            private void Follow(FrameworkElement moved, Vector2 local, Vector2 start, Vector2 target, float scale)
            {
                ElementCompositionPreview.SetIsTranslationEnabled(moved, true);

                var visual = ElementComposition.GetElementVisual(moved);
                var center = new Vector2(visual.CenterPoint.X, visual.CenterPoint.Y);

                // The profile's copy grows from scale to 1. The chat's is scale times its size at
                // rest, so to match it grows from 1 to 1 / scale.
                var grow = 1 / scale - 1;

                _follow.SetVector2Parameter("V", target - start - grow * (local - center));
                Run(visual, "Translation", _follow, 0, 1);
                _moved.Add(visual);

                _grow.SetScalarParameter("K", grow);
                Run(visual, "Scale", _grow, 0, 1);
                _scaled.Add(visual);
            }

            private static Vector2 Anchor(FrameworkElement element, UIElement root, bool leading)
            {
                var size = element.ActualSize;
                var point = element.TransformToVisual(root).TransformPoint(new Point(leading ? 0 : size.X / 2, size.Y / 2));

                return new Vector2((float)point.X, (float)point.Y);
            }

            private Rect Bounds(FrameworkElement element)
            {
                var size = element.ActualSize;
                return element.TransformToVisual(_profile).TransformBounds(new Rect(0, 0, size.X, size.Y));
            }

            // As drawn, render transforms included: the chat's back button is scaled down.
            private float Width(FrameworkElement element)
            {
                return (float)Bounds(element).Width;
            }

            private static bool IsShown(FrameworkElement element)
            {
                if (element.ActualSize.X == 0)
                {
                    return false;
                }

                for (var parent = element; parent != null; parent = parent.Parent as FrameworkElement)
                {
                    if (parent.Visibility != Visibility.Visible)
                    {
                        return false;
                    }
                }

                return true;
            }
        }
    }
}
