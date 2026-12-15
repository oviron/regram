//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Numerics;
using Telegram.Common;
using Telegram.Controls.Media;
using Telegram.Controls.Messages;
using Telegram.Controls.Messages.Content;
using Telegram.Converters;
using Telegram.Native.Controls;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Td;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.News;
using Windows.Devices.Input;
using Windows.System;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace Telegram.Controls.Cells
{
    public sealed partial class NewsMessageCell : ControlEx
    {
        private NewsViewModel _viewModel;
        private NewsFeedEntry _entry;
        private NewsLayout _layout;

        private NewsFeedEntry _rendered;
        private NewsLayout _renderedLayout;

        // The message the expanded parts show, null while they show nothing.
        private MessageViewModel _message;

        // Set while a layout switch is captured, with the layout it found.
        private bool _captured;
        private NewsLayout _capturedLayout;

        // What a layout switch left on the container: its motion, and the height it grows or
        // shrinks through.
        private bool _animated;
        private bool _resized;

        // Translation exists on the visual only once enabled; until then it can be neither stopped
        // nor written.
        private bool _translationEnabled;

        // The list's container, which draws the card: the switch moves it, not this, so the card
        // and its content travel together.
        private SelectorItem _host;

        // The compact row's pictures. The first two are in the template, the third is made for the
        // first album that needs it.
        private readonly ThumbnailTile[] _tiles = new ThumbnailTile[3];
        private int _tileCount = -1;

        private const double ThumbnailDecodeSize = 96;

        public NewsMessageCell()
        {
            DefaultStyleKey = typeof(NewsMessageCell);
        }

        #region InitializeComponent

        private NewsMessagePanel Panel;
        private ProfilePicture Photo;
        private TextBlock TitleLabel;
        private TextBlock DateLabel;
        private SettingsButton AdLabel;
        private FormattedTextBlock BriefText;
        private NewsThumbnailPanel ThumbnailPanel;
        private bool _templateApplied;

        // Expanded only, built on the first expanded render: compact rows never pay for them.
        private MessageTextBlock Message;
        private NewsShowMoreButton More;
        private ScrollViewer Media;
        private NewsGalleryPanel Gallery;

        private const int TextMaxLines = 10;

        // The expanded text in full, and the width it was last cut at: the cut moves with the width.
        private StyledText _text;
        private double _textWidth;
        private bool _textApplied;
        private bool _textTrimmed;

        // Set while a vertical turn of the wheel passes over the gallery to the feed.
        private bool _wheelPassing;

        protected override void OnApplyTemplate()
        {
            Panel = GetTemplateChild(nameof(Panel)) as NewsMessagePanel;
            Photo = GetTemplateChild(nameof(Photo)) as ProfilePicture;
            TitleLabel = GetTemplateChild(nameof(TitleLabel)) as TextBlock;
            DateLabel = GetTemplateChild(nameof(DateLabel)) as TextBlock;
            BriefText = GetTemplateChild(nameof(BriefText)) as FormattedTextBlock;
            ThumbnailPanel = GetTemplateChild(nameof(ThumbnailPanel)) as NewsThumbnailPanel;

            _tiles[0] = new ThumbnailTile(this, GetTemplateChild("Thumbnail0") as Border, GetTemplateChild("Duration0") as Border);
            _tiles[1] = new ThumbnailTile(this, GetTemplateChild("Thumbnail1") as Border, GetTemplateChild("Duration1") as Border);

            Panel.Photo = Photo;
            Panel.Title = TitleLabel;
            Panel.Date = DateLabel;
            Panel.Brief = BriefText;
            Panel.Thumbnail = ThumbnailPanel;

            _templateApplied = true;

            if (_entry != null)
            {
                UpdateContent();
            }
        }

        #endregion

        protected override void OnLoaded()
        {
            if (AdLabel != null)
            {
                AdLabel.Click -= AdLabel_Click;
                AdLabel.Click += AdLabel_Click;
            }

            if (Message != null)
            {
                Message.TextEntityClick -= Message_TextEntityClick;
                Message.TextEntityClick += Message_TextEntityClick;

                More.Click -= More_Click;
                More.Click += More_Click;

                Panel.TextWidthChanged -= Panel_TextWidthChanged;
                Panel.TextWidthChanged += Panel_TextWidthChanged;

                SubscribeGallery();

                if (_message != null)
                {
                    AttachSelection();
                }

                // A row is measured before it is loaded: the width that came then went unheard.
                UpdateText(Panel.TextWidth);
            }
        }

        protected override void OnUnloaded()
        {
            if (AdLabel != null)
            {
                AdLabel.Click -= AdLabel_Click;
            }

            if (Message != null)
            {
                Message.TextEntityClick -= Message_TextEntityClick;
                More.Click -= More_Click;
                Panel.TextWidthChanged -= Panel_TextWidthChanged;

                UnsubscribeGallery();
                DetachSelection();
            }
        }

        #region Selection

        private TextSelectionManager _selection;
        private bool _selectable;

        // Set between a drag that selected text and the click its release makes of it.
        private bool _selected;

        private PointerEventHandler _panelPressed;

        public bool HasSelection => _selection != null && _selection.HasSelection;

        public void CopySelection()
        {
            _selection?.CopySelectionToClipboard();
        }

        /// <summary>
        /// Takes the click on a row whose text is selected: the one that ends the selecting drag,
        /// or a later one, which only clears the selection.
        /// </summary>
        public bool HandleClick()
        {
            if (!HasSelection)
            {
                return false;
            }

            if (_selected)
            {
                _selected = false;
            }
            else
            {
                _selection.ClearSelection();
            }

            return true;
        }

        // Only the expanded text is selectable.
        private void AttachSelection()
        {
            if (_selectable)
            {
                return;
            }

            _selectable = true;

            // Before the manager's own handler, which lets go of the selection this one asks about.
            Panel.AddHandler(PointerPressedEvent, _panelPressed ??= new PointerEventHandler(Panel_PointerPressed), true);

            if (_selection == null)
            {
                _selection = new TextSelectionManager(this, Panel);
            }
            else
            {
                _selection.Attach(Panel);
            }

            _selection.SelectionChanged += OnSelectionChanged;
        }

        private void DetachSelection()
        {
            if (!_selectable)
            {
                return;
            }

            _selectable = false;
            _selected = false;

            Panel.RemoveHandler(PointerPressedEvent, _panelPressed);

            _selection.SelectionChanged -= OnSelectionChanged;
            _selection.Detach();
        }

        private void OnSelectionChanged(object sender, EventArgs e)
        {
            _selected = _selection.HasSelection;

            // The cell takes no focus, and the keys that copy go to what has it.
            if (_selected)
            {
                this.GetParent<SelectorItem>()?.Focus(FocusState.Pointer);
            }
        }

        // The row opens its post on any press it is left unhandled. Links and spoilers act when
        // tapped, which still comes, and a press that clears a selection does no more than that.
        private void Panel_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !e.GetCurrentPoint(Panel).Properties.IsLeftButtonPressed)
            {
                return;
            }

            _selected = false;

            if (HasSelection || IsClickable(e))
            {
                e.Handled = true;
            }
        }

        private bool IsClickable(PointerRoutedEventArgs e)
        {
            var node = e.OriginalSource as DependencyObject;

            while (node != null && node != Panel)
            {
                if (node is DirectTextBlock direct)
                {
                    return direct.IsClickableAt(e.GetCurrentPoint(direct).Position);
                }
                else if (node is FormattedTextBlock formatted)
                {
                    return formatted.IsClickableAt(e.GetCurrentPoint(formatted).Position);
                }

                node = VisualTreeHelper.GetParent(node);
            }

            return false;
        }

        #endregion

        private void SubscribeGallery()
        {
            UnsubscribeGallery();

            Gallery.PointerWheelChanged += Gallery_PointerWheelChanged;
            Gallery.SizeChanged += Gallery_SizeChanged;
            Media.SizeChanged += Gallery_SizeChanged;

            // Handled or not: it has to run after the scroll viewer had its turn.
            Panel.AddHandler(PointerWheelChangedEvent, _panelWheelChanged ??= new PointerEventHandler(Panel_PointerWheelChanged), true);

            // The first layout, and the sizes it gave, came before this row was loaded.
            UpdateGalleryScroll();
        }

        private void UnsubscribeGallery()
        {
            Gallery.PointerWheelChanged -= Gallery_PointerWheelChanged;
            Gallery.SizeChanged -= Gallery_SizeChanged;
            Media.SizeChanged -= Gallery_SizeChanged;

            if (_panelWheelChanged != null)
            {
                Panel.RemoveHandler(PointerWheelChangedEvent, _panelWheelChanged);
            }
        }

        private PointerEventHandler _panelWheelChanged;

        // A scroll viewer takes every turn of the wheel while its content can scroll either way,
        // and a sideways one turns a vertical turn sideways. It asks only as the turn reaches it,
        // after the gallery inside it: disabled for that moment, it lets the turn on to the feed.
        // A sideways wheel, or Shift, still scrolls the pictures.
        private void Gallery_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            if (Media.HorizontalScrollMode != ScrollMode.Enabled || (e.KeyModifiers & VirtualKeyModifiers.Shift) != 0)
            {
                return;
            }

            var point = e.GetCurrentPoint(Gallery);
            if (point.Properties.IsHorizontalMouseWheel)
            {
                return;
            }

            _wheelPassing = true;
            Media.HorizontalScrollMode = ScrollMode.Disabled;
        }

        private void Panel_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            if (_wheelPassing)
            {
                _wheelPassing = false;
                Media.HorizontalScrollMode = ScrollMode.Enabled;
            }
        }

        private void Gallery_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateGalleryScroll();
        }

        // Pictures that fit don't scroll, a single one never does.
        private void UpdateGalleryScroll()
        {
            var scrolls = Gallery.Count > 1 && Gallery.ActualSize.X > Media.ActualSize.X + 0.5f;

            Media.HorizontalScrollMode = scrolls
                ? ScrollMode.Enabled
                : ScrollMode.Disabled;

            Media.HorizontalScrollBarVisibility = scrolls
                ? ScrollBarVisibility.Auto
                : ScrollBarVisibility.Hidden;
        }

        // The search the row is a result of, marked in its text.
        private string Query => _viewModel != null && _viewModel.IsSearching
            ? _viewModel.Search.Query
            : null;

        public void UpdateEntry(NewsViewModel viewModel, NewsFeedEntry entry, NewsLayout layout)
        {
            _viewModel = viewModel;
            _entry = entry;
            _layout = layout;

            if (_templateApplied && (_rendered != entry || _renderedLayout != layout))
            {
                UpdateContent();
            }
        }

        /// <summary>
        /// Whether the row shows a layout other than this one.
        /// </summary>
        public bool IsStale(NewsLayout layout)
        {
            return _rendered != null && _renderedLayout != layout;
        }

        /// <summary>
        /// Lets the pictures go, for a container leaving the list.
        /// </summary>
        public void Recycle()
        {
            if (_templateApplied)
            {
                StopLayoutAnimation();
                RecycleExpanded(false);

                foreach (var tile in _tiles)
                {
                    tile?.Recycle();
                }
            }

            _rendered = null;
        }

        /// <summary>
        /// Whether the row shows its post in full: neither the compact preview, nor cut at Show more.
        /// </summary>
        public bool IsWhole => _rendered != null && _renderedLayout == NewsLayout.Expanded && (_text == null || !_textTrimmed);

        // Whether a picture that finished downloading is still one the row shows.
        private bool IsCompact => _entry != null && _layout == NewsLayout.Compact;

        /// <summary>
        /// Remembers where the row's parts are, before the layout is switched.
        /// </summary>
        public void CaptureLayout()
        {
            if (!_templateApplied || _rendered == null)
            {
                return;
            }

            _captured = true;
            _capturedLayout = _renderedLayout;

            Panel.CaptureLayout();
        }

        /// <summary>
        /// Called once the new layout is arranged. The card moves <paramref name="shift"/> to its
        /// place and goes from <paramref name="height"/> to its own, and the parts of a captured row
        /// turn into the new layout's. The container's padding may change: it has to be laid out again
        /// before it is seen.
        /// </summary>
        public void AnimateLayout(SelectorItem host, double shift, double height)
        {
            if (!_templateApplied || _rendered == null)
            {
                return;
            }

            if (_host != host)
            {
                _host = host;
                _translationEnabled = false;
            }

            if (!_translationEnabled)
            {
                ElementCompositionPreview.SetIsTranslationEnabled(host, true);
                _translationEnabled = true;
            }

            _animated = true;

            var visual = ElementComposition.GetElementVisual(host);

            var translation = visual.Compositor.CreateVector3KeyFrameAnimation();
            translation.InsertKeyFrame(0, new Vector3(0, (float)shift, 0));
            translation.InsertKeyFrame(1, Vector3.Zero);
            translation.Duration = Constants.SoftAnimation;

            visual.StartAnimation("Translation", translation);

            AnimateHeight(visual, height);

            if (_captured)
            {
                _captured = false;

                if (_renderedLayout != _capturedLayout)
                {
                    Panel.AnimateLayout();
                }
                else
                {
                    Panel.ReleaseLayout();
                }
            }
        }

        // The card is cropped to its height on the way, so that the rows stay one after the other as
        // they move. One that shrinks is drawn at its old height meanwhile: the padding makes it that
        // tall, and the margin takes as much back, so that it takes no more room in the list.
        private void AnimateHeight(Visual visual, double height)
        {
            var size = _host.ActualSize;
            var rest = height - size.Y;

            if (Math.Abs(rest) < 0.5)
            {
                return;
            }

            _resized = true;

            var compositor = visual.Compositor;

            var geometry = compositor.CreateRoundedRectangleGeometry();
            geometry.CornerRadius = new Vector2((float)_host.CornerRadius.TopLeft);
            geometry.Size = size;

            var animation = compositor.CreateVector2KeyFrameAnimation();
            animation.InsertKeyFrame(0, new Vector2(size.X, (float)height));
            animation.InsertKeyFrame(1, size);
            animation.Duration = Constants.SoftAnimation;

            geometry.StartAnimation("Size", animation);
            visual.Clip = compositor.CreateGeometricClip(geometry);

            if (rest > 0)
            {
                var padding = _host.Padding;
                var margin = _host.Margin;

                _host.Padding = new Thickness(padding.Left, padding.Top, padding.Right, padding.Bottom + rest);
                _host.Margin = new Thickness(margin.Left, margin.Top, margin.Right, margin.Bottom - rest);
            }
        }

        private void EndLeaving()
        {
            // The full text and the media stay set while they leave, and are released once gone.
            Panel.EndLeaving(out UIElement text, out UIElement media);

            if (_layout != NewsLayout.Compact)
            {
                return;
            }

            if (text != null && text == Message)
            {
                Message.Clear();
            }

            if (media != null && media == Media)
            {
                ClearMedia();
            }
        }

        /// <summary>
        /// Puts the row where the new layout has it, and lets go of what is left of the old one.
        /// </summary>
        public void StopLayoutAnimation()
        {
            if (!_templateApplied)
            {
                return;
            }

            _captured = false;

            EndLeaving();
            Panel.StopLayoutAnimation();

            if (!_animated)
            {
                return;
            }

            _animated = false;

            var visual = ElementComposition.GetElementVisual(_host);
            visual.StopAnimation("Translation");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);

            if (_resized)
            {
                _resized = false;

                visual.Clip = null;

                _host.ClearValue(PaddingProperty);
                _host.ClearValue(MarginProperty);
            }
        }

        private void UpdateContent()
        {
            var entryChanged = _rendered != _entry;
            if (entryChanged)
            {
                // A container reused mid-switch would carry the last row's motion.
                StopLayoutAnimation();
            }

            _rendered = _entry;
            _renderedLayout = _layout;

            var clientService = _viewModel.ClientService;
            var message = _entry.Message;
            var sponsored = _entry.Sponsored;
            var chat = sponsored == null ? clientService.GetChat(message.ChatId) : null;
            var expanded = _layout == NewsLayout.Expanded;

            Panel.Layout = _layout;

            if (entryChanged && sponsored != null)
            {
                Photo.Source = GetSponsorPhoto(clientService, sponsored);
                TitleLabel.Text = sponsored.Title;
            }
            else if (entryChanged && chat != null)
            {
                Photo.Source = ProfilePictureSource.Chat(clientService, chat);
                TitleLabel.Text = clientService.GetTitle(chat);
            }

            if (expanded)
            {
                if (sponsored != null)
                {
                    TitleLabel.Foreground = clientService.GetAccentBrush(sponsored.AccentColorId, ActualTheme);
                }
                else if (chat != null)
                {
                    TitleLabel.Foreground = clientService.GetAccentBrush(chat, ActualTheme);
                }

                UpdateDateLabel();

                if (_captured && BriefText.Visibility == Visibility.Visible)
                {
                    Panel.BeginLeaving(BriefText);
                }
                else
                {
                    BriefText.Visibility = Visibility.Collapsed;
                }

                if (_captured && ThumbnailPanel.Visibility == Visibility.Visible)
                {
                    Panel.BeginLeaving(ThumbnailPanel);
                }
                else
                {
                    ThumbnailPanel.Visibility = Visibility.Collapsed;
                }

                // The pictures stay up while they leave; only their downloads stop mattering.
                foreach (var tile in _tiles)
                {
                    tile?.CancelUpdates();
                }

                UpdateExpanded(clientService);
            }
            else
            {
                TitleLabel.ClearValue(TextBlock.ForegroundProperty);
                UpdateDateLabel();

                RecycleExpanded(_captured);
                UpdateCompact(clientService);
            }
        }

        /// <summary>
        /// Refreshes the views beside the date, which only the expanded layout shows.
        /// </summary>
        public void UpdateInteractionInfo()
        {
            if (_templateApplied && _rendered != null && _renderedLayout == NewsLayout.Expanded)
            {
                UpdateDateLabel();
            }
        }

        private static ProfilePictureSource GetSponsorPhoto(IClientService clientService, SponsoredMessage sponsored)
        {
            var small = sponsored.Sponsor.Photo?.GetSmall();
            if (small != null)
            {
                return new ProfilePictureSourcePhoto(clientService, small.Photo.Id, small.Photo, sponsored.Sponsor.Photo.Minithumbnail);
            }

            return ProfilePictureSourceText.GetNameForChat(sponsored.Title, sponsored.AccentColorId);
        }

        /// <summary>
        /// Raised by the ad's label, the sender, whose dots promise its menu.
        /// </summary>
        public event EventHandler<NewsFeedEntry> AdLabelClick;

        private void AdLabel_Click(object sender, RoutedEventArgs e)
        {
            AdLabelClick?.Invoke(AdLabel, _entry);
        }

        private void UpdateAdLabel(SponsoredMessage sponsored)
        {
            if (AdLabel == null)
            {
                AdLabel = GetTemplateChild(nameof(AdLabel)) as SettingsButton;
                AdLabel.Click += AdLabel_Click;

                Panel.Ad = AdLabel;
            }

            var text = sponsored.IsRecommended
                ? Strings.SponsoredMessage2Recommended
                : Strings.SponsoredMessage2;

            AdLabel.Glyph = text + "\u00A0" + Icons.MoreHorizontalFilled14;
            AdLabel.Visibility = Visibility.Visible;
            DateLabel.Visibility = Visibility.Collapsed;

            AutomationProperties.SetName(AdLabel, text);
        }

        private void UpdateDateLabel()
        {
            if (_rendered.Sponsored is SponsoredMessage sponsored)
            {
                UpdateAdLabel(sponsored);
                return;
            }

            // Only a row that has shown an ad has one to hide.
            if (AdLabel != null)
            {
                AdLabel.Visibility = Visibility.Collapsed;
                DateLabel.Visibility = Visibility.Visible;
            }

            var message = _rendered.Message;
            var date = Formatter.ShortRelativeDate(message.Date);

            // The footer's views mark.
            if (_renderedLayout == NewsLayout.Expanded && message.InteractionInfo?.ViewCount > 0)
            {
                DateLabel.Text = "\uEA03\u00A0" + Formatter.ShortNumber(message.InteractionInfo.ViewCount) + "\u2003" + date;
            }
            else
            {
                DateLabel.Text = date;
            }
        }

        private void UpdateCompact(IClientService clientService)
        {
            var messages = _entry.Messages;

            var count = 0;
            var photos = 0;
            var videos = 0;
            var mediaOnly = messages.Count > 1;

            MessageContent first = null;

            for (int i = 0; i < messages.Count; i++)
            {
                var message = messages[i];
                var content = message.Content;
                if (content is MessagePhoto)
                {
                    photos++;
                }
                else if (content is MessageVideo)
                {
                    videos++;
                }
                else
                {
                    mediaOnly = false;
                }

                if (count < _tiles.Length)
                {
                    var thumbnail = GetThumbnail(content, out Minithumbnail minithumbnail);
                    if (thumbnail != null)
                    {
                        var duration = content is MessageVideo video
                            ? video.Video.GetDuration()
                            : null;

                        GetTile(count).Update(clientService, thumbnail, minithumbnail, HashCode.Combine(message.ChatId, message.Id), duration);
                        first ??= content;
                        count++;
                    }
                }
            }

            for (int i = count; i < _tiles.Length; i++)
            {
                _tiles[i]?.Hide();
            }

            UpdateTileShapes(count);
            ThumbnailPanel.Visibility = count > 0
                ? Visibility.Visible
                : Visibility.Collapsed;

            // An album of pictures is counted, as the chat list does; any other album reads as the
            // message its text is on. Without a thumbnail beside it, the text carries the media's
            // emoji instead, which the album's wording gives when it has no picture to show.
            var brief = mediaOnly
                ? new MessageAlbumLastMessage(photos, videos, first, _entry.Message.Content.GetCaption())
                : _entry.Message.Content;

            BriefText.SetText(clientService, ChatCell.UpdateBriefLabel(brief, false, count == 0, out _));
            BriefText.SetQuery(Query ?? string.Empty);
            BriefText.Visibility = Visibility.Visible;
        }

        private ThumbnailTile GetTile(int index)
        {
            if (_tiles[index] == null)
            {
                var root = new Border
                {
                    Background = new ImageBrush
                    {
                        Stretch = Stretch.UniformToFill
                    }
                };

                ThumbnailPanel.Children.Add(root);
                _tiles[index] = new ThumbnailTile(this, root, null);
            }

            return _tiles[index];
        }

        // A single picture and a pair are rounded all round and labelled with their durations; a
        // mosaic is rounded at its outer corners only and labels none.
        private void UpdateTileShapes(int count)
        {
            if (count == _tileCount)
            {
                return;
            }

            _tileCount = count;
            ThumbnailPanel.Count = Math.Max(1, count);

            var mosaic = count >= 3;

            _tiles[0].SetShape(mosaic ? new CornerRadius(4, 0, 0, 4) : new CornerRadius(4), !mosaic);
            _tiles[1].SetShape(mosaic ? new CornerRadius(0, 4, 0, 0) : new CornerRadius(4), !mosaic);
            _tiles[2]?.SetShape(new CornerRadius(0, 0, 4, 0), false);
        }

        private void UpdateExpanded(IClientService clientService)
        {
            var message = _viewModel.GetMessage(_entry);
            if (message == _message)
            {
                return;
            }

            _message = message;

            EnsureExpanded();

            if (HasSelection)
            {
                _selection.ClearSelection();
            }

            if (IsLoaded)
            {
                AttachSelection();
            }

            var pictures = UpdateGallery(message);

            // A post with no text of its own reads as what it is, its file or its poll; one of
            // pictures alone needs no words. A rich post's text is its blocks, flattened.
            var text = message.Content is MessageRichMessage rich
                ? TextStyleRun.GetText(rich.Message)
                : message.Text;

            if ((text == null || text == StyledText.Empty || text.Text.Length == 0) && pictures == 0)
            {
                text = TextStyleRun.GetText(ChatCell.UpdateBriefLabel(_entry.Message.Content, false, true, out _));
            }

            if (text != null && text.Text.Length > 0)
            {
                _text = text;
                _textWidth = 0;
                _textApplied = false;

                UpdateText(Panel.TextWidth);
                Message.Visibility = Visibility.Visible;
            }
            else
            {
                _text = null;

                Message.Clear();
                Message.Visibility = Visibility.Collapsed;
                More.Visibility = Visibility.Collapsed;
            }
        }

        private void Panel_TextWidthChanged(object sender, EventArgs e)
        {
            UpdateText(Panel.TextWidth);
        }

        // Without a width to cut at yet the text goes in whole, and is cut once measure gives one.
        private void UpdateText(double width)
        {
            if (_text == null || _message == null || (_textApplied && width == _textWidth))
            {
                return;
            }

            _textWidth = width;

            var trimmed = width <= 0 || _entry.IsShownWhole
                ? null
                : MessageTextBlock.Trim(_text, width, TextMaxLines, false);

            if (trimmed != null)
            {
                Message.SetText(_message.ClientService, trimmed);
            }
            else if (!_textApplied || _textTrimmed)
            {
                Message.SetText(_message.ClientService, _text);
            }
            else
            {
                return;
            }

            _textApplied = true;
            _textTrimmed = trimmed != null;

            Message.SetQuery(Query);
            More.Visibility = _textTrimmed
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        /// <summary>
        /// Raised by Show more, for the list to reveal the rest with the rows around it.
        /// </summary>
        public event EventHandler<NewsFeedEntry> MoreClick;

        private void More_Click(object sender, RoutedEventArgs e)
        {
            MoreClick?.Invoke(this, _entry);
        }

        /// <summary>
        /// Whether a point of the given element is on the expanded text.
        /// </summary>
        public bool IsTextAt(UIElement relativeTo, Point point)
        {
            if (_text == null || Message == null)
            {
                return false;
            }

            var origin = Message.TransformToPoint(relativeTo);
            var size = Message.ActualSize;

            return point.X >= origin.X && point.X < origin.X + size.X
                && point.Y >= origin.Y && point.Y < origin.Y + size.Y;
        }

        /// <summary>
        /// Reveals the rest of a cut post, which is what a click on its text does first.
        /// Returns false when there is nothing more to show.
        /// </summary>
        public bool ShowMore()
        {
            if (!_textTrimmed || _entry == null || _entry.IsShownWhole || _renderedLayout != NewsLayout.Expanded)
            {
                return false;
            }

            var cutHeight = Message.ActualSize.Y;
            var moreHeight = More.ActualSize.Y;

            _entry.IsShownWhole = true;
            _textWidth = 0;

            UpdateText(Panel.TextWidth);

            // The row is placed at its new height at once; what is in it unrolls into that.
            Panel.UpdateLayout();
            Panel.AnimateReveal(cutHeight, moreHeight);

            return true;
        }

        // Every picture of the post, in order: an album's, or the one message's. Returns how many.
        private int UpdateGallery(MessageViewModel message)
        {
            var count = 0;

            if (message.Content is MessageAlbum album)
            {
                for (int i = 0; i < album.Messages.Count; i++)
                {
                    count = AddPicture(album.Messages[i], count);
                }
            }
            else
            {
                count = AddPicture(message, count);
            }

            for (int i = count; i < Gallery.Children.Count; i++)
            {
                if (Gallery.Children[i] is NewsGalleryItem item && item.Visibility == Visibility.Visible)
                {
                    item.Recycle();
                    item.Visibility = Visibility.Collapsed;
                }
            }

            Gallery.Count = count;

            // The pictures' shapes are only known once they are set.
            Gallery.InvalidateMeasure();
            Media.ChangeView(0, null, null, true);

            Media.Visibility = count > 0
                ? Visibility.Visible
                : Visibility.Collapsed;

            return count;
        }

        private int AddPicture(MessageViewModel message, int index)
        {
            if (!NewsGalleryItem.HasPicture(message.Content))
            {
                return index;
            }

            NewsGalleryItem item;

            if (index < Gallery.Children.Count)
            {
                item = Gallery.Children[index] as NewsGalleryItem;
                item.Visibility = Visibility.Visible;
            }
            else
            {
                item = new NewsGalleryItem();
                Gallery.Children.Add(item);
            }

            item.UpdateMessage(message);
            return index + 1;
        }

        private void EnsureExpanded()
        {
            if (Message != null)
            {
                return;
            }

            Message = new MessageTextBlock();
            Gallery = new NewsGalleryPanel();

            // Sideways only, and only once the pictures overflow the column.
            Media = new ScrollViewer
            {
                Content = Gallery,
                HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                ZoomMode = ZoomMode.Disabled,
                IsTabStop = false,
                Visibility = Visibility.Collapsed
            };

            More = new NewsShowMoreButton
            {
                Content = Strings.ShowMore,
                Visibility = Visibility.Collapsed
            };

            Panel.Children.Add(Message);
            Panel.Children.Add(More);
            Panel.Children.Add(Media);

            Panel.Text = Message;
            Panel.More = More;
            Panel.Media = Media;
            Panel.Gallery = Gallery;

            if (IsLoaded)
            {
                Message.TextEntityClick += Message_TextEntityClick;
                More.Click += More_Click;
                Panel.TextWidthChanged += Panel_TextWidthChanged;

                SubscribeGallery();
            }
        }

        // A switch being captured keeps the full text on screen to leave with the old layout.
        private void RecycleExpanded(bool switching)
        {
            _message = null;
            _text = null;
            _textApplied = false;
            _textTrimmed = false;

            if (Message == null)
            {
                return;
            }

            DetachSelection();

            More.Visibility = Visibility.Collapsed;

            if (switching && Message.Visibility == Visibility.Visible)
            {
                Panel.BeginLeaving(Message);
            }

            // BeginLeaving hides what has nowhere to leave from.
            if (Panel.LeavingText != Message)
            {
                Message.Clear();
                Message.Visibility = Visibility.Collapsed;
            }

            if (switching && Media.Visibility == Visibility.Visible)
            {
                Panel.BeginLeaving(Media);
            }

            if (Panel.LeavingMedia != Media)
            {
                ClearMedia();
                Media.Visibility = Visibility.Collapsed;
            }
        }

        private void ClearMedia()
        {
            for (int i = 0; i < Gallery.Children.Count; i++)
            {
                if (Gallery.Children[i] is NewsGalleryItem item)
                {
                    item.Recycle();
                }
            }
        }

        private void Message_TextEntityClick(object sender, TextEntityClickEventArgs e)
        {
            if (_message == null || _entry?.Delegate == null)
            {
                return;
            }

            // A click anywhere on an ad opens it.
            if (_entry.IsSponsored)
            {
                _viewModel.OpenAd(_entry);
                return;
            }

            if (e.Type is TextEntityTypeUrl or TextEntityTypeTextUrl)
            {
                var url = e.Type is TextEntityTypeTextUrl textUrl ? textUrl.Url : e.Text as string;
                var inApp = Uri.TryCreate(url, UriKind.Absolute, out Uri uri) && MessageHelper.IsTelegramUrl(uri);

                _entry.Delegate.BeginTimed(_message, new NewsfeedActionOpenLink(inApp), url);
            }

            MessageBubble.TextEntityClick(_message, e);
        }

        private static Thumbnail GetThumbnail(MessageContent content, out Minithumbnail minithumbnail)
        {
            minithumbnail = null;

            if (content is MessagePhoto { HasSpoiler: true } or MessageVideo { HasSpoiler: true } or MessageAnimation { HasSpoiler: true })
            {
                return null;
            }

            // Animation and sticker thumbnails can be MPEG4, GIF, TGS or WebM, which don't decode
            // into a bitmap.
            var thumbnail = content is MessagePhoto photo
                ? photo.Photo.GetThumbnail()
                : content.GetThumbnail();

            if (thumbnail?.Format is ThumbnailFormatJpeg)
            {
                minithumbnail = content.GetMinithumbnail();
                return thumbnail;
            }

            return null;
        }

        /// <summary>
        /// One of the compact row's pictures: its download, its decode and its duration label.
        /// </summary>
        private sealed class ThumbnailTile
        {
            private readonly NewsMessageCell _owner;
            private readonly Border _root;
            private readonly Border _duration;
            private readonly ThumbnailController _controller;

            private long _token;
            private int _width;
            private int _height;
            private int _hash;

            private bool _hasDuration;
            private bool _labelled = true;

            public ThumbnailTile(NewsMessageCell owner, Border root, Border duration)
            {
                _owner = owner;
                _root = root;
                _duration = duration;

                if (root.Background is ImageBrush brush)
                {
                    _controller = new ThumbnailController(brush);
                }
            }

            public void Update(IClientService clientService, Thumbnail thumbnail, Minithumbnail minithumbnail, int hash, string duration)
            {
                _root.Visibility = Visibility.Visible;

                _hasDuration = duration != null;

                if (_duration?.Child is TextBlock label && duration != null)
                {
                    label.Text = duration;
                }

                UpdateDuration();

                _width = thumbnail.Width;
                _height = thumbnail.Height;
                _hash = hash;

                var file = thumbnail.File;
                if (file.Local.IsDownloadingCompleted)
                {
                    UpdateManager.Unsubscribe(_root, ref _token);
                    Load(file.Local.Path);
                    return;
                }

                // Under the same hash as the full one, so it stays up until that one replaces it.
                if (minithumbnail != null)
                {
                    _controller.Blur(minithumbnail.Data, 3, hash);
                }
                else
                {
                    _controller.Recycle();
                }

                // The element and not this tile: only an element is called back on its own thread.
                UpdateManager.Subscribe(_root, clientService, file, ref _token, UpdateFile, true);

                if (file.Local.CanBeDownloaded && !file.Local.IsDownloadingActive)
                {
                    clientService.DownloadFile(file.Id, 1);
                }
            }

            public void SetShape(CornerRadius radius, bool labelled)
            {
                _root.CornerRadius = radius;
                _labelled = labelled;

                UpdateDuration();
            }

            private void UpdateDuration()
            {
                if (_duration != null)
                {
                    _duration.Visibility = _hasDuration && _labelled
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
            }

            public void Hide()
            {
                Recycle();
                _root.Visibility = Visibility.Collapsed;
            }

            public void CancelUpdates()
            {
                UpdateManager.Unsubscribe(_root, ref _token);
            }

            public void Recycle()
            {
                UpdateManager.Unsubscribe(_root, ref _token);
                _controller.Recycle();
            }

            private void UpdateFile(File file)
            {
                if (_owner.IsCompact && file.Local.IsDownloadingCompleted)
                {
                    Load(file.Local.Path);
                }
            }

            // Decoded keeping its aspect, large enough to fill the tile the brush crops it to.
            private void Load(string path)
            {
                var width = _width;
                var height = _height;

                if (width > 0 && height > 0)
                {
                    var ratio = Math.Max(ThumbnailDecodeSize / width, ThumbnailDecodeSize / height);

                    width = (int)(width * ratio);
                    height = (int)(height * ratio);
                }

                _controller.Bitmap(path, width, height, _hash, _owner.XamlRoot);
            }
        }
    }
}
