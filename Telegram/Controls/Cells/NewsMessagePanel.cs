//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Numerics;
using Telegram.Services.Settings;
using Windows.Foundation;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;

namespace Telegram.Controls.Cells
{
    /// <summary>
    /// Lays out a <see cref="NewsMessageCell"/> in either layout, from the same parts, so that
    /// switching moves each part rather than replacing it.
    ///
    /// Compact: the photo, title and date on one line, with the date right after the title, the
    /// preview text below, and on the right a thumbnail as tall as four lines of text.
    /// Expanded: the photo on the left, the title with the views and date at the right edge, then
    /// the full text and the media below the title.
    /// An ad's label takes the date's place, and follows the title in both.
    /// </summary>
    public partial class NewsMessagePanel : Panel
    {
        private const double CompactPhotoSize = 20;
        private const double ExpandedPhotoSize = 48;
        private const double Spacing = 8;
        private const double ColumnSpacing = 12;

        // Of Segoe UI, as a share of the font size.
        private const double CapHeight = 0.7;

        [Flags]
        private enum Part
        {
            None = 0,
            Photo = 1,
            Title = 2,
            Date = 4,
            Brief = 8,
            Thumbnail = 16,
            Text = 32,
            Media = 64,
            Ad = 128
        }

        // Set by the cell. The expanded parts stay null until the first expanded render.
        public UIElement Photo { get; set; }
        public TextBlock Title { get; set; }
        public TextBlock Date { get; set; }
        public UIElement Ad { get; set; }
        public UIElement Brief { get; set; }
        public NewsThumbnailPanel Thumbnail { get; set; }
        public UIElement Text { get; set; }
        public UIElement More { get; set; }
        public UIElement Media { get; set; }
        public NewsGalleryPanel Gallery { get; set; }

        /// <summary>
        /// The width the expanded text is laid out at, 0 until the first expanded measure.
        /// </summary>
        public double TextWidth { get; private set; }

        /// <summary>
        /// Raised from measure when <see cref="TextWidth"/> changes, before the text is measured at
        /// it: where the text is cut depends on it.
        /// </summary>
        public event EventHandler TextWidthChanged;

        private NewsLayout _layout;
        public NewsLayout Layout
        {
            get => _layout;
            set
            {
                if (_layout != value)
                {
                    _layout = value;
                    InvalidateMeasure();
                }
            }
        }

        private double _headerHeight;
        private double _lineHeight;
        private double _thumbnailSide;
        private double _thumbnailWidth;

        // Where each part was last arranged, and where it was when a layout switch was captured.
        // The texts and the thumbnail/media are pairs: each moves into the other.
        private Rect _photoRect;
        private Rect _titleRect;
        private Rect _dateRect;
        private Rect _briefRect;
        private Rect _textRect;
        private Rect _thumbnailRect;
        private Rect _mediaRect;

        private Rect _photoFrom;
        private Rect _titleFrom;
        private Rect _dateFrom;
        private Rect _textFrom;
        private Rect _mediaFrom;

        private bool _captured;

        // Translation is a property of the visual only once it is enabled on the element: stopping
        // or writing it before that fails to resolve. Enabling is never undone, so neither is this.
        private Part _translationEnabled;

        // What an animation may still own, and so has to be stopped and put back.
        private Part _animated;

        // Clipped to crop a thumbnail or media while one becomes the other.
        private Part _clipped;

        // The photo is always laid out and decoded at the expanded size: ProfilePicture loads a new
        // bitmap for every size it is given, and the photo would blank out on each switch until
        // that one decoded. Compact draws it smaller through its visual's scale instead.
        private float _photoScale = 1;

        /// <summary>
        /// The old layout's text and its thumbnail or media, kept on screen at their old places while
        /// they turn into the new layout's. Set by <see cref="BeginLeaving"/>, cleared by
        /// <see cref="EndLeaving"/>.
        /// </summary>
        public UIElement LeavingText { get; private set; }

        public UIElement LeavingMedia { get; private set; }

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;

            // Measured with the width they had, so they keep their shape while they leave. They take
            // no room in the new layout.
            LeavingText?.Measure(CreateSize(_textFrom.Width, double.PositiveInfinity));
            LeavingMedia?.Measure(CreateSize(_mediaFrom.Width, double.PositiveInfinity));

