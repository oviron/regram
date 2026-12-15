//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

namespace Telegram.Services.Settings
{
    public enum NewsLayout
    {
        Compact,
        Expanded
    }

    public partial class NewsSettings : SettingsServiceBase
    {
        public NewsSettings(ISettingsStore container)
            : base(container.GetContainer("News"))
        {

        }

        private int? _layout;
        public NewsLayout Layout
        {
            get => (NewsLayout)(_layout ??= GetValueOrDefault("Layout", (int)NewsLayout.Compact));
            set => AddOrUpdateValue(ref _layout, "Layout", (int)value);
        }
    }
}
