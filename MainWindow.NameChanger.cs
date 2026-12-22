// RL Launcher - MainWindow.NameChanger.cs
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

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RLLauncher
{
    // Name changer: the card, the first-time notice, and how it hooks into launching the game.
    public partial class MainWindow
    {
        private readonly NameChangerService _nameChanger = new();

        private bool _nameChangerLoading;
        private bool _launchInProgress;

        // Set as soon as Rocket League has been started from this window; it stays set so the
        // game can't be started again (multi-clicks, or clicking again while the launcher waits).
        private bool _gameLaunched;

        // After the "internet may be blocked" card has been shown once, closing the launcher is
        // never held back again.
        private bool _proxyWarningShown;

        private const int MaxNameChangerNameLength = 32;
        private const string NameChangerDefaultHint = "Not allowed by Epic's terms. Use at your own risk.";

        // Plain-letter words that are never accepted as a name. This only runs on this PC, so it
        // is a courtesy filter, not real moderation.
        private static readonly string[] BlockedNameWords =
        {
            "fuck", "shit", "cunt", "nigg", "fagg", "retard", "nazi", "hitler", "whore", "slut"
        };

        // The in-game name may use any plain keyboard character (printable ASCII: letters, numbers,
        // spaces and every standard symbol). Not allowed: anything outside that range (accents,
        // emoji, other scripts) and control characters.
        private static bool IsAllowedNameChangerChar(char c) => c >= ' ' && c <= '~';

        private enum NameChangerNameCheck
        {
            Empty,
            Ok,
            Invalid,
            Blocked
        }

        private enum NameChangerLaunchMode
        {
            NotUsed,
            Active,
            Cancelled
        }

        // ---- Name rules (same characters as account names) --------------------------------------
        private NameChangerNameCheck CheckNameChangerName(string raw, out string hint)
        {
            hint = string.Empty;
            var name = raw.Trim();

            if (name.Length == 0)
                return NameChangerNameCheck.Empty;

            if (name.Length > MaxNameChangerNameLength || !name.All(IsAllowedNameChangerChar))
            {
                hint = $"Letters, numbers, spaces and standard symbols only (max {MaxNameChangerNameLength}).";
                return NameChangerNameCheck.Invalid;
            }

            if (ContainsBlockedWord(name))
            {
                hint = "That name isn't allowed.";
                return NameChangerNameCheck.Blocked;
            }

            return NameChangerNameCheck.Ok;
        }

        // Look-alike digits and symbols count as the letters they imitate (4 = a, @ = a, $ = s ...),
        // a * can stand for any letter, and all other characters between letters are ignored.
        private static bool ContainsBlockedWord(string name)
        {
            var chars = new List<char>();
            foreach (var c in name.ToLowerInvariant())
            {
                var mapped = c switch
                {
                    '0' => 'o',
                    '1' => 'i',
                    '!' => 'i',
                    '3' => 'e',
                    '4' => 'a',
                    '@' => 'a',
                    '5' => 's',
                    '$' => 's',
                    '7' => 't',
                    '+' => 't',
                    '*' => '*',
                    _ => c
                };

                if (mapped == '*' || char.IsLetter(mapped))
                    chars.Add(mapped);
            }

            foreach (var word in BlockedNameWords)
            {
                for (var start = 0; start + word.Length <= chars.Count; start++)
                {
                    var matches = true;
                    for (var i = 0; i < word.Length && matches; i++)
                        matches = chars[start + i] == word[i] || chars[start + i] == '*';

                    if (matches)
                        return true;
                }
            }

            return false;
        }

        // ---- Overlay helpers ---------------------------------------------------------------------
        private static void ShowOverlay(Grid panel)
        {
            panel.BeginAnimation(OpacityProperty, null);
            panel.Visibility = Visibility.Visible;
            panel.Opacity = 0;

            panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }

        private static void HideOverlay(Grid panel, Action? completed = null)
        {
            if (panel.Visibility != Visibility.Visible)
            {
                completed?.Invoke();
                return;
            }

            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            fade.Completed += (_, _) =>
            {
                panel.Visibility = Visibility.Collapsed;
                panel.Opacity = 0;
                completed?.Invoke();
            };
            panel.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        }

        private static void HideOverlayImmediate(Grid panel)
        {
            panel.BeginAnimation(OpacityProperty, null);
            panel.Visibility = Visibility.Collapsed;
            panel.Opacity = 0;
        }

        // Closes every card that sits over the window (name changer, setup, backup...).
        private void CloseNameChangerPanelsImmediate()
        {
            HideOverlayImmediate(NameNoticePanel);
            HideOverlayImmediate(NameChangerPanel);
            HideOverlayImmediate(SetupPanel);
            HideOverlayImmediate(BackupPanel);
            HideOverlayImmediate(BackupPasswordPanel);
            HideOverlayImmediate(CustomFilesPanel);
            HideOverlayImmediate(GameModsPanel);

            if (_toolPanelOpen)
            {
                _toolPanelOpen = false;
                BeginAnimation(HeightProperty, null);
                Height = CollapsedWindowHeight;
            }
        }

        // ---- Menu items ----------------------------------------------------------------------------
        private MenuItem RemoveCertificateMenuItem => (MenuItem)MoreButton.ContextMenu.Items[4];

        private void NameChangerMenuItem_Click(object sender, RoutedEventArgs e)
        {
            CancelRename();
            CloseAccountPanelImmediate();
            CollapseAllAddViews();
            CloseNameChangerPanelsImmediate();

            var settings = NameChangerSettings.Load();

            _nameChangerLoading = true;
            NameChangerToggle.IsChecked = settings.Enabled && settings.NoticeAccepted;
            NameChangerTextBox.Text = settings.Name;
            _nameChangerLoading = false;

            UpdateNameChangerValidation();
            ShowOverlay(NameChangerPanel);
            NameChangerTextBox.Focus();
            NameChangerTextBox.CaretIndex = NameChangerTextBox.Text.Length;
        }

        private void RemoveCertificateMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var answer = MessageBox.Show(this,
                "Remove the name changer certificate from Windows?\n\nThe name changer will be turned off. " +
                "You can turn it on again later; it will ask for permission again.",
                "Name changer", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
                return;

            _nameChanger.Stop();

            var error = NameChangerService.RemoveCertificate();
            if (error != null)
            {
                MessageBox.Show(this, $"The certificate couldn't be removed: {error}",
                    "Name changer", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var settings = NameChangerSettings.Load();
            settings.Enabled = false;
            settings.NoticeAccepted = false;
            settings.Save();

            CloseNameChangerPanelsImmediate();

            MessageBox.Show(this, "The certificate was removed and the name changer is off.",
                "Name changer", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        // ---- The card ---------------------------------------------------------------------------------
        private void UpdateNameChangerValidation()
        {
            if (NameChangerSaveButton == null || NameChangerStatusIcon == null)
                return;

            var state = CheckNameChangerName(NameChangerTextBox.Text, out var hint);
            var good = state == NameChangerNameCheck.Ok;
            var neutral = state == NameChangerNameCheck.Empty || good;
            var enabled = NameChangerToggle.IsChecked == true;

            // Saving needs a valid name when the changer is on; with it off, an empty name is fine.
            NameChangerSaveButton.IsEnabled = good || (state == NameChangerNameCheck.Empty && !enabled);

            NameChangerHint.Text = hint.Length > 0 ? hint : NameChangerDefaultHint;
            NameChangerHint.Foreground = (Brush)FindResource(neutral ? "MutedBrush" : "InvalidTextBrush");
            NameChangerFieldBorder.BorderBrush = (Brush)FindResource(neutral ? "BorderHoverBrush" : "InvalidBrush");

            if (state == NameChangerNameCheck.Empty)
            {
                NameChangerStatusIcon.Visibility = Visibility.Collapsed;
            }
            else
            {
                NameChangerStatusIcon.Data = Geometry.Parse(good
                    ? "M 3.5,9.5 L 7,13 L 14.5,5"
                    : "M 4.5,4.5 L 13.5,13.5 M 13.5,4.5 L 4.5,13.5");
                NameChangerStatusIcon.Visibility = Visibility.Visible;
            }
        }

        private void NameChangerTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateNameChangerValidation();
        }

        private void NameChangerTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (NameChangerSaveButton.IsEnabled)
                    SaveNameChanger();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                HideOverlay(NameChangerPanel);
                e.Handled = true;
            }
        }

        private void NameChangerToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_nameChangerLoading)
                return;

            // The first time it is turned on, the notice has to be accepted before anything is installed.
            if (NameChangerToggle.IsChecked == true && !NameChangerSettings.Load().NoticeAccepted)
            {
                _nameChangerLoading = true;
                NameChangerToggle.IsChecked = false;
                _nameChangerLoading = false;

                ShowOverlay(NameNoticePanel);
                return;
            }

            UpdateNameChangerValidation();
        }

        private void NameChangerCancelButton_Click(object sender, RoutedEventArgs e)
        {
            HideOverlay(NameChangerPanel);
        }

        private void NameChangerSaveButton_Click(object sender, RoutedEventArgs e)
        {
            SaveNameChanger();
        }

        private void SaveNameChanger()
        {
            var state = CheckNameChangerName(NameChangerTextBox.Text, out _);
            var enabled = NameChangerToggle.IsChecked == true;

            if (state != NameChangerNameCheck.Ok && state != NameChangerNameCheck.Empty)
                return;
            if (enabled && state != NameChangerNameCheck.Ok)
                return;

            var settings = NameChangerSettings.Load();
            settings.Enabled = enabled;
            settings.Name = state == NameChangerNameCheck.Ok ? NameChangerTextBox.Text.Trim() : string.Empty;
            settings.Save();

            HideOverlay(NameChangerPanel);
        }

        // ---- First-time notice -------------------------------------------------------------------------
        private void NameNoticeCancelButton_Click(object sender, RoutedEventArgs e)
        {
            HideOverlay(NameNoticePanel);
        }

        private async void NameNoticeAcceptButton_Click(object sender, RoutedEventArgs e)
        {
            NameNoticeAcceptButton.IsEnabled = false;
            NameNoticeCancelButton.IsEnabled = false;

            try
            {
                // Windows shows its own confirmation when a certificate is added.
                var error = await Task.Run(() => NameChangerService.InstallCertificate());

                if (error != null)
                {
                    MessageBox.Show(this, $"The name changer couldn't be set up: {error}",
                        "Name changer", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var settings = NameChangerSettings.Load();
                settings.NoticeAccepted = true;
                settings.Save();

                _nameChangerLoading = true;
                NameChangerToggle.IsChecked = true;
                _nameChangerLoading = false;

                HideOverlay(NameNoticePanel);
                UpdateNameChangerValidation();
                NameChangerTextBox.Focus();
            }
            finally
            {
                NameNoticeAcceptButton.IsEnabled = true;
                NameNoticeCancelButton.IsEnabled = true;
            }
        }

        // ---- Launching with the name changer -----------------------------------------------------------
        // Order matters (this is what made it reliable by hand): the proxy is started, checked and
        // set in Windows FIRST, it gets a moment to settle, and only then is the game started.
        private async Task<NameChangerLaunchMode> PrepareNameChangerForLaunchAsync()
        {
            // One name for every account.
            var settings = NameChangerSettings.Load();
            var inGameName = settings.Name;
            if (!settings.Enabled || !settings.NoticeAccepted ||
                CheckNameChangerName(inGameName, out _) != NameChangerNameCheck.Ok)
                return NameChangerLaunchMode.NotUsed;

            var originalContent = LaunchButton.Content;
            LaunchButton.Content = new TextBlock
            {
                Text = "Starting name changer...",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            MoreButton.IsEnabled = false;

            string? error;
            try
            {
                error = await _nameChanger.StartAsync(inGameName.Trim(), settings.SettleSeconds);
            }
            finally
            {
                LaunchButton.Content = originalContent;
                MoreButton.IsEnabled = true;
            }

            if (error == null)
                return NameChangerLaunchMode.Active;

            if (NameChangerService.RestoreFailed)
            {
                ShowProxyWarning();
                return NameChangerLaunchMode.Cancelled;
            }

            var answer = MessageBox.Show(this,
                $"The name changer couldn't start:\n{error}\n\nLaunch Rocket League without it?",
                "Name changer", MessageBoxButton.YesNo, MessageBoxImage.Warning);

            return answer == MessageBoxResult.Yes
                ? NameChangerLaunchMode.NotUsed
                : NameChangerLaunchMode.Cancelled;
        }

        private static bool IsRocketLeagueProcessRunning()
        {
            foreach (var name in new[] { "RocketLeague", "RocketLeague_EAC" })
            {
                var found = Process.GetProcessesByName(name);
                try
                {
                    if (found.Length > 0)
                        return true;
                }
                finally
                {
                    foreach (var process in found)
                        process.Dispose();
                }
            }

            return false;
        }

        // While the name changer is on, the launcher stays open (minimized) until the game has
        // closed, because the proxy has to keep running that long. Then it switches the proxy off,
        // puts the Windows settings back and closes. Closing the launcher by hand does the same.
        private async Task WatchRocketLeagueAsync()
        {
            var gaveUpAt = DateTime.UtcNow.AddMinutes(4);
            var seen = false;
            var missingChecks = 0;

            while (true)
            {
                await Task.Delay(2000);

                if (!_nameChanger.IsRunning)
                    return; // already stopped some other way

                if (IsRocketLeagueProcessRunning())
                {
                    seen = true;
                    missingChecks = 0;
                }
                else if (seen)
                {
                    if (++missingChecks >= 2)
                        break; // the game was closed
                }
                else if (DateTime.UtcNow > gaveUpAt)
                {
                    break; // the game never showed up
                }
            }

            if (!_nameChanger.Stop())
            {
                // Don't close: the person has to see how to fix it.
                _proxyWarningShown = true;
                ShowProxyWarning();
                return;
            }

            Close();
        }

        // ---- "Internet may be blocked" card ----------------------------------------------------------
        private void ShowProxyWarning()
        {
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;

            Activate();
            ShowOverlay(ProxyWarningPanel);
        }

        private void ProxyWarningCloseButton_Click(object sender, RoutedEventArgs e)
        {
            HideOverlay(ProxyWarningPanel);
        }

        private void ProxyWarningRetryButton_Click(object sender, RoutedEventArgs e)
        {
            if (NameChangerService.ForceRestore())
            {
                _proxyWarningShown = false;
                ProxyWarningText.Text = "Done. The proxy is switched off and your internet should work again.";
                ProxyWarningRetryButton.IsEnabled = false;
                return;
            }

            ProxyWarningText.Text = "It still didn't work. Please use the steps below to switch the proxy off by hand.";
        }

        // Closing is held back once if the proxy can't be switched off, so the card above can be shown.
        private void MainWindow_ClosingNameChanger(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_proxyWarningShown)
                return;

            if (_nameChanger.Stop())
                return;

            _proxyWarningShown = true;
            e.Cancel = true;
            ShowProxyWarning();
        }

        private void MainWindow_ClosedNameChanger(object? sender, EventArgs e)
        {
            _nameChanger.Stop();
        }
    }
}