            return _layout == NewsLayout.Expanded
                ? MeasureExpanded(width)
                : MeasureCompact(width);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (_layout == NewsLayout.Expanded)
            {
                ArrangeExpanded(finalSize.Width);
            }
            else
            {
                ArrangeCompact(finalSize.Width);
            }

            LeavingText?.Arrange(CreateRect(_textFrom.X, _textFrom.Y, _textFrom.Width, LeavingText.DesiredSize.Height));
            LeavingMedia?.Arrange(_mediaFrom);

            return finalSize;
        }

        private Size MeasureCompact(double width)
        {
            // The title is one line of the preview's size, so its height is the line the thumbnail
            // is four of. It is the same at any width, but the width it gets depends on the
            // thumbnail: the last pass's line is used, and the title measured again if it changed.
            if (_lineHeight <= 0)
            {
                Title.Measure(CreateSize(double.PositiveInfinity, double.PositiveInfinity));
                _lineHeight = Title.DesiredSize.Height;
            }

            var thumbnail = IsVisible(Thumbnail);

            Photo.Measure(CreateSize(ExpandedPhotoSize, ExpandedPhotoSize));
            Label.Measure(CreateSize(double.PositiveInfinity, double.PositiveInfinity));

            var headerWidth = MeasureCompactTitle(width, thumbnail);

            if (Math.Abs(Title.DesiredSize.Height - _lineHeight) >= 0.5)
            {
                _lineHeight = Title.DesiredSize.Height;
                headerWidth = MeasureCompactTitle(width, thumbnail);
            }

            _headerHeight = Math.Max(CompactPhotoSize, Math.Max(Title.DesiredSize.Height, Label.DesiredSize.Height));

            Brief.Measure(CreateSize(headerWidth, double.PositiveInfinity));

            var height = _headerHeight + 4 + Brief.DesiredSize.Height;

            if (thumbnail)
            {
                Thumbnail.Measure(CreateSize(_thumbnailWidth, _thumbnailSide));
                height = Math.Max(height, _thumbnailSide);
            }

            return CreateSize(width, height);
        }

        private double MeasureCompactTitle(double width, bool thumbnail)
        {
            _thumbnailSide = Math.Max(CompactPhotoSize, _lineHeight) + 4 + 3 * _lineHeight;
            _thumbnailWidth = thumbnail ? Thumbnail.GetWidth(_thumbnailSide) : 0;

            var headerWidth = Math.Max(0, width - (thumbnail ? _thumbnailWidth + ColumnSpacing : 0));
            Title.Measure(CreateSize(Math.Max(0, headerWidth - CompactPhotoSize - Spacing - Spacing - Label.DesiredSize.Width), double.PositiveInfinity));

            return headerWidth;
        }

        private void ArrangeCompact(double width)
        {
            var thumbnail = IsVisible(Thumbnail);
            var headerWidth = Math.Max(0, width - (thumbnail ? _thumbnailWidth + ColumnSpacing : 0));

            _photoRect = CreateRect(0, (_headerHeight - CompactPhotoSize) / 2, CompactPhotoSize, CompactPhotoSize);
            Photo.Arrange(CreateRect(_photoRect.X, _photoRect.Y, ExpandedPhotoSize, ExpandedPhotoSize));
            ApplyPhotoScale((float)(CompactPhotoSize / ExpandedPhotoSize));

            var x = CompactPhotoSize + Spacing;
            ArrangeHeader(x, x + Title.DesiredSize.Width + Spacing);

            Brief.Arrange(_briefRect = CreateRect(0, _headerHeight + 4, headerWidth, Brief.DesiredSize.Height));

            if (thumbnail)
            {
                Thumbnail.Arrange(_thumbnailRect = CreateRect(width - _thumbnailWidth, 0, _thumbnailWidth, _thumbnailSide));
            }
        }

        // What stands beside the title.
        private UIElement Label => IsVisible(Ad) ? Ad : Date;

        private void ArrangeHeader(double titleX, double labelX)
        {
            var title = Title.DesiredSize;
            var titleY = (_headerHeight - title.Height) / 2;

            Title.Arrange(_titleRect = CreateRect(titleX, titleY, title.Width, title.Height));

            var label = Label;
            var size = label.DesiredSize;

            // The date is of a smaller size than the title: the two share a baseline, as centring
            // each on the line would leave it higher. The ad's pill has none to share, and is
            // centred on the title's capitals: the line also holds the room below the baseline.
            var labelY = label == Date
                ? titleY + Title.BaselineOffset - Date.BaselineOffset
                : titleY + Title.BaselineOffset - Title.FontSize * CapHeight / 2 - size.Height / 2;

            label.Arrange(_dateRect = CreateRect(labelX, labelY, size.Width, size.Height));
        }

