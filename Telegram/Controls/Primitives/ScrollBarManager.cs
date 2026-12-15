//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Telegram.Controls.Primitives
{
    // ScrollViewer hides its indicators only when the MouseIndicator storyboard completes with the
    // pointer off both bars, and never retries when the pointer leaves one, so they stay up.
    public partial class ScrollBarManager : VisualStateManager
    {
        private ScrollViewer _scrollViewer;
        private VisualStateGroup _group;

        protected override bool GoToStateCore(Control control, FrameworkElement templateRoot, string stateName, VisualStateGroup group, VisualState state, bool useTransitions)
        {
            // Every state change of every ScrollBar comes through here: stateName is the one test
            // that needs no call into XAML, so it goes first.
            if (stateName == "Collapsed" && group?.Name == "ConsciousStates" && group.CurrentState?.Name == "Expanded")
            {
                var parent1 = control.Parent as Grid;
                var parent2 = parent1?.Parent as Grid;
                var parent3 = parent2?.Parent as Border;

                if (parent3 != null)
                {
                    var scrollViewer = VisualTreeHelper.GetParent(parent3) as ScrollViewer;
                    // The ScrollViewer's own indicator storyboards animate IndicatorMode, which sends
                    // the bar here from inside that group's state change. Changing the group's state
                    // from within it leaves XAML's active storyboard list pointing at a removed
                    // storyboard, and the next GoToState on the ScrollViewer reads through it.
                    if (scrollViewer != null && _scrollViewer == null)
                    {
                        _scrollViewer = scrollViewer;
                        _group = group;

                        this.PostOnUIThread(HideIndicators);
                    }
                }
            }

            return base.GoToStateCore(control, templateRoot, stateName, group, state, useTransitions);
        }

        private void HideIndicators()
        {
            var scrollViewer = _scrollViewer;
            var group = _group;

            _scrollViewer = null;
            _group = null;

            // The pointer may have come back onto the bar in the meantime.
            if (group.CurrentState?.Name == "Collapsed")
            {
                GoToState(scrollViewer, "NoIndicator", true);
            }
        }
    }
}
