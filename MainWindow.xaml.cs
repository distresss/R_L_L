// RL Launcher - MainWindow.xaml.cs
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

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using RLLauncher.GameMods;

namespace RLLauncher
{
    public partial class MainWindow : Window
    {
        private readonly ObservableCollection<string> _accounts = new();
        private readonly HashSet<string> _pendingAccounts = new(StringComparer.OrdinalIgnoreCase);
        private string? _selectedAccount;
        private string? _renamingAccount;
        private string? _pendingDeleteAccount;
        private bool _updatingBakkesModCheckbox;
        private string? _bakkesModPath;
        private readonly string _launcherSettingsPath;
        private DispatcherTimer? _accountScrollTimer;
        private double _accountScrollAnimationStart;
        private double _accountScrollAnimationTarget;
        private DateTime _accountScrollAnimationStarted;
        private int _accountScrollAnimationDuration = 120;

        private readonly string _accountsDirectory =
            Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

        private string? _lastAccount;
        private bool _restoringSelection;

        private bool _accountPanelOpen;
        private bool _isAnimatingPanel;
        private int _panelAnimationVersion;
        private bool _addFullScreen; // true while the add-account card is open

        private const double CollapsedWindowHeight = 406;

        public MainWindow()
        {
            InitializeComponent();
            _launcherSettingsPath = Path.Combine(_accountsDirectory, "launcher-settings.json");
            InitializeAccountView();
            Loaded += MainWindow_Loaded;
            LaunchButton.IsEnabledChanged += LaunchButton_IsEnabledChanged;
            PreviewMouseDown += MainWindow_PreviewMouseDown;
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            LoadLauncherSettings();
            RefreshAccounts();
            UpdateBakkesModState();
        }

        private sealed class LauncherSettings
        {
            public string? BakkesModPath { get; set; }
            public List<string>? PinnedAccounts { get; set; }
            public List<string>? RecentAccounts { get; set; }
            public string? LastAccount { get; set; }
        }

        private bool TryReadLauncherSettings(string path, out LauncherSettings? settings)
        {
            settings = null;
            try
            {
                if (!File.Exists(path))
                    return false;

                settings = JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(path));
                return settings != null;
            }
            catch (Exception ex)
            {
                AppLog.Write($"Couldn't read {Path.GetFileName(path)}", ex);
                return false;
            }
        }

        private static List<string> CleanNameList(List<string>? names) =>
            (names ?? new List<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        private void ApplyLauncherSettings(LauncherSettings settings)
        {
            _bakkesModPath = string.IsNullOrWhiteSpace(settings.BakkesModPath) ? null : settings.BakkesModPath;
            _pinnedAccounts = CleanNameList(settings.PinnedAccounts);
            _recentAccounts = CleanNameList(settings.RecentAccounts);
            _lastAccount = string.IsNullOrWhiteSpace(settings.LastAccount) ? null : settings.LastAccount;
        }

        private void LoadLauncherSettings()
        {
            var backupPath = _launcherSettingsPath + ".bak";

            if (File.Exists(_launcherSettingsPath))
            {
                if (TryReadLauncherSettings(_launcherSettingsPath, out var settings))
                {
                    ApplyLauncherSettings(settings!);
                    return;
                }

                // The file is damaged (for example the PC lost power while it was being written).
                // Keep a copy of it, and go back to the last good copy if there is one.
                AppLog.Write("launcher-settings.json is damaged.");
                try { File.Copy(_launcherSettingsPath, _launcherSettingsPath + ".damaged", overwrite: true); }
                catch { /* best effort */ }

                if (TryReadLauncherSettings(backupPath, out var backup))
                {
                    ApplyLauncherSettings(backup!);
                    AppLog.Write("Settings restored from launcher-settings.json.bak.");
                    TrySaveLauncherSettings();
                    return;
                }

                _bakkesModPath = null;
                _pinnedAccounts = new List<string>();
                _recentAccounts = new List<string>();
                _lastAccount = null;
                AppLog.Write("Settings reset to defaults.");
                MessageBox.Show(this,
                    "The launcher's settings file was damaged and couldn't be read, so your pinned and " +
                    "recent accounts and the BakkesMod path were reset.\n\nThe damaged file was kept as " +
                    "launcher-settings.json.damaged next to the launcher.",
                    "RL Launcher", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            // One-time migration from older builds that stored the shared path
            // inside an account file. This value is global and is NOT an account.
            foreach (var account in GetDiskAccounts())
            {
                try
                {
                    var config = LoadAccountConfig(account);
                    var path = config["bakkesmod_path"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        _bakkesModPath = path;
                        SaveLauncherSettings();
                        break;
                    }
                }
                catch
                {
                    // Ignore malformed/unrelated account files during migration.
                }
            }
        }

        private void SaveLauncherSettings()
        {
            var settings = new LauncherSettings
            {
                BakkesModPath = _bakkesModPath,
                PinnedAccounts = _pinnedAccounts,
                RecentAccounts = _recentAccounts,
                LastAccount = _lastAccount
            };
            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });

            // Write to a temporary file first and swap it in, so a crash or power cut while saving
            // can never leave a half-written settings file. The previous good file is kept as .bak.
            var tempPath = _launcherSettingsPath + ".tmp";
            File.WriteAllText(tempPath, json);
            if (JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(tempPath)) == null)
                throw new InvalidDataException("The settings file didn't read back correctly.");

            if (TryReadLauncherSettings(_launcherSettingsPath, out _))
            {
                try { File.Copy(_launcherSettingsPath, _launcherSettingsPath + ".bak", overwrite: true); }
                catch { /* the backup is a bonus */ }
            }

            File.Move(tempPath, _launcherSettingsPath, overwrite: true);
        }

