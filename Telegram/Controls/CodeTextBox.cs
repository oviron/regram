//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Numerics;
using System.Text;
using Telegram.Common;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;

namespace Telegram.Controls
{
    /// <summary>
    /// A digit code drawn as one cell per digit. The text box itself stays the input, transparent
    /// over the cells, so caret, keyboard, IME, paste and accessibility are the system's own.
    /// </summary>
    public partial class CodeTextBox : TextBox
    {
        private StackPanel _cellsPanel;
        private CodeTextBoxCell[] _cells = Array.Empty<CodeTextBoxCell>();

        private string _previousText = string.Empty;
        private int _selectionStart;

        private bool _normalizing;
        private bool _restoreSelection;

        // The red lasts the shake (300 ms) and 150 ms after it; the rejection text, 5 s in all.
        private static readonly TimeSpan _errorDuration = TimeSpan.FromMilliseconds(450);
        private static readonly TimeSpan _rejectedDuration = TimeSpan.FromMilliseconds(5000 - 450);

        private readonly DispatcherTimer _rejectTimer = new();

        public CodeTextBox()
        {
            DefaultStyleKey = typeof(CodeTextBox);

            _rejectTimer.Tick += OnRejectTimerTick;

            TextChanging += OnTextChanging;
            TextChanged += OnTextChanged;
            SelectionChanged += OnSelectionChanged;
            GotFocus += OnFocusChanged;
            LostFocus += OnFocusChanged;

            // The text box handles the pointer itself and places the caret in its invisible text.
            AddHandler(PointerReleasedEvent, new PointerEventHandler(OnPointerReleased), true);
        }

        protected override void OnApplyTemplate()
        {
            _cellsPanel = GetTemplateChild("CellsPanel") as StackPanel;
            _cells = Array.Empty<CodeTextBoxCell>();

            base.OnApplyTemplate();

            UpdateCells();
        }

