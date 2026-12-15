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
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Telegram.Controls
{
    public partial class TopicIcon : ControlEx2
    {
        private enum IconType
        {
            None,
            Emoji,
            General,
            AllTopics,
            Initial
        }

        private AnimatedImage Animated;
        private Grid IconRoot;
        private XamlPath IconPath;
        private TextBlock IconText;
        private UIElement General;
        private XamlPath AllTopics;

        private bool _templateApplied;

        private IClientService _clientService;

        private IconType _type;
        private long _customEmojiId;
        private int _color;
        private string _name;

        public TopicIcon()
        {
            DefaultStyleKey = typeof(TopicIcon);
        }

        protected override void OnApplyTemplate()
        {
            _templateApplied = true;

            if (_type != IconType.None)
            {
                UpdateIcon();
            }

            base.OnApplyTemplate();
        }

        public void SetTopic(IClientService clientService, ForumTopicInfo topic)
        {
            if (topic.Icon.CustomEmojiId == 0 && !topic.IsGeneral && topic.ForumTopicId == 0)
            {
                SetAllTopics();
            }
            else
            {
                SetTopic(clientService, topic.Icon, topic.Name, topic.IsGeneral);
            }
        }

        public void SetTopic(IClientService clientService, ForumTopicIcon icon, string name, bool isGeneral)
        {
            if (icon.CustomEmojiId != 0)
            {
                UpdateIcon(clientService, IconType.Emoji, icon.CustomEmojiId, 0, null);
            }
            else if (isGeneral)
            {
                UpdateIcon(clientService, IconType.General, 0, 0, null);
            }
            else
            {
                UpdateIcon(clientService, IconType.Initial, 0, icon.Color, name);
            }
        }

        public void SetAllTopics()
        {
            UpdateIcon(null, IconType.AllTopics, 0, 0, null);
        }

        public void Clear()
        {
            _clientService = null;
            _type = IconType.None;
            _customEmojiId = 0;
            _color = 0;
            _name = null;

            Animated?.Source = null;
            Visibility = Visibility.Collapsed;
        }

        private void UpdateIcon(IClientService clientService, IconType type, long customEmojiId, int color, string name)
        {
            if (_type == type && _customEmojiId == customEmojiId && _color == color && _name == name)
            {
                return;
            }

            _clientService = clientService;
            _type = type;
            _customEmojiId = customEmojiId;
            _color = color;
            _name = name;

            Visibility = Visibility.Visible;

            if (_templateApplied)
            {
                UpdateIcon();
            }
        }

        private void UpdateIcon()
        {
            if (_type == IconType.Emoji)
            {
                LoadTemplateChild(ref Animated);
                Animated.Source = new CustomEmojiFileSource(_clientService, _customEmojiId);
            }
            else
            {
                Animated?.Source = null;
            }

            UpdateTemplateChild(ref IconRoot, _type == IconType.Initial);
            UpdateTemplateChild(ref General, _type == IconType.General);
            UpdateTemplateChild(ref AllTopics, _type == IconType.AllTopics);

            if (_type == IconType.Initial)
            {
                LoadTemplateChild(ref IconPath);
                LoadTemplateChild(ref IconText);

                var index = FindColorIndex(_color);

                IconPath.Fill = GetFill(index);
                IconPath.Stroke = GetStroke(index);
                IconText.Text = InitialNameStringConverter.Convert(_name);
            }
        }

        #region ReplacementColor

        public Brush ReplacementColor
        {
            get { return (Brush)GetValue(ReplacementColorProperty); }
            set { SetValue(ReplacementColorProperty, value); }
        }

        public static readonly DependencyProperty ReplacementColorProperty =
            DependencyProperty.Register("ReplacementColor", typeof(Brush), typeof(TopicIcon), new PropertyMetadata(null));

        #endregion

        #region IsViewportAware

        public bool IsViewportAware
        {
            get { return (bool)GetValue(IsViewportAwareProperty); }
            set { SetValue(IsViewportAwareProperty, value); }
        }

        public static readonly DependencyProperty IsViewportAwareProperty =
            DependencyProperty.Register("IsViewportAware", typeof(bool), typeof(TopicIcon), new PropertyMetadata(true));

        #endregion

        #region Colors

        public static readonly Color[] ServerSupportedColors = new Color[6]
        {
            Color.FromArgb(0xFF, 0x6F, 0xB9, 0xF0), // blue
            Color.FromArgb(0xFF, 0xFF, 0xD6, 0x7E), // yellow
            Color.FromArgb(0xFF, 0xCB, 0x86, 0xDB), // violet
            Color.FromArgb(0xFF, 0x8E, 0xEE, 0x98), // green
            Color.FromArgb(0xFF, 0xFF, 0x93, 0xB2), // rose
            Color.FromArgb(0xFF, 0xFB, 0x6F, 0x5F), // orange
        };

        private static readonly Color[] _colorsTop = new Color[6]
        {
            Color.FromArgb(0xFF, 0x8A, 0xD3, 0xF9), // blue
            Color.FromArgb(0xFF, 0xF7, 0xCE, 0x79), // yellow
            Color.FromArgb(0xFF, 0x8C, 0xAF, 0xF9), // violet
            Color.FromArgb(0xFF, 0xAC, 0xDC, 0x89), // green
            Color.FromArgb(0xFF, 0xFF, 0xAF, 0xC7), // rose
            Color.FromArgb(0xFF, 0xEF, 0x8E, 0x67), // orange
        };

        private static readonly Color[] _colors = new Color[6]
        {
            Color.FromArgb(0xFF, 0x51, 0x9D, 0xEA), // blue
            Color.FromArgb(0xFF, 0xF2, 0xAC, 0x6A), // yellow
            Color.FromArgb(0xFF, 0x65, 0x60, 0xF6), // violet
            Color.FromArgb(0xFF, 0x75, 0xC8, 0x73), // green
            Color.FromArgb(0xFF, 0xF2, 0x74, 0x9A), // rose
            Color.FromArgb(0xFF, 0xEC, 0x5F, 0x6D), // orange
        };

        // Brushes belong to the thread that created them, and every window has its own.
        [ThreadStatic]
        private static LinearGradientBrush[] _fills;

        [ThreadStatic]
        private static SolidColorBrush[] _strokes;

        private static LinearGradientBrush GetFill(int index)
        {
            _fills ??= new LinearGradientBrush[_colors.Length];
            return _fills[index] ??= new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop
                {
                    Color = _colorsTop[index],
                    Offset = 0
                },
                new GradientStop
                {
                    Color = _colors[index],
                    Offset = 1
                }
            }, 90);
        }

        private static SolidColorBrush GetStroke(int index)
        {
            _strokes ??= new SolidColorBrush[_colors.Length];
            return _strokes[index] ??= new SolidColorBrush(_colors[index]);
        }

        public static int FindColorIndex(int color)
        {
            static int Distance(Color a, Color b)
            {
                return Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
            }

            var value = color.ToColor();

            int distance = Distance(ServerSupportedColors[0], value);
            var index = 0;

            for (int i = 0; i < ServerSupportedColors.Length; i++)
            {
                int distanceLocal = Distance(ServerSupportedColors[i], value);
                if (distanceLocal < distance)
                {
                    distance = distanceLocal;
                    index = i;
                }
            }

            return index;
        }

        #endregion
    }
}
