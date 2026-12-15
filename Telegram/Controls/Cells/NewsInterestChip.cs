//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Numerics;
using Telegram.Services;
using Telegram.Streams;
using Telegram.Td.Api;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;

namespace Telegram.Controls.Cells
{
    /// <summary>
    /// One interest category. Picking it fills the chip from where it was pressed. Its template is
    /// the implicit style in <see cref="NewsInterestsCell"/>.
    /// </summary>
    public partial class NewsInterestChip : ToggleButton
    {
        // Radius of a fill that covers the chip whatever its size, for a state set without motion.
        private const float Covered = 1000;

        private readonly IClientService _clientService;

        private TextBlock _checkedLabel;

        private CompositionEllipseGeometry _fillGeometry;
        private CompositionEllipseGeometry _labelGeometry;

        // Where the press that toggles the chip went down; a keyboard toggle fills from the middle.
        private Vector2 _pressed;
        private bool _hasPressed;

        public NewsInterestChip(IClientService clientService, NewsfeedInterestCategory category)
        {
            _clientService = clientService;
            Category = category;

            AutomationProperties.SetName(this, category.Title);
        }

        public NewsfeedInterestCategory Category { get; }

        protected override void OnApplyTemplate()
        {
            var fill = GetTemplateChild("Fill") as UIElement;
            var label = GetTemplateChild("Label") as TextBlock;
            var emojiLabel = GetTemplateChild("EmojiLabel") as TextBlock;
            var emojiIcon = GetTemplateChild("EmojiIcon") as CustomEmojiIcon;

            _checkedLabel = GetTemplateChild("CheckedLabel") as TextBlock;

            var emoji = false;

            if (Category.CustomEmojiId != 0)
            {
                emojiIcon.Source = new CustomEmojiFileSource(_clientService, Category.CustomEmojiId);
                emojiIcon.Visibility = Visibility.Visible;
                emoji = true;
            }
            else if (!string.IsNullOrEmpty(Category.Emoji))
            {
                emojiLabel.Text = Category.Emoji;
                emojiLabel.Visibility = Visibility.Visible;
                emoji = true;
            }

            // The checked label is a copy over the plain one, revealed with the fill.
            var margin = new Thickness(emoji ? 36 : 12, 0, 12, 0);

            label.Text = Category.Title;
            label.Margin = margin;

            _checkedLabel.Text = Category.Title;
            _checkedLabel.Margin = margin;

            var radius = new Vector2(IsChecked == true ? Covered : 0);

            var visual = ElementComposition.GetElementVisual(fill);
            var compositor = visual.Compositor;

            _fillGeometry = compositor.CreateEllipseGeometry();
            _fillGeometry.Radius = radius;
            visual.Clip = compositor.CreateGeometricClip(_fillGeometry);

            _labelGeometry = compositor.CreateEllipseGeometry();
            _labelGeometry.Radius = radius;
            ElementComposition.GetElementVisual(_checkedLabel).Clip = compositor.CreateGeometricClip(_labelGeometry);

            base.OnApplyTemplate();
        }

        // The view model decides: a click asks it, and the cell sets the state it answers with.
        protected override void OnToggle()
        {
        }

        protected override void OnPointerPressed(PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(this).Position;

            _pressed = new Vector2((float)point.X, (float)point.Y);
            _hasPressed = true;

            base.OnPointerPressed(e);
        }

        public void SetChecked(bool value, bool animated)
        {
            if (IsChecked == value)
            {
                return;
            }

            IsChecked = value;

            // Before the template, OnApplyTemplate takes the state from IsChecked.
            if (_fillGeometry == null)
            {
                return;
            }

            var size = ActualSize;
            var center = _hasPressed ? _pressed : size / 2;

            _hasPressed = false;

            if (!animated || size.X == 0)
            {
                _fillGeometry.StopAnimation("Radius");
                _labelGeometry.StopAnimation("Radius");

                _fillGeometry.Radius = new Vector2(value ? Covered : 0);
                _labelGeometry.Radius = new Vector2(value ? Covered : 0);
                return;
            }

            var dx = MathF.Max(center.X, size.X - center.X);
            var dy = MathF.Max(center.Y, size.Y - center.Y);
            var radius = new Vector2(MathF.Sqrt(dx * dx + dy * dy));

            // The label's clip is in its own space, which starts at its offset in the chip.
            var offset = _checkedLabel.ActualOffset;

            _fillGeometry.Center = center;
            _labelGeometry.Center = center - new Vector2(offset.X, offset.Y);

            var animation = _fillGeometry.Compositor.CreateVector2KeyFrameAnimation();
            animation.InsertKeyFrame(0, value ? Vector2.Zero : radius);
            animation.InsertKeyFrame(1, value ? radius : Vector2.Zero);
            animation.Duration = Constants.FastAnimation;

            _fillGeometry.StartAnimation("Radius", animation);
            _labelGeometry.StartAnimation("Radius", animation);
        }
    }
}