        private Size MeasureExpanded(double width)
        {
            var left = ExpandedPhotoSize + ColumnSpacing;
            var contentWidth = Math.Max(0, width - left);

            Photo.Measure(CreateSize(ExpandedPhotoSize, ExpandedPhotoSize));
            Label.Measure(CreateSize(double.PositiveInfinity, double.PositiveInfinity));
            Title.Measure(CreateSize(Math.Max(0, contentWidth - Spacing - Label.DesiredSize.Width), double.PositiveInfinity));

            _headerHeight = Math.Max(Title.DesiredSize.Height, Label.DesiredSize.Height);

            var height = _headerHeight;

            if (Text != null && contentWidth > 0 && contentWidth != TextWidth)
            {
                TextWidth = contentWidth;
                TextWidthChanged?.Invoke(this, EventArgs.Empty);
            }

            if (IsVisible(Text))
            {
                Text.Measure(CreateSize(contentWidth, double.PositiveInfinity));
                height += 4 + Text.DesiredSize.Height;

                if (IsVisible(More))
                {
                    More.Measure(CreateSize(contentWidth, double.PositiveInfinity));
                    height += More.DesiredSize.Height;
                }
            }

            if (IsVisible(Media))
            {
                // Pictures that overflow the column run on through this panel's right margin to the
                // card's edge, and end that far from it.
                var overhang = 0d;

                if (Gallery != null)
                {
                    overhang = Margin.Right;

                    Gallery.ColumnWidth = contentWidth;
                    Gallery.EndPadding = overhang;
                }

                Media.Measure(CreateSize(contentWidth + overhang, double.PositiveInfinity));
                height += Spacing + Media.DesiredSize.Height;
            }

            return CreateSize(width, Math.Max(height, ExpandedPhotoSize));
        }

        private void ArrangeExpanded(double width)
        {
            var left = ExpandedPhotoSize + ColumnSpacing;
            var contentWidth = Math.Max(0, width - left);

            Photo.Arrange(_photoRect = CreateRect(0, 0, ExpandedPhotoSize, ExpandedPhotoSize));
            ApplyPhotoScale(1);

            ArrangeHeader(left, IsVisible(Ad)
                ? left + Title.DesiredSize.Width + Spacing
                : width - Date.DesiredSize.Width);

            var y = _headerHeight;

            if (IsVisible(Text))
            {
                y += 4;
                Text.Arrange(_textRect = CreateRect(left, y, contentWidth, Text.DesiredSize.Height));
                y += Text.DesiredSize.Height;

                if (IsVisible(More))
                {
                    More.Arrange(CreateRect(left, y, More.DesiredSize.Width, More.DesiredSize.Height));
                    y += More.DesiredSize.Height;
                }
            }

            if (IsVisible(Media))
            {
                y += Spacing;
                var overhang = Gallery != null ? Margin.Right : 0;
                Media.Arrange(_mediaRect = CreateRect(left, y, Math.Min(contentWidth + overhang, Media.DesiredSize.Width), Media.DesiredSize.Height));
            }
        }

        /// <summary>
        /// Remembers where the parts are, before the layout is switched.
        /// </summary>
        public void CaptureLayout()
        {
            var expanded = _layout == NewsLayout.Expanded;

            _photoFrom = _photoRect;
            _titleFrom = _titleRect;
            _dateFrom = _dateRect;

            _textFrom = IsVisible(expanded ? Text : Brief)
                ? expanded ? _textRect : _briefRect
                : default;

            _mediaFrom = IsVisible(expanded ? Media : Thumbnail)
                ? expanded ? _mediaRect : _thumbnailRect
                : default;

            _captured = true;
        }

        /// <summary>
        /// Forgets what <see cref="CaptureLayout"/> remembered, for a row the switch left as it was.
        /// </summary>
        public void ReleaseLayout()
        {
            _captured = false;
        }

