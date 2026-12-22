// RL Launcher - MainWindow.Update.cs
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
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RLLauncher.GameMods;

namespace RLLauncher
{
    // "Update Rocket League" without the Epic Games Launcher.
    // Uses Legendary (https://github.com/legendary-gl/legendary), an open-source
    // command line client for Epic's servers. Everything it stores (login,
    // installed-game info) lives in a "legendary-config" folder next to this exe,
    // so it never touches or depends on the Epic Games Launcher.
    public partial class MainWindow
    {
        private const string LegendaryDownloadUrl =
            "https://github.com/legendary-gl/legendary/releases/latest/download/legendary_windows_x64.exe";

        private const string RocketLeagueAppName = "Sugar"; // Rocket League's Epic app name

        // Legendary's default timeout for Epic API requests is only 10 seconds. Right after a
        // long file verification that was enough to make the request fail with "Read timed out",
        // so give Epic a bit more time. If it still fails, the repair is retried automatically.
        private const int LegendaryApiTimeoutSeconds = 60;

        private bool _updateRunning;

        private string LegendaryExePath => Path.Combine(_accountsDirectory, "legendary.exe");
        private string LegendaryConfigDir => Path.Combine(_accountsDirectory, "legendary-config");

        // One small button opens a menu with the three Rocket League tools.
        private MenuItem UpdateMenuItem => (MenuItem)MoreButton.ContextMenu.Items[0];

        // Clicking the button while the menu is open closes the menu on mouse-down, and the
        // button's Click then fires on mouse-up and would open it again. To skip only THAT click
        // (and never a later, separate one), compare when the menu was closed by a mouse press
        // with when the press on the button happened: for the closing click they are the same
        // instant. A fresh click, even right afterwards, has its own press time and opens normally.
        private DateTime _menuClosedByPressAt = DateTime.MinValue;
        private DateTime _moreButtonPressAt = DateTime.MinValue;

        private void MoreButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _moreButtonPressAt = DateTime.UtcNow;
        }

        private void MoreMenu_Closed(object sender, RoutedEventArgs e)
        {
            if (Mouse.LeftButton == MouseButtonState.Pressed)
                _menuClosedByPressAt = DateTime.UtcNow;
        }

        private void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            var menu = MoreButton.ContextMenu;

            if (menu.IsOpen)
            {
                menu.IsOpen = false;
                return;
            }

            if (_menuClosedByPressAt != DateTime.MinValue &&
                Math.Abs((_menuClosedByPressAt - _moreButtonPressAt).TotalMilliseconds) < 80)
            {
                _menuClosedByPressAt = DateTime.MinValue;
                return; // this click is the one that just closed the menu
            }

            menu.PlacementTarget = MoreButton;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
            menu.HorizontalOffset = MoreButton.ActualWidth - menu.MinWidth; // right edges line up
            menu.VerticalOffset = -6;

            // "Remove name changer certificate" only appears once it has been set up.
            RemoveCertificateMenuItem.Visibility = NameChangerSettings.Load().NoticeAccepted
                ? Visibility.Visible
                : Visibility.Collapsed;

            // "Update launcher" only appears when a newer version exists.
            LauncherUpdateMenuItem.Visibility = _launcherUpdate != null
                ? Visibility.Visible
                : Visibility.Collapsed;

            // "Check for launcher updates" only when update checking has been set up, and
            // "Go back to previous version" only when an earlier version was kept.
            CheckLauncherUpdateMenuItem.Visibility = LauncherUpdater.IsConfigured
                ? Visibility.Visible
                : Visibility.Collapsed;
            RevertLauncherMenuItem.Visibility = LauncherUpdater.HasPreviousVersion
                ? Visibility.Visible
                : Visibility.Collapsed;

