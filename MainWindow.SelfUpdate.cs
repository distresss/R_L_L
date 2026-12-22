// RL Launcher - MainWindow.SelfUpdate.cs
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

using System.Windows;
using System.Windows.Controls;

namespace RLLauncher
{
    // Launcher self-update: the same white dot as the Rocket League update, plus an
    // "Update launcher" menu item that only exists while a newer version is available.
    // The actual work is in LauncherUpdater (set its Repository to switch it on).
    public partial class MainWindow
    {
        private LauncherUpdater.UpdateInfo? _launcherUpdate;
        private bool _rocketLeagueUpdateAvailable;

        private MenuItem LauncherUpdateMenuItem => (MenuItem)MoreButton.ContextMenu.Items[7];
        private MenuItem CheckLauncherUpdateMenuItem => (MenuItem)MoreButton.ContextMenu.Items[8];
        private MenuItem RevertLauncherMenuItem => (MenuItem)MoreButton.ContextMenu.Items[9];

        // One dot for both kinds of update; the menu items say which one it is.
        private void RefreshUpdateDot()
        {
            UpdateDot.Visibility = _rocketLeagueUpdateAvailable || _launcherUpdate != null
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private bool _launcherCheckRunning;

        private static string CurrentVersionText => LauncherUpdater.CurrentVersion.ToString(3);

        // manual = the person asked from the menu, so say what happened. At startup it stays quiet.
        private async Task CheckForLauncherUpdateAsync(bool manual = false)
        {
            if (!LauncherUpdater.IsConfigured)
                return;

            if (_launcherCheckRunning)
                return;

            _launcherCheckRunning = true;
            try
            {
                _launcherUpdate = await LauncherUpdater.CheckAsync();

                LauncherUpdateMenuItem.Header = _launcherUpdate == null
                    ? "Update launcher"
                    : $"Update launcher (v{_launcherUpdate.Version} available)";
                RefreshUpdateDot();

                if (manual)
                {
                    if (_launcherUpdate == null)
                    {
                        MessageBox.Show(this, $"You're up to date (version {CurrentVersionText}).",
                            "Check for launcher updates", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    else
                    {
                        _launcherCheckRunning = false;
                        await InstallLauncherUpdateAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                // Offline or GitHub unreachable: at startup stay quiet and try again next start.
                AppLog.Write("Checking for a launcher update failed", ex);
                if (manual)
                {
                    MessageBox.Show(this, $"Couldn't check for updates: {ex.Message}",
                        "Check for launcher updates", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            finally
            {
                _launcherCheckRunning = false;
            }
        }

        private async void CheckLauncherUpdateMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_updateRunning)
                return;

            await CheckForLauncherUpdateAsync(manual: true);
        }

        private async void UpdateLauncherMenuItem_Click(object sender, RoutedEventArgs e) =>
            await InstallLauncherUpdateAsync();

        private void RevertLauncherMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_updateRunning)
                return;

            var previous = LauncherUpdater.PreviousVersionText;
            var answer = MessageBox.Show(this,
                $"Go back to the previous launcher version{(previous.Length > 0 ? " (" + previous + ")" : "")}?\n\n" +
                "The launcher restarts. Your accounts and settings are not affected, and the version " +
                "you are leaving is kept so you can switch back.",
                "Go back to previous version", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
                return;

            var error = LauncherUpdater.RevertToPreviousVersion();
            if (error == null)
            {
                _nameChanger.Stop();
                Close();
                return;
            }

            MessageBox.Show(this, $"Couldn't go back to the previous version: {error}",
                "Go back to previous version", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void CopyLogMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var report = AppLog.BuildReport(NameChangerService.LogFilePath);
            try
            {
                Clipboard.SetDataObject(report, true);
                MessageBox.Show(this, "The log was copied. You can paste it into a message.",
                    "Copy log", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                AppLog.Write("Couldn't copy the log to the clipboard", ex);
                MessageBox.Show(this, $"Couldn't reach the clipboard: {ex.Message}\n\nThe log is saved in:\n{AppLog.FilePath}",
                    "Copy log", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async Task InstallLauncherUpdateAsync()
        {
            var update = _launcherUpdate;
            if (update == null || _updateRunning)
                return;

            var answer = MessageBox.Show(this,
                $"Update the launcher to version {update.Version}?\n\n" +
                "It downloads the new version, replaces this one and restarts.",
                "Update launcher", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
                return;

            _updateRunning = true;
            MoreButton.IsEnabled = false;
            try
            {
                var error = await LauncherUpdater.DownloadAndInstallAsync(update);
                if (error == null)
                {
                    // The new version has been started; this one steps aside.
                    _nameChanger.Stop();
                    Close();
                    return;
                }

                MessageBox.Show(this, $"The launcher couldn't be updated: {error}",
                    "Update launcher", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _updateRunning = false;
                MoreButton.IsEnabled = true;
            }
        }
    }
}