        /// <summary>
        /// Keeps <paramref name="element"/>, the text or the thumbnail/media of the layout being left,
        /// on screen through the switch. Only valid between <see cref="CaptureLayout"/> and
        /// <see cref="AnimateLayout"/>; anything else, or something with nowhere it was, is hidden.
        /// </summary>
        public void BeginLeaving(UIElement element)
        {
            var text = element == Brief || element == Text;
            var from = text ? _textFrom : _mediaFrom;

            if (!_captured || from.Width <= 0)
            {
                element.Visibility = Visibility.Collapsed;
                return;
            }

            if (text)
            {
                LeavingText = element;
            }
            else
            {
                LeavingMedia = element;
            }

            InvalidateMeasure();
        }

        /// <summary>
        /// Hides what <see cref="BeginLeaving"/> kept and puts its visual back, handing it back to the
        /// cell, which may have more to release.
        /// </summary>
        public void EndLeaving(out UIElement text, out UIElement media)
        {
            text = LeavingText;
            media = LeavingMedia;

            LeavingText = null;
            LeavingMedia = null;

            if (text != null)
            {
                ResetPart(text, PartOf(text));
                text.Visibility = Visibility.Collapsed;
            }

            if (media != null)
            {
                ResetPart(media, PartOf(media));
                media.Visibility = Visibility.Collapsed;
            }

            // The one that came in keeps a clip with nothing left to crop.
            ClearClip(Thumbnail, Part.Thumbnail);
            ClearClip(Media, Part.Media);
        }

        /// <summary>
        /// Moves every part from where <see cref="CaptureLayout"/> found it to where the new layout
        /// arranged it. The photo scales between its two sizes, title and date move, the two texts
        /// move into each other's places as they cross-fade, and the thumbnail and the media grow or
        /// shrink into each other's frames. Call after the new layout has been arranged.
        /// </summary>
        public void AnimateLayout()
        {
            if (!_captured)
            {
                return;
            }

            _captured = false;

            AnimatePhoto(_photoFrom, _photoRect);
            AnimatePart(Title, Part.Title, _titleFrom, _titleRect);
            AnimatePart(Label, IsVisible(Ad) ? Part.Ad : Part.Date, _dateFrom, _dateRect);

            var expanded = _layout == NewsLayout.Expanded;

            var text = expanded ? Text : Brief;
            var textPart = expanded ? Part.Text : Part.Brief;
            var textRect = IsVisible(text)
                ? expanded ? _textRect : _briefRect
                : default;

            if (IsVisible(text))
            {
                AnimatePart(text, textPart, _textFrom, textRect);
                FadeIn(text, textPart);
            }

            if (LeavingText != null)
            {
                AnimateLeavingText(LeavingText, PartOf(LeavingText), _textFrom, textRect);
            }

            var media = expanded ? Media : Thumbnail;
            var mediaPart = expanded ? Part.Media : Part.Thumbnail;
            var mediaRect = IsVisible(media)
                ? expanded ? _mediaRect : _thumbnailRect
                : default;

            if (IsVisible(media))
            {
                if (_mediaFrom.Width > 0 && mediaRect.Width > 0)
                {
                    AnimateCover(media, mediaPart, mediaRect, _mediaFrom, false);
                }
                else
                {
                    FadeIn(media, mediaPart);
                }
            }

            if (LeavingMedia != null)
            {
                if (mediaRect.Width > 0)
                {
                    AnimateCover(LeavingMedia, PartOf(LeavingMedia), _mediaFrom, mediaRect, true);
                }
                else
                {
                    FadeOut(LeavingMedia, PartOf(LeavingMedia));
                }
            }
        }

        /// <summary>
        /// Unrolls the text from <paramref name="cutHeight"/> to its full height, with what is below
        /// it moving down along, after Show more replaced the cut text and the row was arranged.
        /// <paramref name="moreHeight"/> is the Show more row the text no longer has under it.
        /// </summary>
        public void AnimateReveal(double cutHeight, double moreHeight)
        {
            if (!IsVisible(Text))
            {
                return;
            }

            var grown = (float)Math.Max(0, Text.DesiredSize.Height - cutHeight);
            if (grown <= 0)
            {
                return;
            }

            var visual = GetVisual(Text, Part.Text, false);
            var clip = visual.Compositor.CreateInsetClip(0, 0, 0, grown);
            visual.Clip = clip;
            _clipped |= Part.Text;

            var bottom = visual.Compositor.CreateScalarKeyFrameAnimation();
            bottom.InsertKeyFrame(0, grown);
            bottom.InsertKeyFrame(1, 0);
            bottom.Duration = Constants.SoftAnimation;

            clip.StartAnimation("BottomInset", bottom);

            if (IsVisible(Media))
            {
                var shift = (float)(grown - moreHeight);
                StartVector3(GetVisual(Media, Part.Media, true), "Translation", new Vector3(0, -shift, 0), Vector3.Zero);
            }
        }

