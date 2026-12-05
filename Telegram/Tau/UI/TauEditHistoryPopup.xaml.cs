//
// Copyright Regram contributors.
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//
using System.Collections.Generic;
using System.Linq;
using Telegram.Controls;
using Telegram.Tau.Core;
using Telegram.Tau.Database;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Tau.UI
{
    /// <summary>The earlier versions of a message, oldest first, followed by the current one.</summary>
    public sealed partial class TauEditHistoryPopup : ModalPopup
    {
        public TauEditHistoryPopup(MessageViewModel message, IReadOnlyList<TauEditVersion> history)
        {
            InitializeComponent();

            Title = TauStrings.Get("EditHistoryTitle");
            PrimaryButtonText = Strings.Close;

            foreach (var version in history.OrderBy(x => x.Version))
            {
                var text = TauDeletedMessageHelper.BuildText(version.Text, null, version.ContentType, version.MediaMetadataJson, null).Text;
                AddEntry(TauStrings.Format("EditHistoryVersionFormat", version.Version) + " · "
                    + TauStrings.Format("EditedAtFormat", TauDeletedMessageHelper.FormatDateTime(version.EditedAt)), text);
            }

            var current = message.GetCaption()?.Text ?? string.Empty;
            var header = TauStrings.Get("EditHistoryCurrent");

            if (message.EditDate != 0)
            {
                header += " · " + TauStrings.Format("EditedAtFormat", TauDeletedMessageHelper.FormatDateTime(message.EditDate));
            }

            AddEntry(header, current);
        }

        private void AddEntry(string header, string text)
        {
            var panel = new StackPanel { Spacing = 2 };
            panel.Children.Add(new TextBlock
            {
                Text = header,
                TextWrapping = TextWrapping.Wrap,
                Style = Application.Current.Resources["CaptionTextBlockStyle"] as Style
            });
            panel.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(text) ? "—" : text,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Style = Application.Current.Resources["BodyTextBlockStyle"] as Style
            });

            Versions.Children.Add(panel);
        }
    }
}
