//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Drawers;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Drawers;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views.Supergroups.Popups
{
    public sealed partial class SupergroupTopicPopup : ModalPopup
    {
        private readonly IClientService _clientService;

        private readonly bool _creating;
        private readonly bool _general;

        private int _colorIndex;
        private long _customEmojiId;

        public SupergroupTopicPopup(IClientService clientService, ForumTopicInfo topic)
        {
            InitializeComponent();

            _clientService = clientService;
            _creating = topic == null;
            _general = topic?.IsGeneral is true;

            if (topic != null)
            {
                _colorIndex = TopicIcon.FindColorIndex(topic.Icon.Color);
            }
            else
            {
                _colorIndex = new Random().Next(0, TopicIcon.ServerSupportedColors.Length);
            }

            _customEmojiId = topic?.Icon?.CustomEmojiId ?? 0;

            Title = topic == null ? Strings.NewTopic : Strings.EditTopic;

            Header.Text = _general ? Strings.CreateGeneralTopicTitle : Strings.CreateTopicTitle;

            PrimaryButtonText = topic == null ? Strings.Create : Strings.Done;
            SecondaryButtonText = Strings.Cancel;

            NameLabel.Text = topic?.Name ?? string.Empty;
            NameLabel.SelectionStart = NameLabel.Text.Length;

            if (_general)
            {
                EmojiRoot.Visibility = Visibility.Collapsed;
                RootGrid.Margin = new Thickness(0);
                Padding = new Thickness(24);
                VerticalContentAlignment = VerticalAlignment.Center;
            }
            else
            {
                Emoji.DataContext = EmojiDrawerViewModel.Create(clientService.Session, EmojiDrawerMode.Topics);
                Emoji.ViewModel.Update();
                Emoji.ItemClick += OnItemClick;
            }

            UpdateTopicIcon();
        }

        private void UpdateTopicIcon()
        {
            var icon = SelectedIcon;

            TopicIcon.SetTopic(_clientService, icon, NameLabel.Text, _general);
            Emoji.UpdateTopicIcon(NameLabel.Text, icon.Color);
        }

        public string SelectedName => NameLabel.Text;
        public ForumTopicIcon SelectedIcon => new(TopicIcon.ServerSupportedColors[_colorIndex % TopicIcon.ServerSupportedColors.Length].ToValue(), _customEmojiId);

        private void OnItemClick(object sender, EmojiDrawerItemClickEventArgs e)
        {
            if (e.ClickedItem is StickerViewModel sticker && sticker.FullType is StickerFullTypeCustomEmoji customEmoji)
            {
                _customEmojiId = customEmoji.CustomEmojiId;
            }
            else
            {
                _customEmojiId = 0;
            }

            UpdateTopicIcon();
        }

        private void ContentDialog_PrimaryButtonClick(ModalPopup sender, ModalPopupButtonClickEventArgs args)
        {
            if (string.IsNullOrEmpty(NameLabel.Text))
            {
                VisualUtilities.ShakeView(NameLabel);
                NameLabel.Focus(FocusState.Keyboard);
                args.Cancel = true;
            }
        }

        // The drawer's view model stays subscribed to the aggregator, and an update to the installed
        // sets would rebuild it into a list that is gone.
        private void OnClosed(ModalPopup sender, ModalPopupClosedEventArgs args)
        {
            if (_general)
            {
                return;
            }

            Emoji.ItemClick -= OnItemClick;
            Emoji.Deactivate();
        }

        private void NameLabel_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateTopicIcon();
        }

        private void Color_Click(object sender, RoutedEventArgs e)
        {
            if (_customEmojiId == 0 && _creating)
            {
                _colorIndex++;
                UpdateTopicIcon();
            }
        }
    }
}