        /// <summary>
        /// Puts every part back in place, for a row handed another entry mid-switch.
        /// </summary>
        public void StopLayoutAnimation()
        {
            _captured = false;

            if (_animated == Part.None)
            {
                return;
            }

            ResetPart(Photo, Part.Photo);
            ResetPart(Title, Part.Title);
            ResetPart(Date, Part.Date);
            ResetPart(Ad, Part.Ad);
            ResetPart(Brief, Part.Brief);
            ResetPart(Thumbnail, Part.Thumbnail);
            ResetPart(Text, Part.Text);
            ResetPart(Media, Part.Media);

            _animated = Part.None;
        }

        private Part PartOf(UIElement element)
        {
            if (element == Photo) return Part.Photo;
            if (element == Title) return Part.Title;
            if (element == Date) return Part.Date;
            if (element == Brief) return Part.Brief;
            if (element == Thumbnail) return Part.Thumbnail;
            if (element == Text) return Part.Text;
            if (element == Media) return Part.Media;
            return Part.None;
        }

        private Visual GetVisual(UIElement element, Part part, bool translation)
        {
            if (translation && (_translationEnabled & part) == 0)
            {
                ElementCompositionPreview.SetIsTranslationEnabled(element, true);
                _translationEnabled |= part;
            }

            _animated |= part;
            return ElementComposition.GetElementVisual(element);
        }

        private void AnimatePart(UIElement element, Part part, Rect from, Rect to)
        {
            // Never arranged before the switch: there is nowhere to move it from.
            if (from.Width <= 0 || to.Width <= 0)
            {
                return;
            }

            var visual = GetVisual(element, part, true);
            StartVector3(visual, "Translation", new Vector3((float)(from.X - to.X), (float)(from.Y - to.Y), 0), Vector3.Zero);
        }

        // Rects are where the photo shows, at the size it shows: the scale runs between the two
        // sizes over the expanded one it is laid out at, from its top left corner, so the
        // translation lands that corner on the old place.
        private void AnimatePhoto(Rect from, Rect to)
        {
            if (from.Width <= 0 || to.Width <= 0)
            {
                return;
            }

            AnimatePart(Photo, Part.Photo, from, to);

            var visual = GetVisual(Photo, Part.Photo, false);
            var start = (float)(from.Width / ExpandedPhotoSize);
            var end = (float)(to.Width / ExpandedPhotoSize);

            visual.CenterPoint = Vector3.Zero;
            StartVector3(visual, "Scale", new Vector3(start, start, 1), new Vector3(end, end, 1));
        }

        private void AnimateLeavingText(UIElement element, Part part, Rect from, Rect to)
        {
            var visual = GetVisual(element, part, to.Width > 0);

            if (to.Width > 0)
            {
                StartVector3(visual, "Translation", Vector3.Zero, new Vector3((float)(to.X - from.X), (float)(to.Y - from.Y), 0));
            }

            StartScalar(visual, "Opacity", 1, 0);
        }

        // Between the element as laid out and the element covering `other`: scaled uniformly until it
        // fills that frame, centred on it and cropped to it by an inset clip. The thumbnail is a
        // square crop and the media keeps its aspect, so covering keeps either from stretching.
        private void AnimateCover(UIElement element, Part part, Rect laidOut, Rect other, bool leaving)
        {
            if (laidOut.Width <= 0 || laidOut.Height <= 0)
            {
                FadeIn(element, part);
                return;
            }

            var visual = GetVisual(element, part, true);
            var compositor = visual.Compositor;

            var ratio = Math.Max(other.Width / laidOut.Width, other.Height / laidOut.Height);
            var insetX = (float)Math.Max(0, (laidOut.Width - other.Width / ratio) / 2);
            var insetY = (float)Math.Max(0, (laidOut.Height - other.Height / ratio) / 2);

            var cover = new Vector3(
                (float)(other.X + other.Width / 2 - ratio * laidOut.Width / 2 - laidOut.X),
                (float)(other.Y + other.Height / 2 - ratio * laidOut.Height / 2 - laidOut.Y),
                0);

            var scale = new Vector3((float)ratio, (float)ratio, 1);

            var clip = compositor.CreateInsetClip();
            visual.Clip = clip;
            visual.CenterPoint = Vector3.Zero;
            _clipped |= part;

            if (leaving)
            {
                StartVector3(visual, "Translation", Vector3.Zero, cover);
                StartVector3(visual, "Scale", Vector3.One, scale);
                StartScalar(visual, "Opacity", 1, 0);
                StartInsets(clip, 0, 0, insetX, insetY);
            }
            else
            {
                StartVector3(visual, "Translation", cover, Vector3.Zero);
                StartVector3(visual, "Scale", scale, Vector3.One);
                StartScalar(visual, "Opacity", 0, 1);
                StartInsets(clip, insetX, insetY, 0, 0);
            }
        }

