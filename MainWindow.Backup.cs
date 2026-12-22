// RL Launcher - MainWindow.Backup.cs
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

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RLLauncher
{
    // Back up / restore: pick a file, then a password card (shared by both directions).
    public partial class MainWindow
    {
        private enum BackupMode
        {
            None,
            Backup,
            Restore
        }

        private BackupMode _backupMode = BackupMode.None;
        private string? _backupFilePath;
        private bool _backupPlain; // restoring a backup that has no password

        private const int MinBackupPasswordLength = 6;

        // The menu has one "Backup & restore" item; it opens this small card with both actions.
        private void BackupHubMenuItem_Click(object sender, RoutedEventArgs e)
        {
            CancelRename();
            CloseAccountPanelImmediate();
            CollapseAllAddViews();
            CloseNameChangerPanelsImmediate();
            ShowOverlay(BackupPanel);
        }

        private void BackupHubCloseButton_Click(object sender, RoutedEventArgs e)
        {
            HideOverlay(BackupPanel);
        }

        private void BackupHubBackupButton_Click(object sender, RoutedEventArgs e)
        {
            HideOverlayImmediate(BackupPanel);
            BackupMenuItem_Click(sender, e);
        }

        private void BackupHubRestoreButton_Click(object sender, RoutedEventArgs e)
        {
            HideOverlayImmediate(BackupPanel);
            RestoreMenuItem_Click(sender, e);
        }

        private void BackupMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Back up launcher data",
                Filter = "RL Launcher backup (*.rlbackup)|*.rlbackup",
                DefaultExt = ".rlbackup",
                AddExtension = true,
                FileName = $"RL-Launcher-backup-{DateTime.Now:yyyy-MM-dd}"
            };

            if (dialog.ShowDialog(this) != true)
                return;

            OpenBackupPasswordCard(BackupMode.Backup, dialog.FileName);
        }

        private void RestoreMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Restore from backup",
                Filter = "RL Launcher backup (*.rlbackup)|*.rlbackup",
                CheckFileExists = true
            };

            if (dialog.ShowDialog(this) != true)
                return;

            OpenBackupPasswordCard(BackupMode.Restore, dialog.FileName);
        }

        private void OpenBackupPasswordCard(BackupMode mode, string filePath)
        {
            _backupMode = mode;
            _backupFilePath = filePath;

            _backupPlain = false;
            if (mode == BackupMode.Restore)
            {
                try { _backupPlain = !LauncherBackup.IsEncrypted(filePath); }
                catch { _backupPlain = false; }
            }

            BackupPasswordFieldBorder.Visibility = _backupPlain ? Visibility.Collapsed : Visibility.Visible;

            BackupPasswordBox.Password = string.Empty;
            BackupPasswordConfirmBox.Password = string.Empty;
            BackupPasswordHint.Text = string.Empty;

            if (mode == BackupMode.Backup)
            {
                BackupPasswordTitle.Text = "Protect this backup";
                BackupPasswordBody.Text =
                    "The backup contains your account logins. A password locks the file; you need it to " +
                    "restore, and it can't be recovered if you forget it. Leave it empty to save without one.";
                BackupPasswordConfirmPanel.Visibility = Visibility.Visible;
                BackupPasswordOkButton.Content = "Back up";
            }
            else
            {
                BackupPasswordTitle.Text = "Restore backup";
                BackupPasswordBody.Text = _backupPlain
                    ? "This backup has no password. Your current accounts and files are copied to a safety " +
                      "folder first, and nothing is deleted."
                    : "Enter the password you chose when you made this backup. Your current accounts and " +
                      "files are copied to a safety folder first, and nothing is deleted.";
                BackupPasswordConfirmPanel.Visibility = Visibility.Collapsed;
                BackupPasswordOkButton.Content = "Restore";
            }

            OpenToolPanel(BackupPasswordPanel);
            if (_backupPlain)
                BackupPasswordOkButton.Focus();
            else
                BackupPasswordBox.Focus();
        }

        private void BackupPasswordCancelButton_Click(object sender, RoutedEventArgs e)
        {
            CloseBackupPasswordCard();
        }

        private void CloseBackupPasswordCard()
        {
            _backupMode = BackupMode.None;
            _backupFilePath = null;
            BackupPasswordBox.Password = string.Empty;
            BackupPasswordConfirmBox.Password = string.Empty;
            CloseToolPanel(BackupPasswordPanel);
        }

        private void BackupPassword_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (BackupPasswordHint != null)
                BackupPasswordHint.Text = string.Empty;
        }

        private void BackupPassword_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                BackupPasswordOkButton_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CloseBackupPasswordCard();
                e.Handled = true;
            }
        }

        private async void BackupPasswordOkButton_Click(object sender, RoutedEventArgs e)
        {
            if (!BackupPasswordOkButton.IsEnabled || _backupFilePath == null)
                return;

            var password = BackupPasswordBox.Password;
            var mode = _backupMode;
            var filePath = _backupFilePath;

            if (mode == BackupMode.Backup)
            {
                if (password.Length > 0)
                {
                    if (password.Length < MinBackupPasswordLength)
                    {
                        BackupPasswordHint.Text = $"Use at least {MinBackupPasswordLength} characters.";
                        return;
                    }

                    if (password != BackupPasswordConfirmBox.Password)
                    {
                        BackupPasswordHint.Text = "The passwords don't match.";
                        return;
                    }
                }
                else
                {
                    var answer = MessageBox.Show(this,
                        "Save the backup without a password?\n\nAnyone who gets the file can read your account logins.",
                        "Back up", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (answer != MessageBoxResult.Yes)
                        return;
                }
            }
            else if (password.Length == 0 && !_backupPlain)
            {
                return;
            }

            BackupPasswordOkButton.IsEnabled = false;
            BackupPasswordCancelButton.IsEnabled = false;

            try
            {
                if (mode == BackupMode.Backup)
                {
                    var summary = await Task.Run(() => LauncherBackup.Create(_accountsDirectory, filePath, password));
                    CloseBackupPasswordCard();

                    MessageBox.Show(this,
                        $"Backup saved to:\n{filePath}\n\n" +
                        $"{summary.Accounts} account file(s), {summary.CustomFiles} custom file(s)" +
                        (summary.NameChangerNames > 0 ? " and your in-game name" : string.Empty) + ".\n\n" +
                        "It holds your account logins, so keep it private.",
                        "Back up", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    var summary = await Task.Run(() => LauncherBackup.Restore(filePath, _accountsDirectory, password));
                    CloseBackupPasswordCard();
                    RefreshAccounts();

                    MessageBox.Show(this,
                        $"Restored {summary.Accounts} account file(s) and {summary.CustomFiles} custom file(s)" +
                        (summary.NameChangerRestored ? " and the name changer settings" : string.Empty) + ".\n\n" +
                        $"What was replaced was copied to:\n{summary.SafetyFolder}\n\n" +
                        "Anything that depends on this PC, like the game's folder, may need setting up again. " +
                        "The name changer asks for permission again on a new PC.",
                        "Restore", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (InvalidDataException ex)
            {
                // Wrong password or not a backup: stay on the card so it can be tried again.
                BackupPasswordHint.Text = ex.Message;
            }
            catch (Exception ex)
            {
                AppLog.Write("BackupPasswordOkButton_Click", ex);
                MessageBox.Show(this,
                    $"The {(mode == BackupMode.Backup ? "backup" : "restore")} didn't work: {ex.Message}",
                    mode == BackupMode.Backup ? "Back up" : "Restore",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                BackupPasswordOkButton.IsEnabled = true;
                BackupPasswordCancelButton.IsEnabled = true;
            }
        }
    }
}
