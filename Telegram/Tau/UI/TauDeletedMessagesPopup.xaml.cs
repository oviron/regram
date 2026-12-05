//
// Copyright Regram contributors.
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Telegram.Controls;
using Telegram.Services;
using Telegram.Tau.Core;
using Telegram.Tau.Database;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Tau.UI
{
    /// <summary>The saved deleted messages of one chat, newest first, with a two-step clear.</summary>
    public sealed partial class TauDeletedMessagesPopup : ModalPopup
    {
        private readonly DialogViewModel _viewModel;
        private readonly long _chatId;

        private IReadOnlyList<Entry> _entries = Array.Empty<Entry>();
        private bool _confirming;

        private sealed record Entry(string Header, string Text, string SearchText);

        public TauDeletedMessagesPopup(DialogViewModel viewModel)
        {
            InitializeComponent();

            _viewModel = viewModel;
            _chatId = viewModel.Chat?.Id ?? 0;

            Title = TauStrings.Get("DeletedMessagesTitle");
            PrimaryButtonText = Strings.Close;
            SecondaryButtonText = TauStrings.Get("ClearDeletedTitle");
            SearchField.PlaceholderText = Strings.Search;
            EmptyText.Text = TauStrings.Get("DeletedMessagesEmpty");

            SecondaryButtonClick += OnClearClick;
            IsSecondaryButtonEnabled = false;
            Opened += OnOpened;
        }

        private async void OnOpened(ModalPopup sender, ModalPopupOpenedEventArgs args)
        {
            Opened -= OnOpened;

            if (_viewModel.ClientService is not ClientService clientService || _chatId == 0)
            {
                Render();
                return;
            }

            var chatId = _chatId;
            var saved = await Task.Run(() => clientService.GetTauDeletedMessages(chatId, 2000));
            var entries = new List<Entry>(saved.Count);

            foreach (var item in saved)
            {
                var senderLabel = GetSenderName(clientService, item);
                var header = senderLabel + " · " + TauDeletedMessageHelper.FormatDateTime(item.Date)
                    + " · " + TauStrings.Format("DeletedAtFormat", TauDeletedMessageHelper.FormatDateTime(item.DeletedAt ?? 0));
                var text = TauDeletedMessageHelper.BuildText(item.Text, null, item.ContentType, item.MediaMetadataJson, item.SavedMediaPath).Text;

                entries.Add(new Entry(header, text, senderLabel + "\n" + text));
            }

            _entries = entries;
            Render();
        }

        private static string GetSenderName(IClientService clientService, TauSavedMessage item)
        {
            if (item.SenderKind == 1 && clientService.TryGetUser(item.SenderId, out User user))
            {
                return user.FullName();
            }
            else if (item.SenderKind == 2 && clientService.TryGetChat(item.SenderId, out Chat chat))
            {
                return chat.Title;
            }

            return clientService.TryGetChat(item.ChatId, out Chat owner) ? owner.Title : string.Empty;
        }

        private void SearchField_TextChanged(object sender, TextChangedEventArgs e)
        {
            Render();
        }

        private void Render()
        {
            var query = SearchField.Text?.Trim() ?? string.Empty;
            Entries.Children.Clear();

            foreach (var entry in _entries)
            {
                if (query.Length > 0 && entry.SearchText.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) < 0)
                {
                    continue;
                }

                var panel = new StackPanel { Spacing = 2 };
                panel.Children.Add(new TextBlock
                {
                    Text = entry.Header,
                    TextWrapping = TextWrapping.Wrap,
                    Style = Application.Current.Resources["CaptionTextBlockStyle"] as Style
                });
                panel.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrEmpty(entry.Text) ? "—" : entry.Text,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    Style = Application.Current.Resources["BodyTextBlockStyle"] as Style
                });

                Entries.Children.Add(panel);
            }

            EmptyText.Visibility = Entries.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            IsSecondaryButtonEnabled = _entries.Count > 0;
        }

        private void OnClearClick(ModalPopup sender, ModalPopupButtonClickEventArgs args)
        {
            // Irreversible, so the first click only asks. The popup stays open either way.
            args.Cancel = true;

            if (!_confirming)
            {
                _confirming = true;
                SecondaryButtonText = TauStrings.Get("ClearDeletedConfirm");
                return;
            }

            if (_viewModel.ClientService is ClientService clientService && _chatId != 0)
            {
                clientService.ClearTauDeletedMessages(_chatId);
            }

            TauDeletedMessageHelper.RemoveFromFeed(_viewModel);

            _confirming = false;
            _entries = Array.Empty<Entry>();
            SecondaryButtonText = TauStrings.Get("ClearDeletedTitle");
            Render();
        }
    }
}
