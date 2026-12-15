//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections.Generic;
using Telegram.Td.Api;
using Telegram.ViewModels.News;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Controls.Cells
{
    /// <summary>
    /// The interests block of For you: a chip per category, the picked ones filled, or Retry when
    /// the categories could not be loaded.
    /// </summary>
    public sealed partial class NewsInterestsCell : StackPanel
    {
        private NewsViewModel _viewModel;
        private IReadOnlyList<NewsfeedInterestCategory> _categories;

        public NewsInterestsCell()
        {
            InitializeComponent();
        }

        /// <summary>
        /// Shows the view model's categories and choice. The chips of the same categories move to
        /// the choice with their fill.
        /// </summary>
        public void UpdateInterests(NewsViewModel viewModel)
        {
            _viewModel = viewModel;

            var categories = viewModel.InterestCategories;
            if (categories != _categories)
            {
                _categories = categories;

                foreach (var child in Chips.Children)
                {
                    if (child is NewsInterestChip chip)
                    {
                        chip.Click -= OnChipClick;
                    }
                }

                Chips.Children.Clear();

                foreach (var category in categories)
                {
                    var chip = new NewsInterestChip(viewModel.ClientService, category);
                    chip.SetChecked(viewModel.IsInterestSelected(category.Id), false);
                    chip.Click += OnChipClick;

                    Chips.Children.Add(chip);
                }
            }
            else
            {
                foreach (var child in Chips.Children)
                {
                    if (child is NewsInterestChip chip)
                    {
                        chip.SetChecked(viewModel.IsInterestSelected(chip.Category.Id), true);
                    }
                }
            }

            RetryButton.Visibility = categories.Count == 0 && viewModel.HasInterestsFailed
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void OnChipClick(object sender, RoutedEventArgs e)
        {
            if (sender is NewsInterestChip chip)
            {
                _viewModel?.ToggleInterest(chip.Category.Id);
            }
        }

        private void Retry_Click(object sender, RoutedEventArgs e)
        {
            _viewModel?.LoadInterests();
        }
    }
}
