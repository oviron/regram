//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Telegram.Common;
using Telegram.Converters;
using Telegram.Services;
using Telegram.Streams;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace Telegram.Controls.Cells
{
    /// <summary>
    /// One picture of an expanded post's gallery: a photo, a video's or a document's preview, or a
    /// link preview's photo. Videos and animations play muted in place under the autoplay settings;
    /// a photo or a video opens in the viewer, the others leave the click to the row.
    /// </summary>
    public sealed partial class NewsGalleryItem : HyperlinkButton
    {
        // Large enough for the gallery's tallest picture, as an album's pictures are decoded.
        private const double DecodeSize = 432;

        private Border Root;
        private Grid Overlay;
        private Border PlayButton;
        private Border Duration;
        private TextBlock DurationLabel;
        private AnimatedImage Player;

        private ThumbnailController _controller;
        private MessageViewModel _message;

        private long _token;
        private int _width;
        private int _height;
        private long _hash;
        private bool _spoiler;

        private int _durationSeconds;
        private long _remaining = -1;

        public NewsGalleryItem()
        {
            DefaultStyleKey = typeof(NewsGalleryItem);

            Click += OnClick;
        }

        /// <summary>
        /// Width over height of the picture, 1 when it is not known.
        /// </summary>
        public double Aspect { get; private set; } = 1;

        protected override void OnApplyTemplate()
        {
            Root = GetTemplateChild(nameof(Root)) as Border;
            Overlay = GetTemplateChild(nameof(Overlay)) as Grid;
            PlayButton = GetTemplateChild(nameof(PlayButton)) as Border;
            Duration = GetTemplateChild(nameof(Duration)) as Border;
            DurationLabel = GetTemplateChild(nameof(DurationLabel)) as TextBlock;

            _controller = new ThumbnailController(Root.Background as ImageBrush);

            if (_message != null)
            {
                UpdateMessage(_message);
            }
        }

        /// <summary>
        /// Whether <paramref name="content"/> has a picture the gallery can show.
        /// </summary>
        public static bool HasPicture(MessageContent content)
        {
            return GetPicture(content, out _);
        }

        public void UpdateMessage(MessageViewModel message)
        {
            Recycle();

            _message = message;

            if (!GetPicture(message.Content, out Picture picture))
            {
                return;
            }

            // Known before the template is, for the gallery's first measure.
            Aspect = picture.Width > 0 && picture.Height > 0
                ? (double)picture.Width / picture.Height
                : 1;

            IsEnabled = message.Content is MessagePhoto or MessageVideo;
            AutomationProperties.SetName(this, message.Content is MessageVideo ? Strings.AttachVideo : Strings.AttachPhoto);

            if (Root == null)
            {
                return;
            }

            _width = picture.Width;
            _height = picture.Height;
            _hash = HashCode.Combine(message.ChatId, message.Id);
            _spoiler = picture.Spoiler;

            var clientService = message.ClientService;
            var file = picture.File;

            if (file != null && file.Local.IsDownloadingCompleted && !_spoiler)
            {
                Load(file.Local.Path);
            }
            else
            {
                if (picture.Minithumbnail != null)
                {
                    _controller.Blur(picture.Minithumbnail.Data, _spoiler ? 15 : 3, _hash);
                }

                // A hidden picture stays a blur until the viewer shows it.
                if (file != null && !_spoiler)
                {
                    UpdateManager.Subscribe(this, clientService, file, ref _token, UpdateFile, true);

                    if (file.Local.CanBeDownloaded && !file.Local.IsDownloadingActive)
                    {
                        clientService.DownloadFile(file.Id, 16);
                    }
                }
            }

            _durationSeconds = picture.DurationSeconds;

            if (picture.Duration != null)
            {
                DurationLabel.Text = picture.Duration;
                Duration.Visibility = Visibility.Visible;
            }
            else
            {
                Duration.Visibility = Visibility.Collapsed;
            }

            var play = picture.Play != null && !_spoiler && message.Delegate != null && message.Delegate.CanBeDownloaded(picture.PlayContent, picture.Play);
            if (play)
            {
                EnsurePlayer();

                Player.PositionChanged += Player_PositionChanged;
                Player.Source = new RemoteFileSource(clientService, picture.Play);
            }

            // A video that cannot play here still says it is one.
            PlayButton.Visibility = message.Content is MessageVideo && !play
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        public void Recycle()
        {
            _message = null;
            _remaining = -1;

            UpdateManager.Unsubscribe(this, ref _token);
            _controller?.Recycle();

            if (Player != null)
            {
                Player.PositionChanged -= Player_PositionChanged;
                Player.Source = null;
            }
        }

        private void EnsurePlayer()
        {
            if (Player != null)
            {
                return;
            }

            // Made for the first picture that plays: most never do.
            Player = new AnimatedImage
            {
                AutoPlay = true,
                IsViewportAware = true,
                FrameSize = new Size(0, 0),
                ResizeMode = AnimatedImageResizeMode.Fit,
                DecodeFrameType = DecodePixelType.Logical,
                IsCachingEnabled = false,
                Stretch = Stretch.UniformToFill,
                IsHitTestVisible = false
            };

            Overlay.Children.Insert(0, Player);
        }

        // Raised for every frame: the label is only touched once a second.
        private void Player_PositionChanged(object sender, AnimatedImagePositionChangedEventArgs e)
        {
            if (_durationSeconds <= 0)
            {
                return;
            }

            var remaining = (long)Math.Max(0, _durationSeconds - Math.Truncate(e.Position));
            if (remaining != _remaining)
            {
                _remaining = remaining;
                DurationLabel.Text = Formatter.Duration((int)remaining);
            }
        }

        private void UpdateFile(File file)
        {
            if (_message != null && file.Local.IsDownloadingCompleted)
            {
                Load(file.Local.Path);
            }
        }

        private void Load(string path)
        {
            var width = _width;
            var height = _height;

            if (width > DecodeSize || height > DecodeSize)
            {
                var ratio = Math.Max(DecodeSize / width, DecodeSize / height);

                width = (int)(width * ratio);
                height = (int)(height * ratio);
            }

            _controller.Bitmap(path, width, height, _hash, XamlRoot);
        }

        private void OnClick(object sender, RoutedEventArgs e)
        {
            if (_message?.Delegate is { } delegato)
            {
                delegato.OpenMedia(_message, this);
            }
        }

        private struct Picture
        {
            public File File;
            public int Width;
            public int Height;
            public Minithumbnail Minithumbnail;
            public bool Spoiler;
            public object PlayContent;
            public File Play;
            public string Duration;
            public int DurationSeconds;
        }

        // What the gallery shows of a message: its photo or its preview, and the file that plays.
        private static bool GetPicture(MessageContent content, out Picture picture)
        {
            picture = default;

            switch (content)
            {
                case MessageVideo video:
                    {
                        var value = video.Video;
                        var cover = video.Cover?.GetBig();

                        picture.File = cover?.Photo ?? JpegFile(value.Thumbnail);
                        picture.Width = value.Width;
                        picture.Height = value.Height;
                        picture.Minithumbnail = video.Cover?.Minithumbnail ?? value.Minithumbnail;
                        picture.Spoiler = video.HasSpoiler;
                        picture.Duration = value.GetDuration();
                        picture.DurationSeconds = value.Duration;

                        if (PowerSavingPolicy.AutoPlayVideos)
                        {
                            picture.PlayContent = value;
                            picture.Play = value.VideoValue;
                        }
                    }
                    break;
                case MessageAnimation animation:
                    {
                        var value = animation.Animation;

                        picture.File = JpegFile(value.Thumbnail);
                        picture.Width = value.Width;
                        picture.Height = value.Height;
                        picture.Minithumbnail = value.Minithumbnail;
                        picture.Spoiler = animation.HasSpoiler;

                        if (PowerSavingPolicy.AutoPlayAnimations)
                        {
                            picture.PlayContent = value;
                            picture.Play = value.AnimationValue;
                        }
                    }
                    break;
                case MessageDocument document:
                    {
                        var thumbnail = document.Document.Thumbnail;

                        picture.File = JpegFile(thumbnail);
                        picture.Width = thumbnail?.Width ?? 0;
                        picture.Height = thumbnail?.Height ?? 0;
                        picture.Minithumbnail = document.Document.Minithumbnail;
                    }
                    break;
                default:
                    {
                        // A photo, or the one a link preview, a game or a poll carries.
                        var photo = content.GetPhoto();
                        var big = photo?.GetBig();

                        if (big != null)
                        {
                            picture.File = big.Photo;
                            picture.Width = big.Width;
                            picture.Height = big.Height;
                            picture.Minithumbnail = photo.Minithumbnail;
                            picture.Spoiler = content is MessagePhoto { HasSpoiler: true };
                        }
                    }
                    break;
            }

            return picture.File != null || picture.Minithumbnail != null;
        }

        // Other thumbnail formats - MPEG4, GIF, TGS, WebM - don't decode into a bitmap.
        private static File JpegFile(Thumbnail thumbnail)
        {
            return thumbnail?.Format is ThumbnailFormatJpeg
                ? thumbnail.File
                : null;
        }
    }
}