            menu.IsOpen = true;
        }

        private async void UpdateButton_Click(object sender, RoutedEventArgs e)
        {
            if (_updateRunning)
                return;

            _updateRunning = true;
            var launchWasEnabled = LaunchButton.IsEnabled;
            MoreButton.IsEnabled = false;
            LaunchButton.IsEnabled = false;

            try
            {
                await RunRocketLeagueUpdateAsync();
            }
            catch (Exception ex)
            {
                AppLog.Write("UpdateButton_Click", ex);
                MessageBox.Show(this, $"Unable to update Rocket League: {ex.Message}",
                    "Update failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _updateRunning = false;
                MoreButton.IsEnabled = true;
                LaunchButton.IsEnabled = launchWasEnabled;
            }
        }

        // Button: replace the game's files with the ones in the "custom-files" folder, on demand.
        private async void CustomFilesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_updateRunning)
                return;

            _updateRunning = true;
            var launchWasEnabled = LaunchButton.IsEnabled;
            MoreButton.IsEnabled = false;
            LaunchButton.IsEnabled = false;

            try
            {
                if (ShowIfRocketLeagueRunning("Apply custom files", "applying custom files"))
                    return;

                if (!TryFindInstallRoot(out var installRoot, out var searchDetails))
                {
                    MessageBox.Show(this,
                        "Couldn't find your Rocket League install folder.\n\n" + searchDetails,
                        "Apply custom files", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var customDir = Path.Combine(_accountsDirectory, "custom-files");
                Directory.CreateDirectory(customDir);

                var result = await Task.Run(() => ApplyCustomFiles(installRoot));
                if (result.Length == 0)
                {
                    MessageBox.Show(this,
                        "There are no custom files to apply.\n\nPut your custom files in this folder and try again:\n" + customDir,
                        "Apply custom files", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                MessageBox.Show(this, result, "Apply custom files", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                AppLog.Write("CustomFilesButton_Click", ex);
                MessageBox.Show(this, $"Unable to apply custom files: {ex.Message}",
                    "Apply custom files", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _updateRunning = false;
                MoreButton.IsEnabled = true;
                LaunchButton.IsEnabled = launchWasEnabled;
            }
        }

        private bool _updateCheckRunning;

        // ---- Update-available dot ------------------------------------------------------------
        // On startup, if the update feature has already been set up (Legendary downloaded, Epic
        // login done, install imported), quietly ask Epic whether a newer Rocket League exists and
        // show a green dot on the Update button. Nothing is downloaded or installed, and nothing
        // happens at all before the one-time setup has been done.
        private async void MainWindow_CheckForUpdate(object sender, RoutedEventArgs e)
        {
            // Let the window finish drawing first, so it appears straight away.
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);

            // Nothing works without Slipstream, so offer the setup card straight away if it's missing.
            if (!File.Exists(SlipstreamExePath))
                OpenSetupPanel();

            // Housekeeping runs in the background so it can't hold the window up. If a previous
            // session ended without switching the name changer's proxy off (crash, killed process),
            // the Windows proxy settings are put back before any update check goes online.
            var proxyRestored = await Task.Run(() =>
            {
                LauncherUpdater.CleanUpTemporaryFiles();
                return NameChangerService.RecoverIfNeeded();
            });

            if (!proxyRestored)
                ShowProxyWarning();

            _ = CheckForLauncherUpdateAsync();
            await CheckForRocketLeagueUpdateAsync();
        }

        private async Task CheckForRocketLeagueUpdateAsync()
        {
            if (_updateCheckRunning || _updateRunning)
                return;

            if (!File.Exists(LegendaryExePath) ||
                !File.Exists(Path.Combine(LegendaryConfigDir, "user.json")) ||
                !IsRocketLeagueImported())
                return;

            _updateCheckRunning = true;
            try
            {
                var haveInstallRoot = TryFindInstallRoot(out var installRoot, out _);

                var updateAvailable = await Task.Run(() =>
                {
                    // The Epic Games Launcher updates the game without telling Legendary. Bring
                    // Legendary's record up to date first, so it doesn't report a false update.
                    if (haveInstallRoot)
                        SyncLegendaryWithEpic(installRoot);

                    return QueryUpdateAvailable(haveInstallRoot ? installRoot : null);
                });
                if (updateAvailable == null)
                    return; // couldn't tell (offline, etc.): leave the button as it is

                _rocketLeagueUpdateAvailable = updateAvailable == true;
                RefreshUpdateDot();
                UpdateMenuItem.Header = updateAvailable == true
                    ? "Update Rocket League (new version available)"
                    : "Update Rocket League";
            }
            catch
            {
                // The check is only a convenience; never bother the user with it.
            }
            finally
            {
                _updateCheckRunning = false;
            }
        }

        private async Task WaitForUpdateCheckAsync()
        {
            while (_updateCheckRunning)
                await Task.Delay(200);
        }

        // Runs "legendary list-installed --check-updates --csv" and reads the "Update available"
        // column of the Rocket League row. Returns null if the answer couldn't be determined.
        private bool? QueryUpdateAvailable(string? installRoot)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = LegendaryExePath,
                WorkingDirectory = _accountsDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            startInfo.ArgumentList.Add("list-installed");
            startInfo.ArgumentList.Add("--check-updates");
            startInfo.ArgumentList.Add("--csv");
            startInfo.Environment["LEGENDARY_CONFIG_PATH"] = LegendaryConfigDir;
            startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
            startInfo.Environment["PYTHONUTF8"] = "1";

            using var process = Process.Start(startInfo);
            if (process == null)
                return null;

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync(); // drained so the process can't block on a full pipe

            if (!process.WaitForExit(60_000))
            {
                try { process.Kill(true); } catch { }
                return null;
            }

            if (process.ExitCode != 0)
                return null;

            _ = stderr;
            var lines = stdout.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length < 2)
                return null;

            var header = ParseCsvLine(lines[0]);
            var nameIndex = header.IndexOf("App name");
            var installedIndex = header.IndexOf("Installed version");
            var availableIndex = header.IndexOf("Available version");
            var updateIndex = header.IndexOf("Update available");
            if (nameIndex < 0 || updateIndex < 0)
                return null;

            foreach (var line in lines.Skip(1))
            {
                var fields = ParseCsvLine(line);
                if (fields.Count <= Math.Max(nameIndex, updateIndex))
                    continue;
                if (!string.Equals(fields[nameIndex], RocketLeagueAppName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var updateAvailable = string.Equals(fields[updateIndex], "True",
                    StringComparison.OrdinalIgnoreCase);

                // Legendary's "Update available" flag only compares version strings. Decide from the
                // full build order (Update, CL, hotfix) instead, using the newer of Legendary's and
                // Epic's installed record so a stale Epic record can't hide the real installed build.
                if (installedIndex >= 0 && fields.Count > installedIndex &&
                    availableIndex >= 0 && fields.Count > availableIndex &&
                    TryParseBuildVersion(fields[installedIndex], out var installed) &&
                    TryParseBuildVersion(fields[availableIndex], out var available))
                {
                    if (installRoot != null)
                    {
                        var epicVersion = GetEpicInstalledVersion(installRoot);
                        if (TryParseBuildVersion(epicVersion, out var epic) &&
                            epic.CompareTo(installed) > 0)
                            installed = epic;
                    }

                    return available.CompareTo(installed) > 0;
                }

                // Fallback if Legendary's record couldn't be refreshed: Epic's own record says the
                // installed build is already the one Legendary calls available.
                if (updateAvailable && installRoot != null &&
                    availableIndex >= 0 && fields.Count > availableIndex)
                {
                    var epicVersion = GetEpicInstalledVersion(installRoot);
                    if (epicVersion != null &&
                        string.Equals(epicVersion, fields[availableIndex], StringComparison.OrdinalIgnoreCase))
                        return false;
                }

                return updateAvailable;
            }

            return null;
        }

        // Minimal CSV line reader (handles quoted fields and doubled quotes).
        private static List<string> ParseCsvLine(string line)
        {
            var fields = new List<string>();
            var current = new System.Text.StringBuilder();
            var inQuotes = false;

            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                if (inQuotes)
                {
                    if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else if (c == '"')
                    {
                        inQuotes = false;
                    }
                    else
                    {
                        current.Append(c);
                    }
                }
                else if (c == '"')
                {
                    inQuotes = true;
                }
                else if (c == ',')
                {
                    fields.Add(current.ToString());
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }

            fields.Add(current.ToString());
            return fields;
        }

        // ---- Verify / repair -------------------------------------------------------------------
        private async void RepairButton_Click(object sender, RoutedEventArgs e)
        {
            if (_updateRunning)
                return;

            _updateRunning = true;
            var launchWasEnabled = LaunchButton.IsEnabled;
            MoreButton.IsEnabled = false;
            LaunchButton.IsEnabled = false;

            try
            {
                await RunRocketLeagueRepairAsync();
            }
            catch (Exception ex)
            {
                AppLog.Write("RepairButton_Click", ex);
                MessageBox.Show(this, $"Unable to repair Rocket League: {ex.Message}",
                    "Repair failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _updateRunning = false;
                MoreButton.IsEnabled = true;
                LaunchButton.IsEnabled = launchWasEnabled;
            }
        }

        private async Task RunRocketLeagueRepairAsync()
        {
            if (ShowIfRocketLeagueRunning("Verify / repair", "repairing"))
                return;

            if (!TryFindInstallRoot(out var installRoot, out var searchDetails))
            {
                MessageBox.Show(this,
                    "Couldn't find your Rocket League install folder.\n\n" + searchDetails,
                    "Verify / repair", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!File.Exists(LegendaryExePath) ||
                !File.Exists(Path.Combine(LegendaryConfigDir, "user.json")) ||
                !IsRocketLeagueImported())
            {
                MessageBox.Show(this,
                    "Repair needs the one-time setup (Legendary, Epic login and importing your install) " +
                    "that the Update button does first.\n\nClick the Update button once, then try again.",
                    "Verify / repair", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var answer = MessageBox.Show(this,
                "This checks every Rocket League file against Epic's official version and re-downloads " +
                "any that differ.\n\n" +
                "That also resets files you've edited by hand (custom files, edited .ini files) back " +
                "to stock. Only the files in your custom-files folder are put back automatically " +
                "afterwards; other edited files, such as .ini files, are not.\n\nContinue?",
                "Verify / repair", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
                return;

            await WaitForUpdateCheckAsync();

            // Repair uses Legendary's installed manifest. Make sure it points at the build that is
            // actually installed, especially after an update done through Epic.
            SyncLegendaryWithEpic(installRoot);

            var exitCode = await RunRocketLeagueRepairWithRetryAsync();
            if (exitCode != 0)
            {
                MessageBox.Show(this, "The repair didn't finish. Check your internet connection and try again.",
                    "Verify / repair", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var customResult = await Task.Run(() => ApplyCustomFiles(installRoot));
            MessageBox.Show(this,
                "Rocket League's files were checked." + (customResult.Length > 0 ? "\n\n" + customResult : ""),
                "Verify / repair", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private async Task<int> RunRocketLeagueRepairWithRetryAsync()
        {
            const int maxAttempts = 3;
            var repairFile = Path.Combine(LegendaryConfigDir, "tmp", $"{RocketLeagueAppName}.repair");

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                var exitCode = await RunLegendaryAsync(
                    $"-y repair {RocketLeagueAppName} --dl-timeout {LegendaryApiTimeoutSeconds}",
                    pauseOnError: false);
                if (exitCode == 0)
                    return 0;

                // Legendary writes Sugar.repair once the verification pass finishes. If the repair
                // fails after that (for example an Epic request timing out), running it again skips
                // the long verification and resumes the repair. Do that automatically instead of
                // making the user start Verify / repair again.
                if (attempt >= maxAttempts || !File.Exists(repairFile))
                {
                    AppLog.Write($"RunRocketLeagueRepair: attempt {attempt} failed (exit code {exitCode}); " +
                                 $"repair file present: {File.Exists(repairFile)}");
                    return exitCode;
                }

                AppLog.Write($"RunRocketLeagueRepair: attempt {attempt} failed (exit code {exitCode}), " +
                             "retrying with the existing repair file.");
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt));
            }

            return 1;
        }

        // Shows its own message, naming the process, only when Rocket League really is running.
        private bool ShowIfRocketLeagueRunning(string title, string action)
        {
            foreach (var name in new[] { "RocketLeague", "RocketLeague_EAC" })
            {
                var found = Process.GetProcessesByName(name);
                try
                {
                    if (found.Length > 0)
                    {
                        MessageBox.Show(this,
                            $"Rocket League is running ({name}.exe, process {found[0].Id}).\n\nClose it before {action}.",
                            title, MessageBoxButton.OK, MessageBoxImage.Information);
                        return true;
                    }
                }
                finally
                {
                    foreach (var process in found)
                        process.Dispose();
                }
            }

            return false;
        }

        private async Task RunRocketLeagueUpdateAsync()
        {
            if (ShowIfRocketLeagueRunning("Update Rocket League", "updating"))
                return;

            if (!TryFindInstallRoot(out var installRoot, out var searchDetails))
            {
                MessageBox.Show(this,
                    "Couldn't find your Rocket League install folder.\n\n" + searchDetails,
                    "Update Rocket League", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await WaitForUpdateCheckAsync();

            // 1) Legendary itself
            if (!File.Exists(LegendaryExePath))
            {
                var answer = MessageBox.Show(this,
                    "Updating uses Legendary, a small open-source tool that talks to Epic's servers.\n\n" +
                    "Download it now into the launcher folder?",
                    "Update Rocket League", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes)
                    return;

                await DownloadLegendaryAsync();
            }

            Directory.CreateDirectory(LegendaryConfigDir);

            // 2) One-time Epic login (separate from the Slipstream accounts)
            if (!File.Exists(Path.Combine(LegendaryConfigDir, "user.json")))
            {
                MessageBox.Show(this,
                    "First-time setup: log in to Epic.\n\n" +
                    "A browser window will open. Log in, then copy the 'authorizationCode' value " +
                    "and paste it into the black console window that appears.\n\n" +
                    "Any account that has Rocket League works.",
                    "Update Rocket League", MessageBoxButton.OK, MessageBoxImage.Information);

                await RunLegendaryAsync("auth");

                if (!File.Exists(Path.Combine(LegendaryConfigDir, "user.json")))
                {
                    MessageBox.Show(this, "Epic login didn't complete. Try the update button again.",
                        "Update Rocket League", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            // 3) One-time: tell Legendary about the existing install (verifies the files, takes a while)
            if (!IsRocketLeagueImported())
            {
                MessageBox.Show(this,
                    "Legendary needs to scan your existing Rocket League install once.\n\n" +
                    "This checks every game file and can take several minutes. " +
                    "Let the console window finish.",
                    "Update Rocket League", MessageBoxButton.OK, MessageBoxImage.Information);

                var importExit = await RunLegendaryAsync($"-y import {RocketLeagueAppName} \"{installRoot}\"");
                if (importExit != 0 || !IsRocketLeagueImported())
                {
                    MessageBox.Show(this, "Importing the existing install failed. See the console output for details.",
                        "Update Rocket League", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            // The Epic Games Launcher may have updated the game without telling Legendary; refresh
            // its record first so the update check and delta patching see the real installed build.
            SyncLegendaryWithEpic(installRoot);

            // 4) The actual update (does nothing if you're already on the latest version)
            var updateExit = await RunLegendaryAsync(
                $"-y update {RocketLeagueAppName} --dl-timeout {LegendaryApiTimeoutSeconds}");
            if (updateExit == 0)
            {
                _rocketLeagueUpdateAvailable = false;
                RefreshUpdateDot();
                UpdateMenuItem.Header = "Update Rocket League";

                // 5) Put your custom files back over the stock ones
                var customResult = await Task.Run(() => ApplyCustomFiles(installRoot));

                MessageBox.Show(this,
                    "Rocket League is up to date." + (customResult.Length > 0 ? "\n\n" + customResult : ""),
                    "Update Rocket League", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(this, "The update didn't finish. See the console output for details.",
                    "Update Rocket League", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // Install root = the folder that contains both "Binaries" and "TAGame", found by walking up
        // from the executable path stored in the account files (normally
        // <root>\Binaries\Win64\RocketLeague(_EAC).exe). If nothing is found, "details" says exactly
        // what was checked so the message is based on facts, not a guess.
        private bool TryFindInstallRoot(out string installRoot, out string details)
        {
            installRoot = string.Empty;

            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(_selectedAccount))
                candidates.Add(_selectedAccount);
            candidates.AddRange(GetDiskAccounts());

            var checkedLines = new List<string>();

            foreach (var account in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var exePath = GetRocketLeaguePath(LoadAccountConfig(account));
                    if (string.IsNullOrWhiteSpace(exePath))
                        continue; // not an account file, or an account with no game path yet

                    var dir = Path.GetDirectoryName(exePath);
                    for (var i = 0; i < 5 && !string.IsNullOrEmpty(dir); i++, dir = Path.GetDirectoryName(dir))
                    {
                        if (Directory.Exists(Path.Combine(dir, "Binaries")) &&
                            Directory.Exists(Path.Combine(dir, "TAGame")))
                        {
                            installRoot = dir;
                            details = string.Empty;
                            return true;
                        }
                    }

                    checkedLines.Add($"- {account}: {exePath} (no folder with Binaries and TAGame above it" +
                                     (File.Exists(exePath) ? ")" : "; that file doesn't exist)"));
                }
                catch (Exception ex)
                {
                    AppLog.Write("TryFindInstallRoot", ex);
                    checkedLines.Add($"- {account}: couldn't read the account file ({ex.Message})");
                }
            }

            details = checkedLines.Count == 0
                ? "None of your account files has a 'rocket_league_path' set. Set up an account first."
                : "Checked:\n" + string.Join("\n", checkedLines.Take(5));
            return false;
        }

        // Everything in the "custom-files" folder (next to the launcher), whatever the file type,
        // except hidden or system files such as desktop.ini.
        private string[] GetCustomFiles()
        {
            var folder = Path.Combine(_accountsDirectory, "custom-files");
            if (!Directory.Exists(folder))
                return Array.Empty<string>();

            return Directory.GetFiles(folder)
                .Where(file => (File.GetAttributes(file) & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .Where(file => !Path.GetFileName(file).Equals(CustomTargetsFileName, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        // Copies every custom file over the game file with the same name. A file goes to the folder
        // chosen for it (Setup > Custom files), otherwise to TAGame\CookedPCConsole, otherwise to
        // wherever the game keeps a file of that name under TAGame. Files that are already identical
        // are left alone. A file is NEVER copied where the game has no file with that name; those
        // are reported instead, together with game files whose names are almost the same.
        private string ApplyCustomFiles(string installRoot)
        {
            var sources = GetCustomFiles();
            if (sources.Length == 0)
                return string.Empty;

            var targets = LoadCustomTargets();
            var applied = 0;
            var alreadyApplied = 0;
            var missing = new List<string>();
            var failed = new List<string>();

            foreach (var source in sources)
            {
                var name = Path.GetFileName(source);

                try
                {
                    var target = FindCustomTarget(installRoot, name, targets,
                        out var searchedFolder, out var searchedLabel);

                    if (target == null)
                    {
                        var similar = FindSimilarFileNames(searchedFolder, name);
                        missing.Add($"{name} (not in {searchedLabel})" +
                                    (similar.Count > 0 ? ", similar: " + string.Join(", ", similar) : string.Empty));
                        continue;
                    }

                    if (FilesAreIdentical(source, target))
                    {
                        alreadyApplied++;
                        continue;
                    }

                    File.Copy(source, target, overwrite: true);
                    applied++;
                }
                catch
                {
                    failed.Add(name);
                }
            }

            var lines = new List<string>();
            if (applied > 0)
                lines.Add($"Applied {applied} custom file(s).");
            if (alreadyApplied > 0)
                lines.Add($"{alreadyApplied} custom file(s) were already in place.");
            if (missing.Count > 0)
            {
                lines.Add("Not applied, the game has no file with that name:");
                lines.AddRange(missing.Take(5).Select(m => "- " + m));
                if (missing.Count > 5)
                    lines.Add($"...and {missing.Count - 5} more.");
                lines.Add("If a file is somewhere else, pick its folder under Setup > Custom files.");
            }
            if (failed.Count > 0)
                lines.Add("Couldn't copy: " + string.Join(", ", failed));

            return string.Join("\n", lines);
        }

        private static bool FilesAreIdentical(string a, string b)
        {
            var infoA = new FileInfo(a);
            var infoB = new FileInfo(b);
            if (infoA.Length != infoB.Length)
                return false;

            using var streamA = File.OpenRead(a);
            using var streamB = File.OpenRead(b);
            using var sha = System.Security.Cryptography.SHA256.Create();
            return sha.ComputeHash(streamA).SequenceEqual(sha.ComputeHash(streamB));
        }

        private bool IsRocketLeagueImported()
        {
            try
            {
                var installedJson = Path.Combine(LegendaryConfigDir, "installed.json");
                if (!File.Exists(installedJson))
                    return false;

                var root = JsonNode.Parse(File.ReadAllText(installedJson)) as JsonObject;
                return root != null && root.ContainsKey(RocketLeagueAppName);
            }
            catch
            {
                return false;
            }
        }

        // What the Epic Games Launcher itself says is installed. Its .item files live in ProgramData
        // and are the most reliable record after an update done through the Epic client.
        private sealed record EpicInstallInfo(string Version, string ManifestPath,
            IReadOnlyList<string> BaseUrls, long InstallSize, bool NeedsValidation, bool Incomplete);

        private static EpicInstallInfo? FindEpicInstall(string installRoot)
        {
            try
            {
                var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                if (string.IsNullOrWhiteSpace(programData))
                    return null;

                var folder = Path.Combine(programData, "Epic", "EpicGamesLauncher", "Data", "Manifests");
                if (!Directory.Exists(folder))
                    return null;

                EpicInstallInfo? best = null;
                var bestStamp = DateTime.MinValue;

                foreach (var file in Directory.EnumerateFiles(folder, "*.item"))
                {
                    try
                    {
                        var info = ReadEpicInstallItem(file, installRoot);
                        if (info == null || info.Incomplete)
                            continue;

                        var stamp = File.GetLastWriteTimeUtc(file);
                        if (best == null || stamp > bestStamp)
                        {
                            best = info;
                            bestStamp = stamp;
                        }
                    }
                    catch
                    {
                        // A single unreadable .item must not stop the search.
                    }
                }

                return best;
            }
            catch
            {
                return null;
            }
        }

        private static EpicInstallInfo? ReadEpicInstallItem(string path, string installRoot)
        {
            var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (node == null)
                return null;

            if (!string.Equals(GetString(node, "AppName"), RocketLeagueAppName,
                    StringComparison.OrdinalIgnoreCase))
                return null;

            if (!SamePath(GetString(node, "InstallLocation"), installRoot))
                return null;

            var version = GetString(node, "AppVersionString");
            if (string.IsNullOrWhiteSpace(version))
                return null;

            var manifestPath = GetString(node, "CompleteManifestPath");
            if (string.IsNullOrWhiteSpace(manifestPath))
            {
                var location = GetString(node, "ManifestLocation");
                var guid = GetString(node, "InstallationGuid");
                if (!string.IsNullOrWhiteSpace(location) && !string.IsNullOrWhiteSpace(guid))
                    manifestPath = Path.Combine(location, guid + ".manifest");
                else if (!string.IsNullOrWhiteSpace(guid))
                    manifestPath = Path.Combine(installRoot, ".egstore", guid + ".manifest");
            }

            if (string.IsNullOrWhiteSpace(manifestPath))
                return null;

            var baseUrls = new List<string>();
            if (node["BaseURLs"] is JsonArray urls)
            {
                foreach (var value in urls)
                {
                    var url = value?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(url))
                        baseUrls.Add(url);
                }
            }

            return new EpicInstallInfo(version, manifestPath, baseUrls,
                GetLong(node, "InstallSize"),
                GetBool(node, "bNeedsValidation"),
                GetBool(node, "bIsIncompleteInstall"));
        }

        // Keeps Legendary's own record in step with an install the Epic Games Launcher updated.
        // Game files are never touched here; only legendary-config's installed.json and manifest
        // copy are changed. Returns true when something was updated.
        private bool SyncLegendaryWithEpic(string installRoot)
        {
            try
            {
                var installedJson = Path.Combine(LegendaryConfigDir, "installed.json");
                if (!File.Exists(installedJson))
                    return false;

                var epic = FindEpicInstall(installRoot);
                if (epic == null)
                    return false;

                var root = JsonNode.Parse(File.ReadAllText(installedJson)) as JsonObject;
                if (root?[RocketLeagueAppName] is not JsonObject entry)
                    return false;

                var legendaryVersion = GetString(entry, "version");
                var sameVersion = string.Equals(legendaryVersion, epic.Version,
                    StringComparison.OrdinalIgnoreCase);
                if (!sameVersion && !ShouldUseEpicVersion(epic.Version, legendaryVersion))
                    return false; // Legendary is ahead: don't downgrade its record to an old Epic one

                if (!File.Exists(epic.ManifestPath))
                    return false;
                if (!OfficialStock.TryReadBuildInfo(epic.ManifestPath, out var appName, out var buildVersion))
                    return false;
                if (!appName.StartsWith(RocketLeagueAppName, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(buildVersion, epic.Version, StringComparison.OrdinalIgnoreCase))
                {
                    AppLog.Write("LegendarySync: Epic's manifest does not match its recorded version; not syncing.");
                    return false;
                }

                var manifestFolder = Path.Combine(LegendaryConfigDir, "manifests");
                var manifestTarget = Path.Combine(manifestFolder,
                    $"{RocketLeagueAppName}_Windows_{epic.Version}.manifest");

                // Keep an existing copy when it already belongs to this build: Legendary re-saves
                // manifests in its own compression, so comparing file sizes would copy needlessly.
                var targetIsValid = false;
                if (File.Exists(manifestTarget) &&
                    OfficialStock.TryReadBuildInfo(manifestTarget, out var targetApp, out var targetBuild))
                {
                    targetIsValid =
                        targetApp.StartsWith(RocketLeagueAppName, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(targetBuild, epic.Version, StringComparison.OrdinalIgnoreCase);
                }

                var copiedManifest = false;
                if (!targetIsValid)
                {
                    Directory.CreateDirectory(manifestFolder);
                    var tempManifest = manifestTarget + ".tmp";
                    try
                    {
                        File.Copy(epic.ManifestPath, tempManifest, overwrite: true);
                        File.Move(tempManifest, manifestTarget, overwrite: true);
                        copiedManifest = true;
                    }
                    finally
                    {
                        if (File.Exists(tempManifest))
                            File.Delete(tempManifest);
                    }
                }

                if (sameVersion)
                    return copiedManifest;

                var backup = UniqueBackupPath(installedJson);
                File.Copy(installedJson, backup, overwrite: false);

                entry["version"] = epic.Version;
                if (epic.BaseUrls.Count > 0)
                {
                    var urls = new JsonArray();
                    foreach (var url in epic.BaseUrls)
                        urls.Add(url);
                    entry["base_urls"] = urls;
                }

                if (epic.InstallSize > 0)
                    entry["install_size"] = epic.InstallSize;
                if (!epic.NeedsValidation && !epic.Incomplete)
                    entry["needs_verification"] = false;

                var tempJson = installedJson + ".tmp";
                try
                {
                    File.WriteAllText(tempJson, root.ToJsonString(),
                        new System.Text.UTF8Encoding(false));
                    File.Move(tempJson, installedJson, overwrite: true);
                }
                finally
                {
                    if (File.Exists(tempJson))
                        File.Delete(tempJson);
                }

                AppLog.Write("LegendarySync: updated Legendary's Rocket League record from " +
                             (string.IsNullOrWhiteSpace(legendaryVersion) ? "(none)" : legendaryVersion) +
                             " to " + epic.Version + ".");
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Write("SyncLegendaryWithEpic", ex);
                return false;
            }
        }

        private static string? GetEpicInstalledVersion(string installRoot) =>
            FindEpicInstall(installRoot)?.Version;

        // Builds from Epic look like "++Prime+Update61-CL-537469-pchotfix1": the Update number,
        // the CL, then an optional hotfix number. Ordered as Epic ships them.
        private readonly record struct BuildVersion(decimal Update, long Cl, int Hotfix)
            : IComparable<BuildVersion>
        {
            public int CompareTo(BuildVersion other)
            {
                var result = Update.CompareTo(other.Update);
                if (result != 0)
                    return result;
                result = Cl.CompareTo(other.Cl);
                return result != 0 ? result : Hotfix.CompareTo(other.Hotfix);
            }
        }

        private static bool TryParseBuildVersion(string? version, out BuildVersion parsed)
        {
            parsed = default;
            if (string.IsNullOrWhiteSpace(version))
                return false;

            var match = Regex.Match(version,
                @"Update\s*(\d+(?:\.\d+)?)\s*-\s*CL\s*-\s*(\d+)(?:\s*-\s*(?:pc)?hotfix\s*(\d+))?",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success)
                return false;

            if (!decimal.TryParse(match.Groups[1].Value, NumberStyles.Number,
                    CultureInfo.InvariantCulture, out var update) ||
                !long.TryParse(match.Groups[2].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var cl))
                return false;

            var hotfix = 0;
            if (match.Groups[3].Success &&
                !int.TryParse(match.Groups[3].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out hotfix))
                return false;

            parsed = new BuildVersion(update, cl, hotfix);
            return true;
        }

        private static bool ShouldUseEpicVersion(string epicVersion, string? legendaryVersion)
        {
            if (string.IsNullOrWhiteSpace(legendaryVersion))
                return true;

            if (!TryParseBuildVersion(epicVersion, out var epic) ||
                !TryParseBuildVersion(legendaryVersion, out var legendary))
                return false; // don't guess when the version format is unknown

            return epic.CompareTo(legendary) >= 0;
        }

        private static string UniqueBackupPath(string path)
        {
            var basePath = path + ".before-rll-sync-" +
                           DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var candidate = basePath;
            var index = 2;
            while (File.Exists(candidate))
                candidate = basePath + "-" + index++;
            return candidate;
        }

        private static bool SamePath(string? first, string? second)
        {
            if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
                return false;

            try
            {
                var a = Path.GetFullPath(first)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var b = Path.GetFullPath(second)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static string? GetString(JsonObject node, string name)
        {
            try
            {
                return node[name]?.GetValue<string>();
            }
            catch
            {
                return null;
            }
        }

        private static long GetLong(JsonObject node, string name)
        {
            try
            {
                return node[name]?.GetValue<long>() ?? 0;
            }
            catch
            {
                return 0;
            }
        }

        private static bool GetBool(JsonObject node, string name)
        {
            try
            {
                return node[name]?.GetValue<bool>() ?? false;
            }
            catch
            {
                return false;
            }
        }

        private async Task DownloadLegendaryAsync()
        {
            var tempPath = LegendaryExePath + ".download";

            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("RLLauncher");

                await using (var source = await http.GetStreamAsync(LegendaryDownloadUrl))
                await using (var target = File.Create(tempPath))
                {
                    await source.CopyToAsync(target);
                }

                // Sanity check: a Windows executable starts with "MZ" and is several MB.
                var info = new FileInfo(tempPath);
                var header = new byte[2];
                using (var check = File.OpenRead(tempPath))
                    _ = check.Read(header, 0, 2);

                if (info.Length < 1_000_000 || header[0] != (byte)'M' || header[1] != (byte)'Z')
                    throw new InvalidDataException("The downloaded file doesn't look like a valid program.");

                File.Move(tempPath, LegendaryExePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }

        // Runs legendary.exe in a visible console window (so you can see progress and paste
        // the login code). If it fails, the window stays open until a key is pressed, unless
        // pauseOnError is false (the caller then reports the failure itself).
        private Task<int> RunLegendaryAsync(string arguments, bool pauseOnError = true)
        {
            var failureCommand = pauseOnError
                ? "echo. & echo Something went wrong - see the messages above. & pause & exit /b 1"
                : "exit /b 1";
            var commandLine =
                $"/c \"\"{LegendaryExePath}\" -A {LegendaryApiTimeoutSeconds} {arguments} & if errorlevel 1 ({failureCommand})\"";

            var startInfo = new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                Arguments = commandLine,
                WorkingDirectory = _accountsDirectory,
                UseShellExecute = false,
                CreateNoWindow = false
            };
            startInfo.Environment["LEGENDARY_CONFIG_PATH"] = LegendaryConfigDir;

            var process = Process.Start(startInfo)
                          ?? throw new InvalidOperationException("Couldn't start Legendary.");

            return Task.Run(() =>
            {
                process.WaitForExit();
                var code = process.ExitCode;
                process.Dispose();
                return code;
            });
        }
    }
}