        private JsonObject LoadAccountConfig(string account)
        {
            var path = Path.Combine(_accountsDirectory, account + ".json");

            if (!File.Exists(path))
                return new JsonObject();

            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text))
                return new JsonObject();

            return JsonNode.Parse(text) as JsonObject
                   ?? throw new InvalidDataException("The account configuration is not a JSON object.");
        }

        private void SaveAccountConfig(string account, JsonObject config)
        {
            var path = Path.Combine(_accountsDirectory, account + ".json");
            var json = config.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json);
        }

        private bool GetAccountBakkesModEnabled(string account)
        {
            try
            {
                var config = LoadAccountConfig(account);
                return config["bakkesmod_enabled"]?.GetValue<bool>() ?? false;
            }
            catch
            {
                return false;
            }
        }

        private static string? GetRocketLeaguePath(JsonObject config)
        {
            return config["rocket_league_path"]?.GetValue<string>();
        }

        private bool IsAccountConfigured(string account)
        {
            try
            {
                var configPath = Path.Combine(_accountsDirectory, account + ".json");
                if (!File.Exists(configPath))
                    return false;

                var config = LoadAccountConfig(account);
                var rocketLeaguePath = GetRocketLeaguePath(config);
                var epicToken = config["epic_token"]?.GetValue<string>();

                // Slipstream needs both the game executable path and the saved
                // authentication token to launch an existing account. An account
                // file may exist while still being incomplete and awaiting setup.
                return !string.IsNullOrWhiteSpace(rocketLeaguePath) &&
                       !string.IsNullOrWhiteSpace(epicToken);
            }
            catch
            {
                return false;
            }
        }

        private static void SetRocketLeagueExe(JsonObject config, bool bakkesEnabled)
        {
            var currentPath = GetRocketLeaguePath(config);
            if (string.IsNullOrWhiteSpace(currentPath))
                return;

            var fileName = Path.GetFileName(currentPath);
            if (!string.Equals(fileName, "RocketLeague_EAC.exe", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(fileName, "RocketLeague.exe", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var directory = Path.GetDirectoryName(currentPath);
            if (string.IsNullOrWhiteSpace(directory))
                return;

            var targetName = bakkesEnabled ? "RocketLeague.exe" : "RocketLeague_EAC.exe";
            config["rocket_league_path"] = Path.Combine(directory, targetName);
        }

        private void SetAccountBakkesModState(string account, bool enabled)
        {
            var config = LoadAccountConfig(account);

            if (enabled)
            {
                if (!IsBakkesModPathValid())
                    throw new InvalidOperationException("BakkesMod.exe could not be found at the saved location.");

                SetRocketLeagueExe(config, bakkesEnabled: true);

                config["bakkesmod_enabled"] = true;
                config["bakkesmod_path"] = _bakkesModPath;
                config["bakkesmod_launch_delay"] = 5;
                config["bakkesmod_setup_declined"] = false;
            }
            else
            {
                // Disable BakkesMod only for this account. The app-level
                // launcher-settings.json retains the installation path so the
                // next account does not have to select it again.
                SetRocketLeagueExe(config, bakkesEnabled: false);

                config["bakkesmod_enabled"] = false;
                config["bakkesmod_setup_declined"] = true;
                config.Remove("bakkesmod_path");
                config.Remove("bakkesmod_launch_delay");
            }

            SaveAccountConfig(account, config);
        }

        private void SeedNewAccountBakkesModState(string account)
        {
            try
            {
                var config = LoadAccountConfig(account);

                // A newly created account must start with BakkesMod disabled.
                // Do not copy the shared installation path into every account.
                config["bakkesmod_enabled"] = false;
                config["bakkesmod_setup_declined"] = true;
                config.Remove("bakkesmod_path");
                config.Remove("bakkesmod_launch_delay");

                SetRocketLeagueExe(config, bakkesEnabled: false);
                SaveAccountConfig(account, config);
            }
            catch (Exception ex)
            {
                AppLog.Write("SeedNewAccountBakkesModState", ex);
                MessageBox.Show(this, $"Unable to prepare the account: {ex.Message}",
                    "Account setup failed", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private bool IsBakkesModPathValid()
        {
            return !string.IsNullOrWhiteSpace(_bakkesModPath) &&
                   File.Exists(_bakkesModPath) &&
                   string.Equals(Path.GetFileName(_bakkesModPath), "BakkesMod.exe", StringComparison.OrdinalIgnoreCase);
        }

        private bool ChooseBakkesModPath()
        {
            var dialog = new OpenFileDialog
            {
                Title = "Select BakkesMod.exe",
                Filter = "BakkesMod executable (BakkesMod.exe)|BakkesMod.exe",
                CheckFileExists = true,
                Multiselect = false
            };

            if (!string.IsNullOrWhiteSpace(_bakkesModPath) &&
                File.Exists(_bakkesModPath) &&
                Path.GetDirectoryName(_bakkesModPath) is string directory)
            {
                dialog.InitialDirectory = directory;
            }

            if (dialog.ShowDialog(this) != true)
                return false;

            if (!string.Equals(Path.GetFileName(dialog.FileName), "BakkesMod.exe", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this,
                    "Please select the BakkesMod.exe application.",
                    "Invalid BakkesMod file",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return false;
            }

            _bakkesModPath = dialog.FileName;
            SaveLauncherSettings();
            return true;
        }

        private void NormalizeSelectedAccountIfBakkesModPathIsMissing()
        {
            if (string.IsNullOrWhiteSpace(_selectedAccount) ||
                IsBakkesModPathValid() ||
                !GetAccountBakkesModEnabled(_selectedAccount))
            {
                return;
            }

            try
            {
                var config = LoadAccountConfig(_selectedAccount);

                // The remembered BakkesMod executable disappeared. Fail safe:
                // disable this account and return it to the EAC executable.
                SetRocketLeagueExe(config, bakkesEnabled: false);
                config["bakkesmod_enabled"] = false;
                config["bakkesmod_setup_declined"] = true;
                config.Remove("bakkesmod_path");
                config.Remove("bakkesmod_launch_delay");

                SaveAccountConfig(_selectedAccount, config);
            }
            catch
            {
                // The UI still reports the account as disabled below.
            }
        }

        private void UpdateBakkesModState()
        {
            if (_selectedAccount == null)
            {
                _updatingBakkesModCheckbox = true;
                BakkesModCheckBox.IsChecked = false;
                BakkesModCheckBox.IsEnabled = false;
                _updatingBakkesModCheckbox = false;
                return;
            }

            NormalizeSelectedAccountIfBakkesModPathIsMissing();

            _updatingBakkesModCheckbox = true;
            BakkesModCheckBox.IsEnabled = true;
            BakkesModCheckBox.IsChecked = GetAccountBakkesModEnabled(_selectedAccount);
            _updatingBakkesModCheckbox = false;
        }

        private void BakkesModCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_updatingBakkesModCheckbox || string.IsNullOrWhiteSpace(_selectedAccount))
                return;

            var account = _selectedAccount;
            var enable = BakkesModCheckBox.IsChecked == true;

            if (enable && !IsBakkesModPathValid())
            {
                if (!ChooseBakkesModPath())
                {
                    _updatingBakkesModCheckbox = true;
                    BakkesModCheckBox.IsChecked = false;
                    _updatingBakkesModCheckbox = false;
                    return;
                }
            }

            try
            {
                SetAccountBakkesModState(account, enable);
            }
            catch (Exception ex)
            {
                AppLog.Write("BakkesModCheckBox_Changed", ex);
                _updatingBakkesModCheckbox = true;
                BakkesModCheckBox.IsChecked = !enable;
                _updatingBakkesModCheckbox = false;

                MessageBox.Show(this, $"Unable to update BakkesMod for this account: {ex.Message}",
                    "BakkesMod", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private List<string> GetDiskAccounts()
        {
            if (!Directory.Exists(_accountsDirectory))
                return new List<string>();

            return Directory.EnumerateFiles(_accountsDirectory, "*.json")
                .Select(Path.GetFileName)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Where(x => !string.Equals(x, "config.json", StringComparison.OrdinalIgnoreCase))
                .Where(x => !string.Equals(x, "launcher-settings.json", StringComparison.OrdinalIgnoreCase))
                .Where(x => !x!.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase))
                .Where(x => !x!.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
                .Select(x => Path.GetFileNameWithoutExtension(x!))
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private void RefreshAccounts()
        {
            try
            {
                var previous = _selectedAccount;
                var diskAccounts = GetDiskAccounts();

                foreach (var diskAccount in diskAccounts)
                    _pendingAccounts.Remove(diskAccount);

                var allAccounts = diskAccounts
                    .Concat(_pendingAccounts)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var accountSet = new HashSet<string>(allAccounts, StringComparer.OrdinalIgnoreCase);

                for (var i = _accounts.Count - 1; i >= 0; i--)
                {
                    if (!accountSet.Contains(_accounts[i]))
                        _accounts.RemoveAt(i);
                }

                foreach (var account in allAccounts)
                {
                    if (_accounts.Contains(account))
                        continue;

                    var insertIndex = 0;
                    while (insertIndex < _accounts.Count &&
                           string.Compare(_accounts[insertIndex], account, StringComparison.OrdinalIgnoreCase) < 0)
                        insertIndex++;

                    _accounts.Insert(insertIndex, account);
                }

                // Selecting here is not the user choosing an account, so it isn't saved as "last account".
                _restoringSelection = true;
                try
                {
                    var last = _lastAccount == null
                        ? null
                        : _accounts.FirstOrDefault(x => string.Equals(x, _lastAccount, StringComparison.OrdinalIgnoreCase));

                    if (!string.IsNullOrWhiteSpace(previous) && _accounts.Contains(previous))
                        AccountList.SelectedItem = previous;
                    else if (last != null)
                        AccountList.SelectedItem = last;
                    else if (_accounts.Count > 0)
                        AccountList.SelectedItem = _accounts[0];
                    else
                        AccountList.SelectedItem = null;
                }
                finally
                {
                    _restoringSelection = false;
                }

                UpdateSelectionText();
                LaunchButton.IsEnabled = _selectedAccount != null;
                EmptyAccountsText.Visibility = _accounts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                RefreshAccountView();
            }
            catch (Exception ex)
            {
                AppLog.Write("RefreshAccounts", ex);
                _accounts.Clear();
                _selectedAccount = null;
                AccountList.SelectedItem = null;
                UpdateSelectionText("Unable to load accounts", "Check the launcher folder and try again.");
                LaunchButton.IsEnabled = false;
                EmptyAccountsText.Visibility = Visibility.Visible;

                if (IsLoaded)
                {
                    MessageBox.Show(this, $"Unable to refresh accounts: {ex.Message}",
                        "Refresh failed", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        private void UpdateSelectionText(string? titleOverride = null, string? subtextOverride = null)
        {
            if (!string.IsNullOrWhiteSpace(titleOverride))
            {
                SelectedAccountText.Text = titleOverride;
                SelectedAccountSubtext.Text = subtextOverride ?? string.Empty;
                return;
            }

            if (_accounts.Count == 0)
            {
                SelectedAccountText.Text = "No accounts found";
                SelectedAccountSubtext.Text = "No accounts are currently available.";
            }
            else if (string.IsNullOrWhiteSpace(_selectedAccount))
            {
                SelectedAccountText.Text = "Select an account";
                SelectedAccountSubtext.Text = "Choose an account to continue.";
            }
            else
            {
                SelectedAccountText.Text = _selectedAccount;
                SelectedAccountSubtext.Text = IsAccountConfigured(_selectedAccount)
                    ? "Selected account"
                    : "Awaiting setup";
            }

            if (IsLoaded)
                UpdateBakkesModState();
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            CloseAllEditingSurfaces();
            RefreshAccounts();
        }

        private void MainWindow_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            var source = e.OriginalSource as DependencyObject;

            // A click on anything belonging to the open surface must be allowed to
            // reach the control itself.  In particular, the edit/delete buttons are
            // inside the ListBoxItem and must never be treated as click-away.
            var insideAccountSurface = IsInside(source, AccountPanel) ||
                                       IsInside(source, AccountList) ||
                                       FindAncestor<ListBoxItem>(source) != null;
            var insideAddSurface = IsInside(source, AddFullScreenCard) ||
                                   IsInside(source, AddButton);
            var insideRenameSurface = _renamingAccount != null && IsInsideRenamingItem(source);

            if (_renamingAccount != null && !insideRenameSurface)
            {
                CancelRename();
            }

            if (_accountPanelOpen && !insideAccountSurface && !IsInside(source, AccountSelectorButton))
            {
                // Click-away uses the exact same animated close path as clicking the
                // selector button a second time.
                CloseAccountPanel();
            }

            if (_addFullScreen && !insideAddSurface)
            {
                // Preserve the text, but close the currently visible add surface using
                // its normal animated collapse rather than an instant visibility swap.
                CollapseAddViewsAnimated();
            }
        }

        private static bool IsInside(DependencyObject? source, DependencyObject target)
        {
            if (source == null)
                return false;

            var current = source;
            while (current != null)
            {
                if (ReferenceEquals(current, target))
                    return true;

                if (current is Visual || current is Visual3D)
                    current = VisualTreeHelper.GetParent(current);
                else if (current is FrameworkContentElement contentElement)
                    current = contentElement.Parent;
                else
                    current = null;
            }

            return false;
        }

        private bool IsInsideRenamingItem(DependencyObject? source)
        {
            if (source == null)
                return false;

            var item = FindAncestor<ListBoxItem>(source);
            return item != null && string.Equals(item.DataContext as string, _renamingAccount, StringComparison.OrdinalIgnoreCase);
        }

        private static T? FindVisualChild<T>(DependencyObject? parent) where T : DependencyObject
        {
            if (parent == null)
                return null;

            var childCount = VisualTreeHelper.GetChildrenCount(parent);
            for (var i = 0; i < childCount; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T match)
                    return match;

                var descendant = FindVisualChild<T>(child);
                if (descendant != null)
                    return descendant;
            }

            return null;
        }

        private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
        {
            var current = source;
            while (current != null)
            {
                if (current is T match)
                    return match;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        private void AddButton_Click(object sender, RoutedEventArgs e)
        {
            CloseNameChangerPanelsImmediate();
            CancelRename();
            CloseAccountPanelImmediate();

            if (_addFullScreen)
                CollapseAddViewsAnimated();
            else
                OpenAddPanel();
        }

        private void OpenAddPanel()
        {
            _addFullScreen = true;

            FullAddTextBox.Text = string.Empty;
            UpdateAddNameValidation();

            AddFullScreenPanel.BeginAnimation(OpacityProperty, null);
            AddFullScreenPanel.Visibility = Visibility.Visible;
            AddFullScreenPanel.Opacity = 0;

            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            AddFullScreenPanel.BeginAnimation(OpacityProperty, fade);

            FullAddTextBox.Focus();
        }

        private void CollapseAddViewsAnimated()
        {
            if (!_addFullScreen)
                return;

            _addFullScreen = false;

            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            fade.Completed += (_, _) =>
            {
                // Don't hide it if it was reopened while fading out.
                if (_addFullScreen)
                    return;

                AddFullScreenPanel.Visibility = Visibility.Collapsed;
                AddFullScreenPanel.Opacity = 0;
                FullAddTextBox.Text = string.Empty;
            };
            AddFullScreenPanel.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        }

        private void CollapseAllAddViews()
        {
            if (!_addFullScreen)
                return;

            _addFullScreen = false;

            AddFullScreenPanel.BeginAnimation(OpacityProperty, null);
            AddFullScreenPanel.Visibility = Visibility.Collapsed;
            AddFullScreenPanel.Opacity = 0;
            FullAddTextBox.Text = string.Empty;
        }

        private void CancelAddButton_Click(object sender, RoutedEventArgs e)
        {
            CollapseAddViewsAnimated();
        }

        // ---- Account name checking -------------------------------------------------------------
        // The name becomes the account's file name (<name>.json), so only names that are valid
        // Windows file names are accepted; anything else shows a cross and a short reason.
        private enum AccountNameCheck
        {
            Empty,
            Ok,
            InvalidCharacters,
            ReservedName,
            Duplicate
        }

        private const int MaxAccountNameLength = 40;

        private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        // Plain ASCII only: a-z, A-Z, 0-9, space, hyphen and underscore. Everything else
        // (symbols, accents, emoji, ...) is rejected so the file name can never cause trouble.
        private static bool IsAllowedAccountNameChar(char c) =>
            (c >= 'a' && c <= 'z') ||
            (c >= 'A' && c <= 'Z') ||
            (c >= '0' && c <= '9') ||
            c == ' ' || c == '-' || c == '_';

        // Spaces around the name are ignored (trimmed), so the name that is checked here is the
        // same trimmed name that gets used.
        private AccountNameCheck CheckAccountName(string name, out string hint, string? renamingFrom = null)
        {
            hint = string.Empty;
            name = name.Trim();

            if (name.Length == 0)
                return AccountNameCheck.Empty;

            if (name.Length > MaxAccountNameLength || !name.All(IsAllowedAccountNameChar))
            {
                hint = $"Letters, numbers, spaces, - and _ only (max {MaxAccountNameLength}).";
                return AccountNameCheck.InvalidCharacters;
            }

            if (ReservedWindowsNames.Contains(name))
            {
                hint = "That name is reserved by Windows.";
                return AccountNameCheck.ReservedName;
            }

            if (_accounts.Any(x => !string.Equals(x, renamingFrom, StringComparison.OrdinalIgnoreCase) &&
                                   string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
            {
                hint = "An account with this name already exists.";
                return AccountNameCheck.Duplicate;
            }

            return AccountNameCheck.Ok;
        }

        private void UpdateAddNameValidation()
        {
            if (AddConfirmButton == null || NameStatusIcon == null)
                return;

            var state = CheckAccountName(FullAddTextBox.Text, out var hint);
            var good = state == AccountNameCheck.Ok;
            var neutral = state == AccountNameCheck.Empty || good;

            AddConfirmButton.IsEnabled = good;
            AddNameHint.Text = hint;
            AddNameFieldBorder.BorderBrush = (Brush)FindResource(neutral ? "BorderHoverBrush" : "InvalidBrush");

            if (state == AccountNameCheck.Empty)
            {
                NameStatusIcon.Visibility = Visibility.Collapsed;
            }
            else
            {
                NameStatusIcon.Data = Geometry.Parse(good
                    ? "M 3.5,9.5 L 7,13 L 14.5,5"
                    : "M 4.5,4.5 L 13.5,13.5 M 13.5,4.5 L 4.5,13.5");
                NameStatusIcon.Visibility = Visibility.Visible;
            }
        }

        private void FullAddTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateAddNameValidation();
        }

        private void ConfirmAddButton_Click(object sender, RoutedEventArgs e)
        {
            ConfirmNewAccount();
        }

        private void FullAddTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ConfirmNewAccount();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CollapseAddViewsAnimated();
                e.Handled = true;
            }
        }

        private void ConfirmNewAccount()
        {
            // Only a name that passed every check is ever turned into an account file.
            var name = FullAddTextBox.Text.Trim();
            if (CheckAccountName(name, out _) != AccountNameCheck.Ok)
                return;

            var isNewAccount = true;

            _pendingAccounts.Add(name);
            _selectedAccount = name;

            // Create a minimal config now so a genuinely new account inherits the
            // shared BakkesMod path and does not trigger the old setup prompt.
            if (isNewAccount)
                SeedNewAccountBakkesModState(name);

            if (!_accounts.Contains(name))
            {
                var insertIndex = 0;
                while (insertIndex < _accounts.Count &&
                       string.Compare(_accounts[insertIndex], name, StringComparison.OrdinalIgnoreCase) < 0)
                    insertIndex++;
                _accounts.Insert(insertIndex, name);
            }

            AccountList.SelectedItem = name;
            UpdateSelectionText();
            LaunchButton.IsEnabled = true;

            // Successful creation always returns to normal mode, as requested.
            CollapseAllAddViews();
            RefreshAccounts();
            AccountList.SelectedItem = name;
            _selectedAccount = name;
            UpdateSelectionText();
            LaunchButton.IsEnabled = true;
        }

        private void AccountSelectorButton_Click(object sender, RoutedEventArgs e)
        {
            CancelRename();

            if (_isAnimatingPanel)
                return;

            if (_accountPanelOpen)
                CloseAccountPanel();
            else
                OpenAccountPanel();
        }

        private void OpenAccountPanel()
        {
            CollapseAllAddViews();
            _accountPanelOpen = true;
            _isAnimatingPanel = true;

            ChevronPath.RenderTransformOrigin = new Point(0.5, 0.5);
            ChevronPath.RenderTransform = new RotateTransform(180);

            if (_accounts.Count == 0)
                EmptyAccountsText.Visibility = Visibility.Visible;

            // The BakkesMod control is only useful while the account selector is
            // closed. Hide it as the dropdown opens so the selector remains the
            // focus of the expanded state instead of leaving an unrelated control
            // between the selected account and the list.
            AnimateBakkesModPanel(false);

            // Long lists get a search box and a fixed-height list; short lists keep their old size.
            var searchable = PrepareAccountPanel();
            var panelHeight = _accounts.Count == 0
                ? 76
                : searchable
                    ? 44 + 230
                    : Math.Min(190, Math.Max(70, _accounts.Count * 48 + 10));
            var targetWindowHeight = Math.Min(680, CollapsedWindowHeight - BakkesModPanelExpandedHeight + panelHeight + 8);
            targetWindowHeight = Math.Max(MinimumWindowHeight, targetWindowHeight);

            AnimatePanelAndWindow(AccountPanel.ActualHeight, panelHeight, ActualHeight, targetWindowHeight, () =>
            {
                _isAnimatingPanel = false;
                if (searchable)
                    AccountSearchBox.Focus();
                else
                    AccountList.Focus();
            });
        }

        private void CloseAccountPanel()
        {
            if (!_accountPanelOpen)
                return;

            _accountPanelOpen = false;
            _isAnimatingPanel = true;
            ChevronPath.RenderTransformOrigin = new Point(0.5, 0.5);
            ChevronPath.RenderTransform = new RotateTransform(0);

            // Bring the BakkesMod control back with the same short animation used
            // to hide it. This keeps the closed selector visually compact.
            AnimateBakkesModPanel(true);

            AnimatePanelAndWindow(AccountPanel.ActualHeight, 0, ActualHeight, CollapsedWindowHeight, () =>
            {
                AccountPanel.Height = 0;
                AccountPanel.Opacity = 0;
                _isAnimatingPanel = false;
            });
        }

        private void CloseAccountPanelImmediate()
        {
            if (!_accountPanelOpen && AccountPanel.Visibility != Visibility.Visible)
                return;

            _accountPanelOpen = false;
            _isAnimatingPanel = false;
            _panelAnimationVersion++; // lets any animation still running know it was replaced
            AccountPanel.BeginAnimation(HeightProperty, null);
            AccountPanel.BeginAnimation(OpacityProperty, null);
            AccountPanel.Height = 0;
            AccountPanel.Opacity = 0;
            SetBakkesModPanelExpanded(true);
            ChevronPath.RenderTransformOrigin = new Point(0.5, 0.5);
            ChevronPath.RenderTransform = new RotateTransform(0);

            if (!_addFullScreen)
            {
                // A finished animation keeps holding the window height, which makes the
                // assignment below do nothing; remove it first.
                BeginAnimation(HeightProperty, null);
                Height = CollapsedWindowHeight;
            }
        }

        private const double BakkesModPanelExpandedHeight = 24;
        private const double MinimumWindowHeight = 406;

        private void AnimateBakkesModPanel(bool show)
        {
            var duration = new Duration(TimeSpan.FromMilliseconds(190));
            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
            var targetHeight = show ? BakkesModPanelExpandedHeight : 0;
            var targetOpacity = show ? 1 : 0;

            BakkesModPanel.BeginAnimation(HeightProperty,
                new DoubleAnimation(BakkesModPanel.ActualHeight, targetHeight, duration) { EasingFunction = easing },
                HandoffBehavior.SnapshotAndReplace);
            BakkesModPanel.BeginAnimation(OpacityProperty,
                new DoubleAnimation(BakkesModPanel.Opacity, targetOpacity, duration) { EasingFunction = easing },
                HandoffBehavior.SnapshotAndReplace);
        }

        private void SetBakkesModPanelExpanded(bool show)
        {
            BakkesModPanel.BeginAnimation(HeightProperty, null);
            BakkesModPanel.BeginAnimation(OpacityProperty, null);
            BakkesModPanel.Height = show ? BakkesModPanelExpandedHeight : 0;
            BakkesModPanel.Opacity = show ? 1 : 0;
        }

        private void AnimatePanelAndWindow(double panelFrom, double panelTo, double windowFrom, double windowTo, Action completed)
        {
            var version = ++_panelAnimationVersion;
            var duration = new Duration(TimeSpan.FromMilliseconds(190));
            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };

            var panelHeightAnimation = new DoubleAnimation(panelFrom, panelTo, duration) { EasingFunction = easing };
            var panelOpacityAnimation = new DoubleAnimation(AccountPanel.Opacity, panelTo > 0 ? 1 : 0, duration) { EasingFunction = easing };
            var windowHeightAnimation = new DoubleAnimation(windowFrom, windowTo, duration) { EasingFunction = easing };

            windowHeightAnimation.Completed += (_, _) =>
            {
                // Skip if this animation was replaced or cancelled (e.g. by an instant close).
                if (version != _panelAnimationVersion)
                    return;

                Height = windowTo;
                completed();
            };

            AccountPanel.BeginAnimation(HeightProperty, panelHeightAnimation, HandoffBehavior.SnapshotAndReplace);
            AccountPanel.BeginAnimation(OpacityProperty, panelOpacityAnimation, HandoffBehavior.SnapshotAndReplace);
            BeginAnimation(HeightProperty, windowHeightAnimation, HandoffBehavior.SnapshotAndReplace);
        }

        private void AccountList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var scrollViewer = FindVisualChild<ScrollViewer>(AccountList);
            if (scrollViewer == null || scrollViewer.ScrollableHeight <= 0)
                return;

            // Use physical scrolling so the list moves through the account rows instead
            // of snapping from one logical item to the next. A short eased animation
            // keeps wheel scrolling smooth without making it feel sluggish.
            var delta = e.Delta * 0.42;
            var target = Math.Clamp(scrollViewer.VerticalOffset - delta, 0, scrollViewer.ScrollableHeight);
            AnimateAccountScroll(scrollViewer, target);
            e.Handled = true;
        }

        // Select the row under the pointer at the moment of the press and stop the
        // ListBox's own press handling, which could change the selection a moment later
        // (focus scrolling the list, rows moving under the pointer while the button is
        // still down). Behaviour is otherwise the same: the row is selected on press.
        // The rename/delete buttons and the rename box keep their normal handling.
        private void SelectPressedRow(DependencyObject? source, MouseButtonEventArgs e)
        {
            if (FindAncestor<Button>(source) != null || FindAncestor<TextBox>(source) != null)
                return;

            var item = FindAncestor<ListBoxItem>(source);
            if (item?.DataContext is not string account)
                return;

            // A pinned row can be dragged to reorder it, so it is chosen when the button is
            // released (see AccountList_PreviewMouseLeftButtonUp) unless it turns into a drag.
            if (CanReorderPinned && AccountPickerState.Pinned.Contains(account))
            {
                _dragStartPoint = e.GetPosition(AccountList);
                _dragAccount = account;
                e.Handled = true;
                return;
            }

            AccountList.SelectedItem = account;
            e.Handled = true;
        }

        private void AccountList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var source = e.OriginalSource as DependencyObject;
            var scrollBar = FindAncestor<ScrollBar>(source);
            if (scrollBar == null || scrollBar.Orientation != Orientation.Vertical)
            {
                SelectPressedRow(source, e);
                return;
            }

            // Let the thumb keep its native drag behavior. Only clicks on the track
            // are intercepted so they smoothly move toward the clicked position.
            if (FindAncestor<Thumb>(source) != null)
                return;

            var scrollViewer = FindVisualChild<ScrollViewer>(AccountList);
            var thumb = FindVisualChild<Thumb>(scrollBar);
            if (scrollViewer == null || thumb == null || scrollViewer.ScrollableHeight <= 0)
                return;

            var point = e.GetPosition(scrollBar);
            var trackLength = Math.Max(1, scrollBar.ActualHeight - thumb.ActualHeight);
            var thumbCenter = thumb.ActualHeight / 2.0;
            var ratio = Math.Clamp((point.Y - thumbCenter) / trackLength, 0, 1);
            var target = ratio * scrollViewer.ScrollableHeight;

            AnimateAccountScroll(scrollViewer, target, 150);
            e.Handled = true;
        }

        private void AnimateAccountScroll(ScrollViewer scrollViewer, double target, int durationMilliseconds = 120)
        {
            target = Math.Clamp(target, 0, scrollViewer.ScrollableHeight);

            _accountScrollAnimationStart = scrollViewer.VerticalOffset;
            _accountScrollAnimationTarget = target;
            _accountScrollAnimationStarted = DateTime.UtcNow;
            _accountScrollAnimationDuration = durationMilliseconds;

            _accountScrollTimer ??= new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };

            _accountScrollTimer.Stop();
            _accountScrollTimer.Tick -= AccountScrollTimer_Tick;
            _accountScrollTimer.Tick += AccountScrollTimer_Tick;
            _accountScrollTimer.Start();
        }

        private void AccountScrollTimer_Tick(object? sender, EventArgs e)
        {
            var scrollViewer = FindVisualChild<ScrollViewer>(AccountList);
            if (scrollViewer == null || _accountScrollTimer == null)
            {
                _accountScrollTimer?.Stop();
                return;
            }

            var elapsed = (DateTime.UtcNow - _accountScrollAnimationStarted).TotalMilliseconds;
            var progress = Math.Clamp(elapsed / Math.Max(1, _accountScrollAnimationDuration), 0, 1);
            var eased = 1 - Math.Pow(1 - progress, 3);
            var offset = _accountScrollAnimationStart +
                         (_accountScrollAnimationTarget - _accountScrollAnimationStart) * eased;

            scrollViewer.ScrollToVerticalOffset(offset);

            if (progress >= 1)
            {
                scrollViewer.ScrollToVerticalOffset(_accountScrollAnimationTarget);
                _accountScrollTimer.Stop();
            }
        }

        private void AccountList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_accountViewRefreshing || AccountList.SelectedItem is not string account)
                return;

            _selectedAccount = account;
            UpdateSelectionText();
            LaunchButton.IsEnabled = true;

            if (!_restoringSelection)
            {
                _lastAccount = account;
                TrySaveLauncherSettings();
            }

            if (_accountPanelOpen && !_isAnimatingPanel)
            {
                // Clicking the row selects it and closes the dropdown. Clicking one of
                // the row's action buttons must keep the dropdown alive long enough for
                // that button's own Click handler to run.
                var overButton = FindAncestor<Button>(Mouse.DirectlyOver as DependencyObject);
                if (overButton == null || !IsInside(overButton, AccountPanel))
                    CloseAccountPanel();
            }
        }

        private void RenameButton_Click(object sender, RoutedEventArgs e)
        {
            if (!TryGetRow(sender, out var item, out var account))
                return;

            BeginRename(item, account);
        }

        private void BeginRename(ListBoxItem item, string account)
        {
            CancelRename();
            CloseAddSurfaceImmediate();

            _renamingAccount = account;

            var textBox = FindNamedChild<TextBox>(item, "RenameTextBox");
            var textBlock = FindNamedChild<TextBlock>(item, "AccountNameText");
            if (textBox == null || textBlock == null)
            {
                _renamingAccount = null;
                return;
            }

            textBox.Text = account;
            textBlock.Visibility = Visibility.Collapsed;
            textBox.Visibility = Visibility.Visible;
            textBox.Focus();
            textBox.SelectAll();
        }

        private void RenameTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not TextBox textBox)
                return;

            if (e.Key == Key.Enter)
            {
                CommitRename(textBox);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CancelRename();
                e.Handled = true;
            }
        }

        private void CommitRename(TextBox textBox)
        {
            if (_renamingAccount == null)
                return;

            var oldName = _renamingAccount;
            var newName = textBox.Text.Trim();

            // Nothing typed, or nothing changed: just leave rename mode.
            if (string.IsNullOrWhiteSpace(newName) ||
                string.Equals(newName, oldName, StringComparison.Ordinal))
            {
                CancelRename();
                return;
            }

            // Same rules as the add-account card. The account being renamed doesn't count as a
            // duplicate of itself, so changing only the capitalisation is still allowed.
            var check = CheckAccountName(newName, out var hint, oldName);
            if (check != AccountNameCheck.Ok)
            {
                var message = hint;
                if (check == AccountNameCheck.Duplicate)
                {
                    var existing = _accounts.FirstOrDefault(x =>
                        !string.Equals(x, oldName, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(x, newName, StringComparison.OrdinalIgnoreCase));
                    if (existing != null)
                        message = $"An account named \"{existing}\" already exists.";
                }

                MessageBox.Show(this, message, "Rename account",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                textBox.Focus();
                textBox.SelectAll();
                return;
            }

            try
            {
                var oldPath = Path.Combine(_accountsDirectory, oldName + ".json");
                var newPath = Path.Combine(_accountsDirectory, newName + ".json");

                if (File.Exists(oldPath))
                {
                    if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
                    {
                        var tempPath = oldPath + ".renaming";
                        File.Move(oldPath, tempPath);
                        File.Move(tempPath, newPath);
                    }
                    else
                    {
                        File.Move(oldPath, newPath);
                    }
                }
                else if (_pendingAccounts.Contains(oldName))
                {
                    _pendingAccounts.Remove(oldName);
                    _pendingAccounts.Add(newName);
                }

                var index = _accounts.IndexOf(oldName);
                if (index >= 0)
                {
                    _accounts[index] = newName;
                    RenameInPickerData(oldName, newName);
                }

                if (string.Equals(_selectedAccount, oldName, StringComparison.OrdinalIgnoreCase))
                    _selectedAccount = newName;

                _pendingAccounts.Remove(oldName);
                AccountList.SelectedItem = newName;
                UpdateSelectionText();
                LaunchButton.IsEnabled = _selectedAccount != null;
                _renamingAccount = null;
            }
            catch (Exception ex)
            {
                AppLog.Write("CommitRename", ex);
                MessageBox.Show(this, $"Unable to rename the account: {ex.Message}",
                    "Rename failed", MessageBoxButton.OK, MessageBoxImage.Error);
                textBox.Focus();
                textBox.SelectAll();
            }
        }

        private void CancelRename()
        {
            if (_renamingAccount == null)
                return;

            var item = FindAccountRow(_renamingAccount);
            if (item != null)
            {
                var textBox = FindNamedChild<TextBox>(item, "RenameTextBox");
                var textBlock = FindNamedChild<TextBlock>(item, "AccountNameText");
                if (textBox != null) textBox.Visibility = Visibility.Collapsed;
                if (textBlock != null) textBlock.Visibility = Visibility.Visible;
            }

            _renamingAccount = null;
        }

        private void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            if (!TryGetRow(sender, out _, out var account))
                return;

            CancelRename();
            CloseAccountPanel();
            CloseAddSurfaceImmediate();

            _pendingDeleteAccount = account;
            DeleteConfirmText.Text = $"Delete account \"{account}\"?";
            DeleteConfirmPanel.Visibility = Visibility.Visible;
        }

        private void CancelDeleteButton_Click(object sender, RoutedEventArgs e)
        {
            _pendingDeleteAccount = null;
            DeleteConfirmPanel.Visibility = Visibility.Collapsed;
        }

        private void ConfirmDeleteButton_Click(object sender, RoutedEventArgs e)
        {
            var account = _pendingDeleteAccount;
            if (string.IsNullOrWhiteSpace(account))
                return;

            try
            {
                var path = Path.Combine(_accountsDirectory, account + ".json");
                if (File.Exists(path))
                    File.Delete(path);

                _pendingAccounts.Remove(account);
                _accounts.Remove(account);
                ForgetInPickerData(account);

                var wasSelected = string.Equals(_selectedAccount, account, StringComparison.OrdinalIgnoreCase);
                if (wasSelected)
                {
                    var next = _accounts.FirstOrDefault();
                    _selectedAccount = next;
                    AccountList.SelectedItem = next;
                }

                _pendingDeleteAccount = null;
                DeleteConfirmPanel.Visibility = Visibility.Collapsed;
                RefreshAccounts();

                if (wasSelected)
                {
                    AccountList.SelectedItem = _accounts.FirstOrDefault();
                    _selectedAccount = AccountList.SelectedItem as string;
                    UpdateSelectionText();
                    LaunchButton.IsEnabled = _selectedAccount != null;
                }
            }
            catch (Exception ex)
            {
                AppLog.Write("ConfirmDeleteButton_Click", ex);
                MessageBox.Show(this, $"Unable to delete the account: {ex.Message}",
                    "Delete failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static T? FindNamedChild<T>(DependencyObject parent, string name) where T : FrameworkElement
        {
            if (parent == null)
                return null;

            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T element && element.Name == name)
                    return element;

                var result = FindNamedChild<T>(child, name);
                if (result != null)
                    return result;
            }

            return null;
        }

        private void CloseAddSurfaceImmediate()
        {
            CollapseAllAddViews();
        }

        private void CloseAllEditingSurfaces()
        {
            CloseNameChangerPanelsImmediate();
            CancelRename();
            CloseAccountPanelImmediate();
            CollapseAllAddViews();
        }


        // Once Rocket League has been started from this window the Play button stays off, however
        // other code (refreshing accounts, finishing an update...) tries to switch it back on.
        private void LaunchButton_IsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_gameLaunched && LaunchButton.IsEnabled)
                LaunchButton.IsEnabled = false;
        }

        private async void LaunchButton_Click(object sender, RoutedEventArgs e)
        {
            if (_launchInProgress)
                return;

            _launchInProgress = true;
            ShowLaunchProgress(true);
            try
            {
                await LaunchSelectedAccountAsync();
            }
            finally
            {
                _launchInProgress = false;
                ShowLaunchProgress(false);
            }
        }

        // The Play button says "Starting..." while the launch is being prepared (the name changer
        // can take a few seconds, and Windows may be showing a permission prompt).
        private object? _launchButtonIdleContent;

        private void ShowLaunchProgress(bool starting)
        {
            if (starting)
            {
                _launchButtonIdleContent = LaunchButton.Content;
                LaunchButton.Content = new TextBlock
                {
                    Text = "Starting...",
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x12, 0x0D, 0x1A)),
                    VerticalAlignment = VerticalAlignment.Center
                };
                LaunchButton.ToolTip = "Starting Rocket League...";
                return;
            }

            if (_launchButtonIdleContent != null)
                LaunchButton.Content = _launchButtonIdleContent;

            _launchButtonIdleContent = null;
            if (!_gameLaunched)
                LaunchButton.ToolTip = "Launch Rocket League";
        }

        // Once the game has been started the button stays off and says so.
        private void ShowGameRunning()
        {
            _launchButtonIdleContent = null; // don't put the play icon back
            LaunchButton.Content = new TextBlock
            {
                Text = "Rocket League is running",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x12, 0x0D, 0x1A)),
                VerticalAlignment = VerticalAlignment.Center
            };
            LaunchButton.ToolTip = "Rocket League is running";
        }

        private async Task LaunchSelectedAccountAsync()
        {
            if (string.IsNullOrWhiteSpace(_selectedAccount))
                return;

            // Only one Rocket League at a time.
            if (_gameLaunched || IsRocketLeagueProcessRunning())
            {
                if (!_gameLaunched)
                {
                    MessageBox.Show(this, "Rocket League is already running.",
                        "RL Launcher", MessageBoxButton.OK, MessageBoxImage.Information);
                }

                return;
            }

            try
            {
                var slipstreamExe = Path.Combine(_accountsDirectory, "slipstream.exe");

                if (!File.Exists(slipstreamExe))
                {
                    MessageBox.Show(this,
                        $"Could not find slipstream.exe in:\n{_accountsDirectory}",
                        "RL Launcher - Slipstream runtime not found", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                // BakkesMod/legacy offline mode requires Rocket League to run
                // elevated. Slipstream is the process that ultimately starts
                // Rocket League and BakkesMod, so when the selected account has
                // BakkesMod enabled we elevate Slipstream itself. This keeps the
                // launcher at normal privilege for regular launches and only
                // triggers the Windows UAC prompt when BakkesMod is actually in use.
                var bakkesModEnabled = GetAccountBakkesModEnabled(_selectedAccount);

                var startInfo = new ProcessStartInfo
                {
                    FileName = slipstreamExe,
                    WorkingDirectory = _accountsDirectory,
                    UseShellExecute = bakkesModEnabled,
                    Verb = bakkesModEnabled ? "runas" : string.Empty
                };

                // ShellExecute/runas is used for elevated launches, so keep the
                // full command line in Arguments rather than ArgumentList.
                var configArgument = $"--config=\"{_selectedAccount}.json\"";
                startInfo.Arguments = string.Join(" ", new[]
                {
                    configArgument,
                    "-language=EN",
                    "-USEALLAVAILABLECORES",
                    "-NOMOVIESTARTUP",
                    "-NOSPLASH",
                    "-NOVSYNC",
                    "-LANPLAY",
                    "-NOLAUNCHER"
                });

                // Performance mode is applied again before every launch, because Rocket League
                // may have rewritten its settings file since the last time.
                var performanceWarning = ReapplyPerformanceModeBeforeLaunch();
                if (performanceWarning != null)
                {
                    var answer = MessageBox.Show(this,
                        "Performance mode couldn't be reapplied before launch:\n\n" + performanceWarning +
                        "\n\nLaunch Rocket League anyway?",
                        "Performance mode", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (answer != MessageBoxResult.Yes)
                        return;
                }

                // Optional name changer: its proxy is started and given a moment BEFORE the game.
                var nameChangerMode = await PrepareNameChangerForLaunchAsync();
                if (nameChangerMode == NameChangerLaunchMode.Cancelled)
                    return;

                Process.Start(startInfo);
                _gameLaunched = true;
                MarkAccountUsed(_selectedAccount);
                ShowGameRunning();
                LaunchButton.IsEnabled = false;

                if (nameChangerMode == NameChangerLaunchMode.Active)
                {
                    // The proxy has to keep running while the game does, so the launcher stays
                    // open (minimized) and closes itself once Rocket League has closed.
                    WindowState = WindowState.Minimized;
                    _ = WatchRocketLeagueAsync();
                    return;
                }

                Close();
            }
            catch (Exception ex)
            {
                AppLog.Write("LaunchSelectedAccountAsync", ex);
                var restored = _nameChanger.Stop();
                MessageBox.Show(this, $"Unable to launch Rocket League: {ex.Message}",
                    "Launch failed", MessageBoxButton.OK, MessageBoxImage.Error);
                if (!restored)
                {
                    _proxyWarningShown = true;
                    ShowProxyWarning();
                }
            }
        }
    }
}
