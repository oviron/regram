//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Numerics;
using Telegram.Common;
using Telegram.Composition;
using Telegram.Navigation.Services;
using Windows.Foundation;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Markup;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Navigation
{
    /// <summary>
    /// How a page enters. <see cref="Default"/> lets the frame choose from the navigation mode and
    /// the pages' own <see cref="NavigationPage.Transition"/>.
    /// </summary>
    public enum PageTransition
    {
        Default,
        None,

        /// <summary>The incoming page slides in from the trailing edge, on top.</summary>
        Forward,

        /// <summary>The outgoing page slides out to the trailing edge, on top.</summary>
        Backward,

        /// <summary>The incoming page rises from below, on top: a top-level destination rather than a step into one.</summary>
        Entrance,

        /// <summary>The outgoing page sinks, on top: back from an <see cref="Entrance"/>.</summary>
        Exit
    }

    /// <summary>
    /// What a <see cref="NavigationFrame"/> does with a page once it stops showing it.
    /// </summary>
    public enum PageRetention
    {
        /// <summary>Dropped, and created again the next time.</summary>
        Discard,

        /// <summary>Kept out of the tree, one per type, while the frame's <see cref="NavigationFrame.CacheSize"/> allows.</summary>
        Cache,

        /// <summary>Kept out of the tree, one per type, whatever the cache size.</summary>
        Keep,

        /// <summary>Kept in the tree, collapsed, one per type: it never unloads.</summary>
        Resident
    }

    public sealed class PageTransitionContext
    {
        public PageTransitionContext(NavigationPage from, NavigationPage to, PageTransition transition, CompositionPropertySet properties)
        {
            From = from;
            To = to;
            Transition = transition;
            Properties = properties;
        }

        public NavigationPage From { get; }

        public NavigationPage To { get; }

        /// <summary>
        /// Forward, Backward, or None when the pages swap at once.
        /// </summary>
        public PageTransition Transition { get; }

        /// <summary>
        /// Its "Progress" scalar goes from 0 to 1 over the transition, already eased: anything that
        /// moves with the pages binds an expression to it. It is 1 when the transition is None.
        /// </summary>
        public CompositionPropertySet Properties { get; }
    }

    /// <summary>
    /// A transition that moves parts of one page into the other instead of moving the pages. The
    /// page that creates it, through <see cref="NavigationPage.CreateConnectedTransition"/>, drives everything that
    /// moves from the frame's Progress; the frame only stacks the pages and plays the progress.
    /// </summary>
    public abstract class ConnectedTransition
    {
        private NavigationFrame _frame;

        /// <summary>
        /// How long Progress takes to go from 0 to 1. It runs linearly: the transition eases its parts.
        /// </summary>
        public abstract TimeSpan Duration { get; }

        internal void Begin(NavigationFrame frame, CompositionPropertySet properties)
        {
            _frame = frame;
            OnBegin(properties);
        }

        internal void Complete()
        {
            _frame = null;
            OnCompleted();
        }

        /// <summary>
        /// Both pages are in the tree and stacked, with Progress at 0, but the one entering may not
        /// be laid out yet. The frame holds the progress until <see cref="Start"/>, and past its hold
        /// limit ends the transition without motion.
        /// </summary>
        protected abstract void OnBegin(CompositionPropertySet properties);

        /// <summary>
        /// Plays the progress. Does nothing once the transition has ended.
        /// </summary>
        protected void Start()
        {
            _frame?.StartConnectedTransition(this);
        }

        /// <summary>
        /// The transition is over, played out or cut short, and Progress is at 1: whatever the transition
        /// changed goes back.
        /// </summary>
        protected abstract void OnCompleted();
    }

    public sealed class NavigationPageReleasedEventArgs : EventArgs
    {
        public NavigationPageReleasedEventArgs(NavigationPage page, bool navigation)
        {
            Page = page;
            Navigation = navigation;
        }

        public NavigationPage Page { get; }

        /// <summary>
        /// False when the page is reused in place for the navigation that released it, rather than
        /// left: the meaning of <see cref="IActivablePage.Deactivate(bool)"/>'s argument.
        /// </summary>
        public bool Navigation { get; }
    }

    /// <summary>
    /// Shows one <see cref="NavigationPage"/> at a time and moves between them. It knows nothing of
    /// history: <see cref="Services.NavigationService"/> keeps that, and the tab hosts need none.
    /// </summary>
    /// <remarks>
    /// Pages are the panel's own children and stay where they were added until they are released,
    /// so a page is never reparented, and the one leaving stays live, drawn and laid out, until its
    /// transition ends. Nothing waits for a frame: the incoming page is added and the transition
    /// starts in the same pass.
    /// </remarks>
    public partial class NavigationFrame : Panel
    {
        // A 48 px slide and a cross-fade over 150 ms, decelerating: 1 - (1 - t)^3.
        private const float Distance = 48;
        private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(150);

        private readonly Dictionary<Type, NavigationPage> _cache = new();
        private readonly List<Type> _cacheOrder = new();

        private NavigationPage _content;
        private NavigationPage _leaving;
        private bool _releasePending;
        private bool _animated;
        private int _version;

        private NavigationPage _focusFrom;

        // A still copy of a page that is reused in place: it stands for the page leaving.
        private SpriteVisual _frozen;
        private NavigationPage _frozenPage;
        private int _frozenToken;
        private SpriteVisual _snapshot;
        private Border _snapshotHost;
        private ConnectedTransition _connected;
        private bool _held;
        private DispatcherTimer _holdTimer;

        // Longer than a chat takes to load from the local database. Past it the transition is dropped:
        // played late, it would slide the old content in.
        private static readonly TimeSpan HoldLimit = TimeSpan.FromSeconds(1);

        private CompositionPropertySet _properties;
        private ScalarKeyFrameAnimation _progress;
        private ScalarKeyFrameAnimation _connectedProgress;
        private ExpressionAnimation _fadeIn;
        private ExpressionAnimation _fadeOut;
        private ExpressionAnimation _slideIn;
        private ExpressionAnimation _slideOut;

        /// <summary>
        /// How many <see cref="PageRetention.Cache"/> pages are kept.
        /// </summary>
        public int CacheSize { get; set; } = 10;

        public NavigationPage Content => _content;

        /// <summary>
        /// The service whose history this frame shows; null for a frame driven directly, such as a tab host.
        /// </summary>
        public INavigationService NavigationService { get; internal set; }

        public Type SourcePageType { get; private set; }

        public object Parameter { get; private set; }

        /// <summary>
        /// Before anything changes; cancellable. The current page's own OnNavigatingFrom runs after it.
        /// </summary>
        public event EventHandler<NavigatingEventArgs> Navigating;

        /// <summary>
        /// The incoming page, resolved and not yet in the tree: where its view model is set.
        /// </summary>
        public event EventHandler<NavigatedEventArgs> Preparing;

        /// <summary>
        /// The incoming page is the content, in the tree. The outgoing page's OnNavigatedFrom and the
        /// incoming page's OnNavigatedTo run after it.
        /// </summary>
        public event EventHandler<NavigatedEventArgs> Navigated;

        public event EventHandler<PageTransitionContext> TransitionStarting;

        /// <summary>
        /// A page stopped showing, at the end of its exit, or at once when there was none, or was
        /// reused in place.
        /// </summary>
        public event EventHandler<NavigationPageReleasedEventArgs> Released;

        public bool Navigate(Type sourcePageType, object parameter = null, PageTransition transition = PageTransition.Default, NavigationMode mode = NavigationMode.New)
        {
            if (sourcePageType == null)
            {
                throw new ArgumentNullException(nameof(sourcePageType));
            }

            // Taken by this navigation or by none: a copy outlives only the navigation it was for.
            var frozen = _frozen;
            var frozenPage = _frozenPage;
            _frozen = null;
            _frozenPage = null;

            var previous = _content;
            var navigating = new NavigatingEventArgs
            {
                NavigationMode = mode,
                Transition = transition,
                SourcePageType = sourcePageType,
                Parameter = parameter,
                TargetPageType = sourcePageType,
                TargetPageParameter = parameter,
                Content = previous
            };

            Navigating?.Invoke(this, navigating);

            if (navigating.Cancel)
            {
                DisposeSnapshot(frozen);
                return false;
            }

            if (previous != null)
            {
                previous.RaiseNavigatingFrom(navigating);

                if (navigating.Cancel)
                {
                    DisposeSnapshot(frozen);
                    return false;
                }
            }

            // A navigation during a transition ends it first, so the page leaving now is the only one.
            // This is also what runs the pending release of a page that is being entered again.
            CompleteTransition();

            var page = Resolve(sourcePageType);
            var inPlace = page == previous;

            if (inPlace)
            {
                Released?.Invoke(this, new NavigationPageReleasedEventArgs(page, false));
            }

            var navigated = new NavigatedEventArgs
            {
                NavigationMode = mode,
                Transition = transition,
                SourcePageType = sourcePageType,
                Parameter = parameter,
                Content = page
            };

            Preparing?.Invoke(this, navigated);

            _content = page;
            SourcePageType = sourcePageType;
            Parameter = parameter;

            if (inPlace is false)
            {
                DisposeSnapshot(frozen);
                Show(previous, page, Resolve(transition, mode, previous, page));
            }
            else if (frozen != null && frozenPage == page)
            {
                ShowInPlace(page, frozen, Resolve(transition, mode, previous, page));
            }
            else
            {
                DisposeSnapshot(frozen);
            }

            Navigated?.Invoke(this, navigated);

            previous?.RaiseNavigatedFrom(navigated);
            page.RaiseNavigatedTo(navigated);

            if (_releasePending)
            {
                CompleteTransition();
            }

            return true;
        }

        /// <summary>
        /// Releases every page, the current one included, and forgets the cache: the frame shows
        /// nothing after it. For a host that is going away.
        /// </summary>
        public void Clear()
        {
            DiscardFrozenContent();
            CompleteTransition();

            if (_holdTimer != null)
            {
                _holdTimer.Tick -= OnHoldTimerTick;
                _holdTimer = null;
            }

            var content = _content;
            if (content != null)
            {
                _content = null;
                SourcePageType = null;
                Parameter = null;

                // Out of the cache first, so that it is released rather than parked.
                if (_cache.Remove(content.GetType()))
                {
                    _cacheOrder.Remove(content.GetType());
                }

                content.IsLeaving = true;
                Release(content, true);
            }

            ClearCache(true);

            for (int i = 0; i < Children.Count; i++)
            {
                if (Children[i] is NavigationPage child)
                {
                    child.Frame = null;
                }
            }

            Children.Clear();
        }

        /// <summary>
        /// Drops the cached pages, except the current one; with <paramref name="all"/>, the kept and
        /// resident ones too.
        /// </summary>
        public void ClearCache(bool all = false)
        {
            for (int i = _cacheOrder.Count - 1; i >= 0; i--)
            {
                var type = _cacheOrder[i];
                var page = _cache[type];

                if (page == _content || (all is false && page.Retention != PageRetention.Cache))
                {
                    continue;
                }

                _cache.Remove(type);
                _cacheOrder.RemoveAt(i);

                // A parked page was only deactivated as one reused in place; this is its last release.
                if (page.Retention == PageRetention.Resident && page != _leaving && page.Frame == this)
                {
                    Released?.Invoke(this, new NavigationPageReleasedEventArgs(page, true));
                    Children.Remove(page);
                    page.Frame = null;
                }
            }
        }

        /// <summary>
        /// Takes a still copy of the current page when navigating to <paramref name="sourcePageType"/>
        /// would reuse it in place with a transition, so that the transition has a page to move out.
        /// </summary>
        /// <remarks>
        /// The copy is taken at the commit that follows the call, so the page must not change before
        /// a frame has rendered. Navigate after it, and only while <see cref="IsFrozen"/> holds: the
        /// next navigation takes the copy, whichever it is.
        /// </remarks>
        public bool TryFreezeContent(Type sourcePageType, PageTransition transition, NavigationMode mode, out int token)
        {
            DiscardFrozenContent();
            token = 0;

            var content = _content;

            // Not rendering, no frame would ever come to take the copy.
            if (content == null || XamlRoot is not XamlRoot xamlRoot || xamlRoot.IsHostVisible is false)
            {
                return false;
            }

            if (_cache.TryGetValue(sourcePageType, out NavigationPage cached) is false || cached != content)
            {
                return false;
            }

            if (Resolve(transition, mode, content, content) is not (PageTransition.Forward or PageTransition.Backward))
            {
                return false;
            }

            // The navigation would end it anyway, and mid-transition the copy would catch the page
            // still fading in.
            CompleteTransition();

            if (BootStrapper.Current.Compositor.TryCreateFrozenVisual(content, out SpriteVisual frozen) is false)
            {
                return false;
            }

            _frozen = frozen;
            _frozenPage = content;

            token = ++_frozenToken;
            return true;
        }

        public bool IsFrozen(int token)
        {
            return _frozen != null && _frozenToken == token;
        }

        public void DiscardFrozenContent()
        {
            var frozen = _frozen;

            _frozen = null;
            _frozenPage = null;

            DisposeSnapshot(frozen);
        }

        private NavigationPage Resolve(Type type)
        {
            if (_cache.TryGetValue(type, out NavigationPage cached))
            {
                var index = _cacheOrder.IndexOf(type);
                if (index != _cacheOrder.Count - 1)
                {
                    _cacheOrder.RemoveAt(index);
                    _cacheOrder.Add(type);
                }

                return cached;
            }

            var page = Create(type);

            if (page.Retention != PageRetention.Discard)
            {
                _cache[type] = page;
                _cacheOrder.Add(type);

                TrimCache();
            }

            return page;
        }

        private void TrimCache()
        {
            var count = 0;

            for (int i = _cacheOrder.Count - 1; i >= 0; i--)
            {
                var type = _cacheOrder[i];
                var page = _cache[type];

                if (page.Retention != PageRetention.Cache || page == _content || page == _leaving)
                {
                    continue;
                }

                if (++count > CacheSize)
                {
                    _cache.Remove(type);
                    _cacheOrder.RemoveAt(i);
                }
            }
        }

        private static NavigationPage Create(Type type)
        {
            // What Frame does: the XAML type information has an activator for every page, and it
            // needs no reflection metadata on .NET Native or NativeAOT.
            if (Application.Current is IXamlMetadataProvider provider && provider.GetXamlType(type) is IXamlType xamlType)
            {
                if (xamlType.ActivateInstance() is NavigationPage page)
                {
                    return page;
                }
            }

            return Activator.CreateInstance(type) as NavigationPage
                ?? throw new ArgumentException(type + " is not a NavigationPage", nameof(type));
        }

        private PageTransition Resolve(PageTransition transition, NavigationMode mode, NavigationPage previous, NavigationPage page)
        {
            if (previous == null || PowerSavingPolicy.AreSmoothTransitionsEnabled is false)
            {
                return PageTransition.None;
            }

            if (transition != PageTransition.Default)
            {
                return transition;
            }

            // Forward, the page entering decides; back, the page leaving, as it entered.
            if (mode == NavigationMode.Back)
            {
                return previous.Transition switch
                {
                    PageTransition.None => PageTransition.None,
                    PageTransition.Entrance => PageTransition.Exit,
                    _ => PageTransition.Backward
                };
            }

            return page.Transition switch
            {
                PageTransition.None => PageTransition.None,
                PageTransition.Entrance => PageTransition.Entrance,
                _ => PageTransition.Forward
            };
        }

        private void Show(NavigationPage previous, NavigationPage page, PageTransition transition)
        {
            if (page.Frame == this)
            {
                page.Visibility = Visibility.Visible;
            }
            else
            {
                page.Frame = this;
                Children.Add(page);
            }

            _properties ??= BootStrapper.Current.Compositor.CreatePropertySet();

            if (previous == null)
            {
                _properties.InsertScalar("Progress", 1);
                TransitionStarting?.Invoke(this, new PageTransitionContext(null, page, PageTransition.None, _properties));
                return;
            }

            previous.IsLeaving = true;
            previous.IsHitTestVisible = false;

            _leaving = previous;
            _version++;

            MoveFocus(previous, page);

            if (transition == PageTransition.None)
            {
                _properties.InsertScalar("Progress", 1);
                _releasePending = true;

                TransitionStarting?.Invoke(this, new PageTransitionContext(previous, page, PageTransition.None, _properties));
                return;
            }

            var compositor = EnsureAnimations();

            // Sideways for a step, mirrored in RTL; up and down for a top-level destination.
            var vertical = transition is PageTransition.Entrance or PageTransition.Exit;
            var x = vertical ? 0 : FlowDirection == FlowDirection.RightToLeft ? -Distance : Distance;
            var y = vertical ? Distance : 0;

            _properties.InsertScalar("Progress", 0);

            var incoming = Prepare(page);
            var outgoing = Prepare(previous);

            _animated = true;

            var backward = transition is PageTransition.Backward or PageTransition.Exit;

            // Asked of the page that would move: the one entering forward, the one leaving back.
            var connected = backward
                ? previous.RaiseCreateConnectedTransition(page, false)
                : page.RaiseCreateConnectedTransition(previous, true);

            if (connected != null)
            {
                Canvas.SetZIndex(previous, backward ? 1 : 0);
                Canvas.SetZIndex(page, backward ? 0 : 1);

                _connected = connected;

                TransitionStarting?.Invoke(this, new PageTransitionContext(previous, page, transition, _properties));

                Hold();
                connected.Begin(this, _properties);
                return;
            }

            // The page moving is the one on top: the incoming one forward, the outgoing one back.
            if (backward)
            {
                Canvas.SetZIndex(previous, 1);
                Canvas.SetZIndex(page, 0);

                _slideOut.SetScalarParameter("X", x);
                _slideOut.SetScalarParameter("Y", y);
                outgoing.StartAnimation("Translation", _slideOut);
            }
            else
            {
                Canvas.SetZIndex(previous, 0);
                Canvas.SetZIndex(page, 1);

                _slideIn.SetScalarParameter("X", x);
                _slideIn.SetScalarParameter("Y", y);
                incoming.StartAnimation("Translation", _slideIn);
            }

            incoming.StartAnimation("Opacity", _fadeIn);
            outgoing.StartAnimation("Opacity", _fadeOut);

            TransitionStarting?.Invoke(this, new PageTransitionContext(previous, page, transition, _properties));

            // Only the key frame is in the batch: expressions never complete.
            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            batch.Completed += new Completion(this, _version).OnCompleted;

            _properties.StartAnimation("Progress", _progress);

            batch.End();
        }

        private Compositor EnsureAnimations()
        {
            var compositor = _properties.Compositor;
            if (_progress == null)
            {
                _progress = compositor.CreateScalarKeyFrameAnimation();
                _progress.InsertKeyFrame(0, 0);
                _progress.InsertKeyFrame(1, 1, compositor.CreateCubicBezierEasingFunction(new Vector2(0.33f, 1), new Vector2(0.68f, 1)));
                _progress.Duration = Duration;

                _fadeIn = compositor.CreateExpressionAnimation("P.Progress");
                _fadeOut = compositor.CreateExpressionAnimation("1 - P.Progress");
                _slideIn = compositor.CreateExpressionAnimation("Vector3(X * (1 - P.Progress), Y * (1 - P.Progress), 0)");
                _slideOut = compositor.CreateExpressionAnimation("Vector3(X * P.Progress, Y * P.Progress, 0)");

                _fadeIn.SetReferenceParameter("P", _properties);
                _fadeOut.SetReferenceParameter("P", _properties);
                _slideIn.SetReferenceParameter("P", _properties);
                _slideOut.SetReferenceParameter("P", _properties);
            }

            return compositor;
        }

        /// <summary>
        /// The transition of a page reused in place, with <paramref name="snapshot"/>, its copy from
        /// before the navigation, as the page leaving. Nothing is released at the end: the page that
        /// left is the one still showing.
        /// </summary>
        private void ShowInPlace(NavigationPage page, SpriteVisual snapshot, PageTransition transition)
        {
            if (transition is not (PageTransition.Forward or PageTransition.Backward))
            {
                DisposeSnapshot(snapshot);
                return;
            }

            if (_snapshotHost == null)
            {
                _snapshotHost = new Border
                {
                    IsHitTestVisible = false
                };
            }

            // Clear removes every child, this one included.
            if (_snapshotHost.Parent != this)
            {
                Children.Add(_snapshotHost);
            }

            _properties ??= BootStrapper.Current.Compositor.CreatePropertySet();

            var compositor = EnsureAnimations();
            var x = FlowDirection == FlowDirection.RightToLeft ? -Distance : Distance;

            _properties.InsertScalar("Progress", 0);

            var incoming = Prepare(page);

            _snapshot = snapshot;
            _animated = true;
            _version++;

            ElementCompositionPreview.SetElementChildVisual(_snapshotHost, snapshot);

            if (transition == PageTransition.Backward)
            {
                Canvas.SetZIndex(_snapshotHost, 1);
                Canvas.SetZIndex(page, 0);

                // A plain visual has no Translation: the copy sits at the origin, so Offset is the slide.
                _slideOut.SetScalarParameter("X", x);
                _slideOut.SetScalarParameter("Y", 0);
                snapshot.StartAnimation("Offset", _slideOut);
            }
            else
            {
                Canvas.SetZIndex(_snapshotHost, 0);
                Canvas.SetZIndex(page, 1);

                _slideIn.SetScalarParameter("X", x);
                _slideIn.SetScalarParameter("Y", 0);
                incoming.StartAnimation("Translation", _slideIn);
            }

            incoming.StartAnimation("Opacity", _fadeIn);
            snapshot.StartAnimation("Opacity", _fadeOut);

            // At progress 0 the copy covers the page, which still shows the content it had.
            if (page.DefersInPlaceTransition)
            {
                Hold();
                return;
            }

            StartProgress(compositor);
        }

        private void Hold()
        {
            _held = true;

            if (_holdTimer == null)
            {
                _holdTimer = new DispatcherTimer
                {
                    Interval = HoldLimit
                };
                _holdTimer.Tick += OnHoldTimerTick;
            }

            _holdTimer.Start();
        }

        private void StartProgress(Compositor compositor)
        {
            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            batch.Completed += new Completion(this, _version).OnCompleted;

            if (_connected != null)
            {
                // Linear in time: a connected transition eases each of its parts itself, in the
                // direction it runs, which an eased progress played backwards would not.
                if (_connectedProgress == null)
                {
                    _connectedProgress = compositor.CreateScalarKeyFrameAnimation();
                    _connectedProgress.InsertKeyFrame(0, 0);
                    _connectedProgress.InsertKeyFrame(1, 1, compositor.CreateLinearEasingFunction());
                }

                _connectedProgress.Duration = _connected.Duration;
                _properties.StartAnimation("Progress", _connectedProgress);
            }
            else
            {
                _properties.StartAnimation("Progress", _progress);
            }

            batch.End();
        }

        internal void StartHeldTransition(NavigationPage page)
        {
            // A chat page calls it whenever it shows a chat, during a connected transition's hold too, which only that transition ends.
            if (_held && _connected == null && page == _content)
            {
                _held = false;
                _holdTimer.Stop();

                StartProgress(_properties.Compositor);
            }
        }

        internal void StartConnectedTransition(ConnectedTransition transition)
        {
            if (_held && _connected == transition)
            {
                _held = false;
                _holdTimer.Stop();

                StartProgress(_properties.Compositor);
            }
        }

        private void OnHoldTimerTick(object sender, object e)
        {
            _holdTimer.Stop();

            if (_held)
            {
                CompleteTransition();
            }
        }

        private static void DisposeSnapshot(SpriteVisual snapshot)
        {
            if (snapshot == null)
            {
                return;
            }

            if (snapshot.Brush is CompositionSurfaceBrush brush)
            {
                if (brush.Surface is CompositionVisualSurface surface)
                {
                    surface.Dispose();
                }

                brush.Dispose();
            }

            snapshot.Dispose();
        }

        private static Visual Prepare(NavigationPage page)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(page, true);
            return ElementComposition.GetElementVisual(page);
        }

        private static void Rest(NavigationPage page)
        {
            var visual = ElementComposition.GetElementVisual(page);
            visual.StopAnimation("Opacity");
            visual.StopAnimation("Translation");
            visual.Opacity = 1;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);

            Canvas.SetZIndex(page, 0);
        }

        /// <summary>
        /// Ends the running transition, if any: the incoming page comes to rest, and the outgoing one
        /// is released.
        /// </summary>
        private void CompleteTransition()
        {
            var snapshot = _snapshot;
            if (snapshot != null)
            {
                _snapshot = null;
                _animated = false;
                _version++;

                if (_held)
                {
                    _held = false;
                    _holdTimer.Stop();
                }

                _properties.StopAnimation("Progress");
                _properties.InsertScalar("Progress", 1);

                if (_content != null)
                {
                    Rest(_content);
                }

                Canvas.SetZIndex(_snapshotHost, 0);
                ElementCompositionPreview.SetElementChildVisual(_snapshotHost, null);
                DisposeSnapshot(snapshot);
            }

            var leaving = _leaving;
            if (leaving == null)
            {
                return;
            }

            var animated = _animated;
            var connected = _connected;

            _leaving = null;
            _connected = null;
            _releasePending = false;
            _animated = false;
            _version++;

            if (_held)
            {
                _held = false;
                _holdTimer.Stop();
            }

            if (animated)
            {
                _properties.StopAnimation("Progress");
                _properties.InsertScalar("Progress", 1);

                connected?.Complete();

                if (_content != null)
                {
                    Rest(_content);
                }

                Rest(leaving);
            }

            Release(leaving, true);
        }

        private void Release(NavigationPage page, bool navigation)
        {
            var park = page.Retention == PageRetention.Resident && _cache.ContainsKey(page.GetType());

            // Raised while the page is still in the tree: releasing is what deactivates it, and a
            // page tears its list down where it can still lay it out. A parked page is deactivated
            // as one reused in place is, since it waits for the next navigation to it.
            Released?.Invoke(this, new NavigationPageReleasedEventArgs(page, navigation && !park));

            page.IsLeaving = false;
            page.IsHitTestVisible = true;

            if (park)
            {
                page.RaiseParked();
                page.Visibility = Visibility.Collapsed;
            }
            else
            {
                Children.Remove(page);
                page.Frame = null;
            }

            // It may have outlived the cache size while it was the content.
            TrimCache();
        }

        private void MoveFocus(NavigationPage previous, NavigationPage page)
        {
            // Null until the frame is in the live tree, and then nothing in it can have focus.
            var xamlRoot = XamlRoot;
            if (xamlRoot == null || FocusManagerEx.TryGetFocusedElement(xamlRoot) is not DependencyObject focused || !IsWithin(focused, previous))
            {
                return;
            }

            _focusFrom = previous;

            // A resident page is shown again rather than added, and is not loaded again.
            if (page.IsLoaded)
            {
                FocusFirst(page);
            }
            else
            {
                page.Loaded += OnIncomingLoaded;
            }
        }

        private void OnIncomingLoaded(object sender, RoutedEventArgs e)
        {
            var page = sender as NavigationPage;
            page.Loaded -= OnIncomingLoaded;

            if (page == _content)
            {
                FocusFirst(page);
            }
        }

        private void FocusFirst(NavigationPage page)
        {
            var from = _focusFrom;
            _focusFrom = null;

            var xamlRoot = XamlRoot;
            if (xamlRoot == null)
            {
                return;
            }

            // Whatever the page focused itself wins: only focus left behind in the page that went is moved.
            if (FocusManagerEx.TryGetFocusedElement(xamlRoot) is DependencyObject focused && !IsWithin(focused, from))
            {
                return;
            }

            if (FocusManager.FindFirstFocusableElement(page) is Control control)
            {
                control.Focus(FocusState.Programmatic);
            }
        }

        private static bool IsWithin(DependencyObject element, DependencyObject ancestor)
        {
            while (element != null)
            {
                if (element == ancestor)
                {
                    return true;
                }

                element = VisualTreeHelper.GetParent(element);
            }

            return false;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = 0;
            double height = 0;

            var children = Children;

            for (int i = 0; i < children.Count; i++)
            {
                var child = children[i];
                child.Measure(availableSize);

                width = Math.Max(width, child.DesiredSize.Width);
                height = Math.Max(height, child.DesiredSize.Height);
            }

            return new Size((float)width, (float)height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var children = Children;
            var bounds = new Rect(0, 0, (float)finalSize.Width, (float)finalSize.Height);

            for (int i = 0; i < children.Count; i++)
            {
                children[i].Arrange(bounds);
            }

            return finalSize;
        }

        private sealed class Completion
        {
            private readonly NavigationFrame _frame;
            private readonly int _version;

            public Completion(NavigationFrame frame, int version)
            {
                _frame = frame;
                _version = version;
            }

            public void OnCompleted(object sender, CompositionBatchCompletedEventArgs args)
            {
                ((CompositionScopedBatch)sender).Completed -= OnCompleted;

                // A navigation that started meanwhile has completed this one already.
                if (_frame._version == _version)
                {
                    _frame.CompleteTransition();
                }
            }
        }
    }
}