        private void FadeIn(UIElement element, Part part)
        {
            if (!IsVisible(element))
            {
                return;
            }

            StartScalar(GetVisual(element, part, false), "Opacity", 0, 1);
        }

        private void FadeOut(UIElement element, Part part)
        {
            StartScalar(GetVisual(element, part, false), "Opacity", 1, 0);
        }

        private void ResetPart(UIElement element, Part part)
        {
            if (element == null || (_animated & part) == 0)
            {
                return;
            }

            _animated &= ~part;

            var visual = ElementComposition.GetElementVisual(element);

            if ((_translationEnabled & part) != 0)
            {
                visual.StopAnimation("Translation");
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
            }

            visual.StopAnimation("Scale");
            visual.StopAnimation("Opacity");

            if (part == Part.Photo)
            {
                // Back at the size the layout draws it at, not at full size.
                visual.Scale = new Vector3(_photoScale, _photoScale, 1);
            }
            else
            {
                visual.Scale = Vector3.One;
            }

            visual.Opacity = 1;

            ClearClip(element, part);
        }

        private void ClearClip(UIElement element, Part part)
        {
            if (element == null || (_clipped & part) == 0)
            {
                return;
            }

            _clipped &= ~part;
            ElementComposition.GetElementVisual(element).Clip = null;
        }

        private void ApplyPhotoScale(float scale)
        {
            if (_photoScale == scale)
            {
                return;
            }

            _photoScale = scale;

            var visual = ElementComposition.GetElementVisual(Photo);
            visual.CenterPoint = Vector3.Zero;
            visual.Scale = new Vector3(scale, scale, 1);
        }

        private static void StartVector3(Visual visual, string property, Vector3 from, Vector3 to)
        {
            var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
            animation.InsertKeyFrame(0, from);
            animation.InsertKeyFrame(1, to);
            animation.Duration = Constants.SoftAnimation;

            visual.StartAnimation(property, animation);
        }

        private static void StartScalar(Visual visual, string property, float from, float to)
        {
            var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
            animation.InsertKeyFrame(0, from);
            animation.InsertKeyFrame(1, to);
            animation.Duration = Constants.SoftAnimation;

            visual.StartAnimation(property, animation);
        }

        private static void StartInsets(InsetClip clip, float fromX, float fromY, float toX, float toY)
        {
            var horizontal = clip.Compositor.CreateScalarKeyFrameAnimation();
            horizontal.InsertKeyFrame(0, fromX);
            horizontal.InsertKeyFrame(1, toX);
            horizontal.Duration = Constants.SoftAnimation;

            var vertical = clip.Compositor.CreateScalarKeyFrameAnimation();
            vertical.InsertKeyFrame(0, fromY);
            vertical.InsertKeyFrame(1, toY);
            vertical.Duration = Constants.SoftAnimation;

            clip.StartAnimation("LeftInset", horizontal);
            clip.StartAnimation("RightInset", horizontal);
            clip.StartAnimation("TopInset", vertical);
            clip.StartAnimation("BottomInset", vertical);
        }

        // Size and Rect are float on CsWinRT 3 and double everywhere else; the casts compile on both.
        private static Size CreateSize(double width, double height)
        {
            return new Size((float)width, (float)height);
        }

        private static Rect CreateRect(double x, double y, double width, double height)
        {
            return new Rect((float)x, (float)y, (float)width, (float)height);
        }

        private static bool IsVisible(UIElement element)
        {
            return element != null && element.Visibility == Visibility.Visible;
        }
    }
}