        /// <summary>
        /// Keeps <paramref name="text"/> to digits and to <paramref name="length"/> of them, with
        /// the caret after the same digits. Typing into a full code overwrites the digit after the
        /// caret, and pasting a whole code replaces what was there.
        /// </summary>
        internal static string Normalize(string previous, string text, int caret, int length, out int newCaret)
        {
            var builder = new StringBuilder(text.Length);
            newCaret = 0;

            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] is >= '0' and <= '9')
                {
                    builder.Append(text[i]);

                    if (i < caret)
                    {
                        newCaret++;
                    }
                }
            }

            if (length > 0 && builder.Length > length)
            {
                var inserted = builder.Length - previous.Length;
                if (inserted >= length)
                {
                    var start = Math.Max(0, newCaret - inserted);

                    newCaret = length;
                    return builder.ToString(start, length);
                }

                var overflow = builder.Length - length;
                builder.Remove(newCaret, Math.Min(overflow, builder.Length - newCaret));
                builder.Length = length;

                newCaret = Math.Min(newCaret, length);
            }

            return builder.ToString();
        }

        private void OnTextChanging(TextBox sender, TextBoxTextChangingEventArgs args)
        {
            if (_normalizing)
            {
                return;
            }

            var text = Text;
            var normalized = Normalize(_previousText, text, SelectionStart, CodeLength, out _selectionStart);

            if (normalized != _previousText)
            {
                _rejectTimer.Stop();
                HasError = false;
                IsRejected = false;
            }

            _previousText = normalized;

            if (normalized != text)
            {
                _normalizing = true;
                _restoreSelection = true;

                Text = normalized;
                SelectionStart = _selectionStart;

                _normalizing = false;
            }

            UpdateCells();
        }

        /// <summary>
        /// Shows that the code was wrong: the cells empty and turn red while the box shakes, the
        /// red fades right after, and <see cref="IsRejected"/> holds until the next edit or 5 s.
        /// </summary>
        public void Reject()
        {
            // Emptied first, with the previous text already empty, so that OnTextChanging does
            // not read the clearing as an edit and take the error straight back.
            _previousText = string.Empty;
            Text = string.Empty;

            HasError = true;
            IsRejected = true;

            Focus(FocusState.Keyboard);
            VisualUtilities.ShakeView(this);

            _rejectTimer.Stop();
            _rejectTimer.Interval = _errorDuration;
            _rejectTimer.Start();
        }

        private void OnRejectTimerTick(object sender, object e)
        {
            if (HasError)
            {
                HasError = false;
                _rejectTimer.Interval = _rejectedDuration;
            }
            else
            {
                _rejectTimer.Stop();
                IsRejected = false;
            }
        }

        private void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_restoreSelection)
            {
                _restoreSelection = false;
                SelectionStart = _selectionStart;
            }
        }

        private void OnSelectionChanged(object sender, RoutedEventArgs e)
        {
            UpdateCellStates();
        }

        private void OnFocusChanged(object sender, RoutedEventArgs e)
        {
            UpdateCellStates();
        }

        private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (_cellsPanel == null || _cells.Length == 0 || SelectionLength > 0)
            {
                return;
            }

            var pitch = _cells[0].ActualWidth + _cellsPanel.Spacing;
            if (pitch <= 0)
            {
                return;
            }

            var x = e.GetCurrentPoint(_cellsPanel).Position.X;
            var index = Math.Clamp((int)(x / pitch), 0, _cells.Length - 1);

            SelectionStart = Math.Min(index, Text.Length);
        }

        private void UpdateCells()
        {
            if (_cellsPanel == null)
            {
                return;
            }

            var text = _previousText;
            var count = CodeLength > 0
                ? CodeLength
                : text.Length + 1;

            if (_cells.Length != count)
            {
                var cells = new CodeTextBoxCell[count];

                for (int i = 0; i < count; i++)
                {
                    if (i < _cells.Length)
                    {
                        cells[i] = _cells[i];
                    }
                    else
                    {
                        cells[i] = new CodeTextBoxCell();
                        _cellsPanel.Children.Add(cells[i]);
                    }
                }

                for (int i = _cells.Length - 1; i >= count; i--)
                {
                    _cellsPanel.Children.RemoveAt(i);
                }

                _cells = cells;
            }

            for (int i = 0; i < _cells.Length; i++)
            {
                _cells[i].SetDigit(i < text.Length ? text[i] : '\0');
            }

            UpdateCellStates();
        }

        private void UpdateCellStates()
        {
            var focused = FocusState != FocusState.Unfocused;
            var start = SelectionStart;
            var length = SelectionLength;

            if (length == 0)
            {
                start = Math.Min(start, _cells.Length - 1);
                length = 1;
            }

            for (int i = 0; i < _cells.Length; i++)
            {
                if (HasError)
                {
                    _cells[i].SetState("Error");
                }
                else if (focused && i >= start && i < start + length)
                {
                    _cells[i].SetState("Focused");
                }
                else
                {
                    _cells[i].SetState("Normal");
                }
            }
        }

        #region CodeLength

        public int CodeLength
        {
            get { return (int)GetValue(CodeLengthProperty); }
            set { SetValue(CodeLengthProperty, value); }
        }

        public static readonly DependencyProperty CodeLengthProperty =
            DependencyProperty.Register("CodeLength", typeof(int), typeof(CodeTextBox), new PropertyMetadata(0, OnCodeLengthChanged));

        private static void OnCodeLengthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((CodeTextBox)d).UpdateCells();
        }

        #endregion

        #region HasError

        public bool HasError
        {
            get { return (bool)GetValue(HasErrorProperty); }
            set { SetValue(HasErrorProperty, value); }
        }

        public static readonly DependencyProperty HasErrorProperty =
            DependencyProperty.Register("HasError", typeof(bool), typeof(CodeTextBox), new PropertyMetadata(false, OnHasErrorChanged));

        private static void OnHasErrorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((CodeTextBox)d).UpdateCellStates();
        }

        #endregion

        #region IsRejected

        /// <summary>
        /// Whether the code was just rejected, for the page's "wrong code" text. Set by
        /// <see cref="Reject"/>.
        /// </summary>
        public bool IsRejected
        {
            get { return (bool)GetValue(IsRejectedProperty); }
            private set { SetValue(IsRejectedProperty, value); }
        }

        public static readonly DependencyProperty IsRejectedProperty =
            DependencyProperty.Register("IsRejected", typeof(bool), typeof(CodeTextBox), new PropertyMetadata(false));

        #endregion
    }

    public partial class CodeTextBoxCell : Control
    {
        private FrameworkElement _root;
        private TextBlock _presenter;
        private TextBlock _exitPresenter;

        private char _digit;
        private string _state = "Normal";

        public CodeTextBoxCell()
        {
            DefaultStyleKey = typeof(CodeTextBoxCell);
        }

        protected override void OnApplyTemplate()
        {
            _root = GetTemplateChild("RootGrid") as FrameworkElement;
            _presenter = GetTemplateChild("Presenter") as TextBlock;
            _exitPresenter = GetTemplateChild("ExitPresenter") as TextBlock;

            if (_presenter != null)
            {
                _presenter.Text = _digit == '\0' ? string.Empty : _digit.ToString();
                ElementCompositionPreview.SetIsTranslationEnabled(_presenter, true);
            }

            VisualStateManager.GoToState(this, _state, false);
        }

        public void SetState(string state)
        {
            if (_state != state)
            {
                _state = state;
                VisualStateManager.GoToState(this, state, true);
            }
        }

        public void SetDigit(char digit)
        {
            if (_digit == digit)
            {
                return;
            }

            var previous = _digit;
            _digit = digit;

            if (_presenter == null || _exitPresenter == null || _root == null)
            {
                return;
            }

            _presenter.Text = digit == '\0' ? string.Empty : digit.ToString();

            // A digit typed into an empty cell rises from the bottom edge; one that replaces
            // another grows in while the old one shrinks out; a deleted one only shrinks out.
            var root = ElementComposition.GetElementVisual(_root);
            root.Clip ??= root.Compositor.CreateInsetClip(1, 1, 1, 1);

            if (previous != '\0')
            {
                _exitPresenter.Text = previous.ToString();
                AnimateScale(_exitPresenter, 1, 0, 220);
            }

            if (digit == '\0')
            {
                return;
            }

            var visual = ElementComposition.GetElementVisual(_presenter);

            // A cell can change again before its last animation ends: what runs now starts from
            // rest, not from wherever the previous one was stopped.
            visual.StopAnimation("Translation");
            visual.StopAnimation("Scale");
            visual.StopAnimation("Opacity");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            visual.Scale = Vector3.One;
            visual.Opacity = 1;

            if (previous == '\0')
            {
                var compositor = visual.Compositor;

                var translation = compositor.CreateVector3KeyFrameAnimation();
                translation.InsertKeyFrame(0, new Vector3(0, (float)_root.ActualHeight, 0));
                translation.InsertKeyFrame(1, Vector3.Zero, compositor.CreateCubicBezierEasingFunction(new Vector2(0.34f, 1.56f), new Vector2(0.64f, 1)));
                translation.Duration = TimeSpan.FromMilliseconds(350);

                visual.StartAnimation("Translation", translation);
            }
            else
            {
                AnimateScale(_presenter, 0, 1, 220);
            }
        }

        private static void AnimateScale(TextBlock presenter, float from, float to, int duration)
        {
            var visual = ElementComposition.GetElementVisual(presenter);
            var compositor = visual.Compositor;

            visual.CenterPoint = new Vector3(presenter.ActualSize / 2, 0);

            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0, new Vector3(0.5f + from * 0.5f));
            scale.InsertKeyFrame(1, new Vector3(0.5f + to * 0.5f));
            scale.Duration = TimeSpan.FromMilliseconds(duration);

            var opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0, from);
            opacity.InsertKeyFrame(1, to);
            opacity.Duration = TimeSpan.FromMilliseconds(duration);

            visual.StartAnimation("Scale", scale);
            visual.StartAnimation("Opacity", opacity);
        }
    }
}
