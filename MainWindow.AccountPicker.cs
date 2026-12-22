// RL Launcher - MainWindow.AccountPicker.cs
// Copyright (C) 2026 distresss
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace RLLauncher
{
    // The account dropdown, improved for long lists: a search box, pinned and recent sections,
    // and one "..." menu per row (Rename / Delete) instead of two icons. Short lists (a handful
    // of accounts) still look like the plain list they always were.
    public partial class MainWindow
    {
        private ListCollectionView _accountView = null!;
        private string _accountSearch = string.Empty;
        private bool _accountViewRefreshing;
        private string? _accountHighlight;
        private bool _accountKeyboardNav;

        private List<string> _pinnedAccounts = new();
        private List<string> _recentAccounts = new();

        // Used to tell "this click closed the row menu" from "this click opens it" (see Click).
        private DateTime _rowMenuClosedByPressAt = DateTime.MinValue;
        private DateTime _rowMorePressAt = DateTime.MinValue;
        private object? _rowMenuClosedTarget;

        private void InitializeAccountView()
        {
            AccountPickerState.StatusProvider = account => IsAccountConfigured(account) ? null : "Awaiting setup";

            _accountView = new ListCollectionView(_accounts)
            {
                CustomSort = new AccountComparer(),
                Filter = item => item is string name && AccountPickerState.Matches(name)
            };
            _accountView.GroupDescriptions.Add(new PropertyGroupDescription(null, new AccountGroupConverter()));

            AccountList.ItemsSource = _accountView;
        }

        // ---- Pins and recent accounts (kept in launcher-settings.json) --------------------------------
        private bool IsPinned(string account) =>
            _pinnedAccounts.Any(x => string.Equals(x, account, StringComparison.OrdinalIgnoreCase));

        private void TogglePin(string account)
        {
            if (IsPinned(account))
                _pinnedAccounts.RemoveAll(x => string.Equals(x, account, StringComparison.OrdinalIgnoreCase));
            else
                _pinnedAccounts.Add(account);

            TrySaveLauncherSettings();
            RefreshAccountView();
        }

        // Called after a successful launch: that account moves to the front of "Recent".
        private void MarkAccountUsed(string? account)
        {
            if (string.IsNullOrWhiteSpace(account))
                return;

            _recentAccounts.RemoveAll(x => string.Equals(x, account, StringComparison.OrdinalIgnoreCase));
            _recentAccounts.Insert(0, account);
            if (_recentAccounts.Count > 10)
                _recentAccounts.RemoveRange(10, _recentAccounts.Count - 10);

            TrySaveLauncherSettings();
        }

        private void RenameInPickerData(string oldName, string newName)
        {
            foreach (var list in new[] { _pinnedAccounts, _recentAccounts })
            {
                for (var i = 0; i < list.Count; i++)
                {
                    if (string.Equals(list[i], oldName, StringComparison.OrdinalIgnoreCase))
                        list[i] = newName;
                }
            }

            if (string.Equals(_lastAccount, oldName, StringComparison.OrdinalIgnoreCase))
                _lastAccount = newName;

            TrySaveLauncherSettings();
            RefreshAccountView();
        }

        private void ForgetInPickerData(string account)
        {
            if (string.Equals(_lastAccount, account, StringComparison.OrdinalIgnoreCase))
                _lastAccount = null;

            _pinnedAccounts.RemoveAll(x => string.Equals(x, account, StringComparison.OrdinalIgnoreCase));
            _recentAccounts.RemoveAll(x => string.Equals(x, account, StringComparison.OrdinalIgnoreCase));
            TrySaveLauncherSettings();
            RefreshAccountView();
        }

        private void TrySaveLauncherSettings()
        {
            try
            {
                SaveLauncherSettings();
            }
            catch (Exception ex)
            {
                // Pins and recents are a convenience; never interrupt the user over them.
                AppLog.Write("Couldn't save launcher-settings.json", ex);
            }
        }

        // ---- Keeping the list in step with its data ----------------------------------------------------
        private void RefreshAccountView()
        {
            var names = new HashSet<string>(_accounts, StringComparer.OrdinalIgnoreCase);

            var pinnedInOrder = _pinnedAccounts.Where(names.Contains).ToList();
            AccountPickerState.Pinned = new HashSet<string>(pinnedInOrder, StringComparer.OrdinalIgnoreCase);
            AccountPickerState.PinnedIndex = pinnedInOrder
                .Select((account, index) => (account, index))
                .GroupBy(pair => pair.account, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().index, StringComparer.OrdinalIgnoreCase);
            AccountPickerState.Search = _accountSearch.Trim();
            AccountPickerState.TotalCount = _accounts.Count;
            AccountPickerState.Grouped = _accounts.Count > AccountPickerState.GroupingThreshold;
            AccountPickerState.MatchCount = _accounts.Count(AccountPickerState.Matches);

            var recent = _recentAccounts
                .Where(a => names.Contains(a) && !AccountPickerState.Pinned.Contains(a))
                .Take(AccountPickerState.RecentShown)
                .ToList();
            AccountPickerState.RecentIndex = recent
                .Select((account, index) => (account, index))
                .ToDictionary(pair => pair.account, pair => pair.index, StringComparer.OrdinalIgnoreCase);

            // Refreshing rebuilds the list, which drops the selection for a moment. Put it back
            // without the selection handler treating that as the user choosing an account.
            _accountViewRefreshing = true;
            try
            {
                _accountView.Refresh();

                if (_selectedAccount != null && names.Contains(_selectedAccount) &&
                    AccountPickerState.Matches(_selectedAccount))
                    AccountList.SelectedItem = _selectedAccount;
            }
            finally
            {
                _accountViewRefreshing = false;
            }

            AccountSearchPlaceholder.Text = $"Search {_accounts.Count} accounts";
            NoAccountMatchesText.Visibility =
                AccountPickerState.IsSearching && AccountPickerState.MatchCount == 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            SetAccountHighlight(_accountHighlight);
        }

        // Called when the dropdown opens: start clean, and show the search box only for long lists.
        private bool PrepareAccountPanel()
        {
            _accountKeyboardNav = false;
            _accountHighlight = null;
            _accountSearch = string.Empty;
            AccountSearchBox.Text = string.Empty;

            RefreshAccountView();

            var searchable = _accounts.Count > AccountPickerState.GroupingThreshold;
            AccountSearchRow.Visibility = searchable ? Visibility.Visible : Visibility.Collapsed;
            return searchable;
        }

        // ---- Search ------------------------------------------------------------------------------------------
        private void AccountSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _accountSearch = AccountSearchBox.Text;
            AccountSearchPlaceholder.Visibility = _accountSearch.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            AccountSearchClearButton.Visibility = _accountSearch.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

            // While typing, the first result is the one Enter will pick.
            _accountHighlight = null;
            RefreshAccountView();

            if (AccountPickerState.IsSearching)
                SetAccountHighlight(_accountView.Cast<string>().FirstOrDefault());
        }

        private void AccountSearchClearButton_Click(object sender, RoutedEventArgs e)
        {
            AccountSearchBox.Clear();
            AccountSearchBox.Focus();
        }

        private void AccountSearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            var visible = _accountView.Cast<string>().ToList();

            switch (e.Key)
            {
                case Key.Down:
                case Key.Up:
                {
                    if (visible.Count == 0)
                        return;

                    var index = _accountHighlight == null
                        ? -1
                        : visible.FindIndex(x => string.Equals(x, _accountHighlight, StringComparison.OrdinalIgnoreCase));

                    index = e.Key == Key.Down
                        ? Math.Min(visible.Count - 1, index + 1)
                        : Math.Max(0, index - 1);

                    _accountKeyboardNav = true;
                    SetAccountHighlight(visible[index], scrollIntoView: true);
                    e.Handled = true;
                    break;
                }

                case Key.Enter:
                {
                    var target = _accountHighlight != null &&
                                 visible.Any(x => string.Equals(x, _accountHighlight, StringComparison.OrdinalIgnoreCase))
                        ? _accountHighlight
                        : visible.FirstOrDefault();

                    if (target != null)
                        ChooseAccount(target);

                    e.Handled = true;
                    break;
                }

                case Key.Escape:
                    if (AccountSearchBox.Text.Length > 0)
                        AccountSearchBox.Clear();
                    else
                        CloseAccountPanel();

                    e.Handled = true;
                    break;
            }
        }

        // Same effect as clicking the row: select it and close the dropdown.
        private void ChooseAccount(string account)
        {
            if (string.Equals(account, _selectedAccount, StringComparison.OrdinalIgnoreCase))
            {
                CloseAccountPanel();
                return;
            }

            AccountList.SelectedItem = account;
        }

        // The row Enter would pick (or the one moved to with the arrow keys) gets a light background.
        private void SetAccountHighlight(string? account, bool scrollIntoView = false)
        {
            _accountHighlight = account;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                var showing = AccountPickerState.IsSearching || _accountKeyboardNav;

                foreach (var item in EnumerateAccountRows())
                {
                    var isHighlighted = showing && item.DataContext is string name &&
                                        string.Equals(name, _accountHighlight, StringComparison.OrdinalIgnoreCase);
                    item.Tag = isHighlighted ? "kbd" : null;

                    if (isHighlighted && scrollIntoView)
                        item.BringIntoView();
                }
            }), DispatcherPriority.Loaded);
        }

        // ---- Rows ---------------------------------------------------------------------------------------------
        // With sections the list's own container lookup can't see the rows, so walk the visual tree.
        private IEnumerable<ListBoxItem> EnumerateAccountRows()
        {
            var stack = new Stack<DependencyObject>();
            stack.Push(AccountList);

            while (stack.Count > 0)
            {
                var current = stack.Pop();
                var count = VisualTreeHelper.GetChildrenCount(current);
                for (var i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(current, i);
                    if (child is ListBoxItem item)
                        yield return item;
                    else
                        stack.Push(child);
                }
            }
        }

        private ListBoxItem? FindAccountRow(string account) =>
            EnumerateAccountRows().FirstOrDefault(item =>
                item.DataContext is string name && string.Equals(name, account, StringComparison.OrdinalIgnoreCase));

        // Finds the row (and account) a button or a menu item belongs to. A menu item sits in a
        // popup, so it is traced back through the "..." button the menu was opened from.
        private bool TryGetRow(object sender, out ListBoxItem item, out string account)
        {
            DependencyObject? source = sender as DependencyObject;
            if (sender is MenuItem menuItem && menuItem.Parent is ContextMenu menu)
                source = menu.PlacementTarget;

            var found = FindAncestor<ListBoxItem>(source);
            if (found?.DataContext is string name)
            {
                item = found;
                account = name;
                return true;
            }

            item = null!;
            account = string.Empty;
            return false;
        }

        private void PinButton_Click(object sender, RoutedEventArgs e)
        {
            if (TryGetRow(sender, out _, out var account))
                TogglePin(account);
        }

        // ---- Drag a pinned account to reorder the pinned section ----------------------------------------
        private const string DragFormat = "RLLauncher.PinnedAccount";
        private Point _dragStartPoint;
        private string? _dragAccount;

        // Only while the list is showing its normal sections, and only with something to reorder.
        private bool CanReorderPinned =>
            !AccountPickerState.IsSearching && AccountPickerState.Pinned.Count > 1;

        private void AccountList_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragAccount == null)
                return;

            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _dragAccount = null;
                return;
            }

            var position = e.GetPosition(AccountList);
            if (Math.Abs(position.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(position.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            var account = _dragAccount;
            _dragAccount = null;

            try
            {
                DragDrop.DoDragDrop(AccountList, new DataObject(DragFormat, account), DragDropEffects.Move);
            }
            finally
            {
                SetAccountHighlight(_accountHighlight);
            }
        }

        // A press on a pinned row that never became a drag is an ordinary click: choose the account.
        private void AccountList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragAccount == null)
                return;

            var account = _dragAccount;
            _dragAccount = null;

            var row = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (row?.DataContext is string name && string.Equals(name, account, StringComparison.OrdinalIgnoreCase))
            {
                AccountList.SelectedItem = account;
                e.Handled = true;
            }
        }

        private ListBoxItem? PinnedRowUnder(DragEventArgs e)
        {
            var row = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            return row?.DataContext is string name && AccountPickerState.Pinned.Contains(name) ? row : null;
        }

        private void AccountList_DragOver(object sender, DragEventArgs e)
        {
            var target = e.Data.GetDataPresent(DragFormat) ? PinnedRowUnder(e) : null;
            e.Effects = target != null ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;

            // Light up the row the account would take the place of.
            foreach (var item in EnumerateAccountRows())
                item.Tag = ReferenceEquals(item, target) ? "kbd" : null;
        }

        private void AccountList_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (e.Data.GetData(DragFormat) is not string source || PinnedRowUnder(e)?.DataContext is not string target)
                return;

            var from = _pinnedAccounts.FindIndex(x => string.Equals(x, source, StringComparison.OrdinalIgnoreCase));
            var to = _pinnedAccounts.FindIndex(x => string.Equals(x, target, StringComparison.OrdinalIgnoreCase));
            if (from < 0 || to < 0 || from == to)
                return;

            var moved = _pinnedAccounts[from];
            _pinnedAccounts.RemoveAt(from);
            _pinnedAccounts.Insert(to, moved);

            TrySaveLauncherSettings();
            RefreshAccountView();
        }

        // ---- Long names: the full name appears as a tooltip, but only when it is cut off ----------------
        private void NameText_ToolTipOpening(object sender, ToolTipEventArgs e)
        {
            if (sender is not TextBlock block || string.IsNullOrEmpty(block.Text))
            {
                e.Handled = true;
                return;
            }

            var text = new FormattedText(block.Text, CultureInfo.CurrentUICulture, block.FlowDirection,
                new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch),
                block.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(block).PixelsPerDip);

            if (text.WidthIncludingTrailingWhitespace <= block.ActualWidth + 0.5)
                e.Handled = true; // fits: no tooltip
        }

        // ---- The "..." menu on each row -------------------------------------------------------------------
        private void RowMoreButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _rowMorePressAt = DateTime.UtcNow;
        }

        private void RowMenu_Closed(object sender, RoutedEventArgs e)
        {
            if (Mouse.LeftButton == MouseButtonState.Pressed && sender is ContextMenu menu)
            {
                _rowMenuClosedByPressAt = DateTime.UtcNow;
                _rowMenuClosedTarget = menu.PlacementTarget;
            }
        }

        private void RowMoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.ContextMenu is not ContextMenu menu)
                return;

            if (menu.IsOpen)
            {
                menu.IsOpen = false;
                return;
            }

            // The press that closed this button's own menu would otherwise reopen it on release.
            if (_rowMenuClosedByPressAt != DateTime.MinValue &&
                ReferenceEquals(_rowMenuClosedTarget, button) &&
                Math.Abs((_rowMenuClosedByPressAt - _rowMorePressAt).TotalMilliseconds) < 80)
            {
                _rowMenuClosedByPressAt = DateTime.MinValue;
                return;
            }

            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.HorizontalOffset = button.ActualWidth - menu.MinWidth; // right edges line up
            menu.VerticalOffset = 2;
            menu.IsOpen = true;
        }
    }
}
