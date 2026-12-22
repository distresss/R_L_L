// RL Launcher - MainWindow.Setup.cs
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
using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RLLauncher
{
    // Setup checklist: shows what the launcher needs (Slipstream, Legendary, Epic login, linked
    // game) and fixes what it can with one click. It reuses the steps the update button runs.
    public partial class MainWindow
    {
        private const string SlipstreamDownloadUrl =
            "https://github.com/jun-eau/Slipstream/releases/latest/download/Slipstream.exe";

        private const double ToolPanelExtraHeight = 140;

        private bool _toolPanelOpen;
        private bool _setupBusy;

        // Problems found by "Verify" (item title -> what's wrong). Cleared when that item is fixed.
        private readonly Dictionary<string, string> _verifyProblems = new();
        private string? _setupNote;

        private string SlipstreamExePath => Path.Combine(_accountsDirectory, "slipstream.exe");

        // Optional items are shown but never counted as "missing" and skipped by "Fix everything".
        private sealed record SetupItem(
            string Title,
            string Description,
            Func<bool> IsDone,
            string ActionLabel,
            Func<Task> Fix,
            bool Optional = false,
            bool ShowActionWhenDone = false,
            string? ActionTip = null,
            Func<string?>? Health = null);

        // ---- Taller cards (Setup, Backup) ---------------------------------------------------------
        // These cards need more room than the normal window offers, so the window grows while
        // one is open and goes back afterwards.
        private double? _toolPanelRestoreTop;

        private void OpenToolPanel(Grid panel, double? extraHeight = null)
        {
            CancelRename();
            CloseAccountPanelImmediate();
            CollapseAllAddViews();
            CloseNameChangerPanelsImmediate();

            _toolPanelOpen = true;
            BeginAnimation(HeightProperty, null);

            var targetHeight = CollapsedWindowHeight + (extraHeight ?? ToolPanelExtraHeight);

            // A tall card can push the window past the bottom of the screen. Lift it instead so the
            // whole card stays reachable, and remember where to put it back on close.
            var workArea = SystemParameters.WorkArea;
            if (Top + targetHeight > workArea.Bottom)
            {
                _toolPanelRestoreTop ??= Top;
                Top = Math.Max(workArea.Top, workArea.Bottom - targetHeight);
            }

            var currentHeight = ActualHeight > 0 ? ActualHeight : CollapsedWindowHeight;
            BeginAnimation(HeightProperty, new DoubleAnimation(currentHeight, targetHeight,
                TimeSpan.FromMilliseconds(190))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });

            ShowOverlay(panel);
        }

        private void CloseToolPanel(Grid panel)
        {
            _toolPanelOpen = false;
            HideOverlay(panel, () =>
            {
                if (!_toolPanelOpen && !_accountPanelOpen)
                {
                    var currentHeight = ActualHeight;
                    var animation = new DoubleAnimation(currentHeight, CollapsedWindowHeight,
                        TimeSpan.FromMilliseconds(170))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
                    };
                    animation.Completed += (_, _) =>
                    {
                        BeginAnimation(HeightProperty, null);
                        Height = CollapsedWindowHeight;
                        if (_toolPanelRestoreTop is double restoreTop)
                        {
                            Top = restoreTop;
                            _toolPanelRestoreTop = null;
                        }
                    };
                    BeginAnimation(HeightProperty, animation);
                }
            });
        }

        // ---- Menu / buttons ------------------------------------------------------------------------
        private void SetupMenuItem_Click(object sender, RoutedEventArgs e)
        {
            OpenSetupPanel();
        }

        private void OpenSetupPanel()
        {
            _setupNote = null;
            RebuildSetupRows();
            SetupSubtitle.Text = GetSetupSubtitle();
            OpenToolPanel(SetupPanel);
        }

        private void SetupCloseButton_Click(object sender, RoutedEventArgs e)
        {
            if (_setupBusy)
                return;

            CloseToolPanel(SetupPanel);
        }

        private async void SetupFixAllButton_Click(object sender, RoutedEventArgs e)
        {
            // With everything in place the button is "Verify"; otherwise "Complete setup" / "Repair".
            if (BuildSetupItems().Where(i => !i.Optional).All(IsOk))
            {
                await RunSetupAsync(VerifySetupAsync);
                return;
            }

            await RunSetupAsync(async () =>
            {
                foreach (var item in BuildSetupItems())
                {
                    if (item.Optional || IsOk(item))
                        continue;

                    await item.Fix();
                    _verifyProblems.Remove(item.Title);
                    RebuildSetupRows();

                    // Stop at the first step that still isn't done: it needs the user.
                    if (!IsOk(item))
                        break;
                }
            });
        }

        // ---- Health checks --------------------------------------------------------------------------
        // An item is "ok" when it is there AND not damaged. A file that exists but is cut short or
        // unreadable counts as a problem, and the item then offers "Repair".
        private string? ProblemOf(SetupItem item)
        {
            if (!item.IsDone())
                return null; // missing is not "damaged"

            return item.Health?.Invoke() ?? _verifyProblems.GetValueOrDefault(item.Title);
        }

        private bool IsOk(SetupItem item) => item.IsDone() && ProblemOf(item) == null;

        private static string? ProgramFileProblem(string path, long minimumBytes)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                    return null;

                if (info.Length < minimumBytes)
                    return "The file is incomplete. Repair downloads it again.";

                var header = new byte[2];
                using (var stream = File.OpenRead(path))
                    _ = stream.Read(header, 0, 2);

                return header[0] == (byte)'M' && header[1] == (byte)'Z'
                    ? null
                    : "The file is damaged. Repair downloads it again.";
            }
            catch (Exception ex)
            {
                return "The file can't be read: " + ex.Message;
            }
        }

        private static string? JsonFileProblem(string path)
        {
            try
            {
                if (!File.Exists(path))
                    return null;

                return JsonNode.Parse(File.ReadAllText(path)) is JsonObject
                    ? null
                    : "The file is damaged.";
            }
            catch
            {
                return "The file is damaged.";
            }
        }

        private string? LoginProblem() =>
            JsonFileProblem(Path.Combine(LegendaryConfigDir, "user.json")) is { } p
                ? p + " Log in again."
                : null;

        private string? LinkProblem()
        {
            var path = Path.Combine(LegendaryConfigDir, "installed.json");
            if (JsonFileProblem(path) is { } damaged)
                return damaged + " Link the game again.";

            try
            {
                var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                if (root?[RocketLeagueAppName] is JsonObject entry &&
                    entry["install_path"] is JsonValue value &&
                    value.TryGetValue<string>(out var folder) &&
                    !string.IsNullOrWhiteSpace(folder) &&
                    !Directory.Exists(folder))
                {
                    return "The linked game folder no longer exists. Link the game again.";
                }
            }
            catch
            {
                return "The file is damaged. Link the game again.";
            }

            return null;
        }

        // A damaged file is kept as "<name>.bad" rather than deleted, then the step runs again.
        private static void SetAsideDamagedFile(string path)
        {
            try
            {
                if (JsonFileProblem(path) != null)
                    File.Move(path, path + ".bad", overwrite: true);
            }
            catch (Exception ex)
            {
                AppLog.Write("Couldn't set aside " + Path.GetFileName(path), ex);
            }
        }

        // "Verify": the quick checks above plus actually starting Legendary.
        private async Task VerifySetupAsync()
        {
            _verifyProblems.Clear();
            SetupSubtitle.Text = "Checking...";

            var legendaryProblem = await Task.Run(() => LegendaryRunProblem(LegendaryExePath, LegendaryConfigDir));
            if (legendaryProblem != null)
                _verifyProblems["Legendary"] = legendaryProblem;

            var problems = BuildSetupItems().Count(i => !i.Optional && !IsOk(i));
            _setupNote = problems == 0
                ? "Everything checks out."
                : problems == 1 ? "1 problem found. Press Repair." : $"{problems} problems found. Press Repair.";
        }

        private static string? LegendaryRunProblem(string exe, string configDir)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                startInfo.ArgumentList.Add("--version");
                startInfo.Environment["LEGENDARY_CONFIG_PATH"] = configDir;
                startInfo.Environment["PYTHONIOENCODING"] = "utf-8";

                using var process = Process.Start(startInfo);
                if (process == null)
                    return "Legendary couldn't be started. Repair downloads it again.";

                _ = process.StandardOutput.ReadToEndAsync();
                _ = process.StandardError.ReadToEndAsync();

                if (!process.WaitForExit(20_000))
                {
                    try { process.Kill(true); } catch { /* already gone */ }
                    return "Legendary doesn't respond. Repair downloads it again.";
                }

                return process.ExitCode == 0
                    ? null
                    : "Legendary doesn't run properly. Repair downloads it again.";
            }
            catch (Exception ex)
            {
                return "Legendary couldn't be started: " + ex.Message;
            }
        }

        private string GetSetupSubtitle()
        {
            if (_setupNote != null)
                return _setupNote;

            var required = BuildSetupItems().Where(i => !i.Optional).ToList();
            var ready = required.Count(IsOk);
            return ready == required.Count
                ? "Everything is set up."
                : $"{ready} of {required.Count} ready.";
        }

        // ---- Items -----------------------------------------------------------------------------------
        private bool HasLegendaryLogin() => File.Exists(Path.Combine(LegendaryConfigDir, "user.json"));

        private List<SetupItem> BuildSetupItems() => new()
        {
            new SetupItem("Slipstream", "Starts the game for each account.",
                () => File.Exists(SlipstreamExePath), "Download", FixSlipstreamAsync,
                ActionTip: "Download Slipstream",
                Health: () => ProgramFileProblem(SlipstreamExePath, 500_000)),
            new SetupItem("Legendary", "Checks for and installs game updates.",
                () => File.Exists(LegendaryExePath), "Download", FixLegendaryAsync,
                ActionTip: "Download Legendary",
                Health: () => ProgramFileProblem(LegendaryExePath, 1_000_000)),
            new SetupItem("Epic login", "Lets the launcher update the game.",
                HasLegendaryLogin, "Log in", FixLoginAsync,
                ActionTip: "Log in to Epic in your browser",
                Health: LoginProblem),
            new SetupItem("Game linked", "Connects your installed game to the updater.",
                IsRocketLeagueImported, "Link", FixLinkAsync,
                ActionTip: "Link your installed Rocket League to the updater",
                Health: LinkProblem),
            new SetupItem("Custom files",
                CustomFileCount() > 0
                    ? $"{CustomFileCount()} file(s) apply after updates and repairs. If that fails, apply them manually from the menu."
                    : "Optional. Files you add apply after updates and repairs.",
                () => CustomFileCount() > 0, "Manage", FixCustomFilesAsync,
                Optional: true, ShowActionWhenDone: true,
                ActionTip: "Add, remove or apply custom files")
        };

        private string CustomFilesFolder => Path.Combine(_accountsDirectory, "custom-files");

        // The same files the "Apply custom files" button and the update step copy into the game.
        private int CustomFileCount() => GetCustomFiles().Length;

        // Opens the card where the custom files and their folders are managed.
        private Task FixCustomFilesAsync()
        {
            OpenCustomFilesPanel();
            return Task.CompletedTask;
        }

        private async Task FixSlipstreamAsync()
        {
            try
            {
                SetupSubtitle.Text = "Downloading Slipstream...";
                await DownloadExecutableAsync(SlipstreamDownloadUrl, SlipstreamExePath, 500_000);
            }
            catch (Exception ex)
            {
                AppLog.Write("FixSlipstreamAsync", ex);
                MessageBox.Show(this, $"Slipstream couldn't be downloaded: {ex.Message}",
                    "Setup", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async Task FixLegendaryAsync()
        {
            try
            {
                SetupSubtitle.Text = "Downloading Legendary...";
                await DownloadLegendaryAsync();
            }
            catch (Exception ex)
            {
                AppLog.Write("FixLegendaryAsync", ex);
                MessageBox.Show(this, $"Legendary couldn't be downloaded: {ex.Message}",
                    "Setup", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async Task FixLoginAsync()
        {
            if (!File.Exists(LegendaryExePath))
            {
                MessageBox.Show(this, "Download Legendary first.", "Setup",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            Directory.CreateDirectory(LegendaryConfigDir);
            SetAsideDamagedFile(Path.Combine(LegendaryConfigDir, "user.json"));

            MessageBox.Show(this,
                "A browser window will open. Log in to Epic, then copy the 'authorizationCode' value " +
                "and paste it into the black console window that appears.\n\n" +
                "Any account that has Rocket League works.",
                "Setup", MessageBoxButton.OK, MessageBoxImage.Information);

            SetupSubtitle.Text = "Waiting for the Epic login...";
            await RunLegendaryAsync("auth");
        }

        private async Task FixLinkAsync()
        {
            if (!File.Exists(LegendaryExePath) || !HasLegendaryLogin())
            {
                MessageBox.Show(this, "Download Legendary and log in to Epic first.", "Setup",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!TryFindInstallRoot(out var installRoot, out var details))
            {
                MessageBox.Show(this,
                    "The launcher doesn't know where Rocket League is installed yet.\n\n" +
                    "Launch an account once so it can find the game, then come back here.\n\n" + details,
                    "Setup", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SetAsideDamagedFile(Path.Combine(LegendaryConfigDir, "installed.json"));

            MessageBox.Show(this,
                "Legendary needs to scan your existing Rocket League install once.\n\n" +
                "This checks every game file and can take several minutes. Let the console window finish.",
                "Setup", MessageBoxButton.OK, MessageBoxImage.Information);

            SetupSubtitle.Text = "Linking the game...";
            await RunLegendaryAsync($"-y import {RocketLeagueAppName} \"{installRoot}\"");
        }

        // ---- UI ------------------------------------------------------------------------------------------
        private void RebuildSetupRows()
        {
            SetupRows.Children.Clear();

            var items = BuildSetupItems();
            var required = items.Where(i => !i.Optional).ToList();
            var ready = required.Count(IsOk);
            var missing = required.Count - ready;
            var anyDamaged = required.Any(i => ProblemOf(i) != null);

            // The big button follows how far along things are:
            //   all in place                       -> Verify
            //   mostly missing (first-time set up) -> Complete setup
            //   something missing or damaged       -> Repair
            if (missing == 0)
            {
                SetupFixAllButton.Content = "Verify";
                SetupFixAllButton.ToolTip = "Check that everything is in place and not damaged";
            }
            else if (!anyDamaged && missing > ready)
            {
                SetupFixAllButton.Content = "Complete setup";
                SetupFixAllButton.ToolTip = "Do the missing steps one after another";
            }
            else
            {
                SetupFixAllButton.Content = "Repair";
                SetupFixAllButton.ToolTip = "Fix what is missing or damaged";
            }

            SetupFixAllButton.IsEnabled = true;

            foreach (var item in items)
            {
                var problem = ProblemOf(item);
                var done = item.IsDone() && problem == null;

                var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var icon = new System.Windows.Shapes.Path
                {
                    Width = 18,
                    Height = 18,
                    Stretch = Stretch.None,
                    StrokeThickness = 2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Stroke = (Brush)FindResource(done ? "TextBrush" : item.Optional ? "MutedBrush" : "InvalidTextBrush"),
                    Data = Geometry.Parse(done
                        ? "M 3.5,9.5 L 7,13 L 14.5,5"
                        : item.Optional
                            ? "M 4,9 L 14,9"
                            : "M 4.5,4.5 L 13.5,13.5 M 13.5,4.5 L 4.5,13.5")
                };
                row.Children.Add(icon);

                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock
                {
                    Text = item.Title,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("TextBrush")
                });
                text.Children.Add(new TextBlock
                {
                    Text = problem ?? item.Description,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = (Brush)FindResource(problem != null ? "InvalidTextBrush" : "MutedBrush")
                });
                Grid.SetColumn(text, 1);
                row.Children.Add(text);

                if (!done || item.ShowActionWhenDone)
                {
                    var capturedItem = item;
                    var button = new Button
                    {
                        Style = (Style)FindResource("RefreshButtonStyle"),
                        Width = 84,
                        Height = 30,
                        Margin = new Thickness(8, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        BorderBrush = (Brush)FindResource("BorderBrush"),
                        ToolTip = item.ActionTip ?? item.Title,
                        Content = new TextBlock
                        {
                            Text = problem != null ? "Repair" : item.ActionLabel,
                            FontSize = 12,
                            Foreground = (Brush)FindResource("PurpleSoftBrush")
                        }
                    };
                    button.Click += async (_, _) => await RunSetupAsync(async () =>
                    {
                        await capturedItem.Fix();
                        _verifyProblems.Remove(capturedItem.Title);
                        RebuildSetupRows();
                    });
                    Grid.SetColumn(button, 2);
                    row.Children.Add(button);
                }

                SetupRows.Children.Add(row);
            }
        }

        private async Task RunSetupAsync(Func<Task> work)
        {
            if (_setupBusy || _updateRunning)
                return;

            _setupBusy = true;
            _setupNote = null;
            _updateRunning = true; // keeps the update / repair buttons from running at the same time
            SetupPanel.IsEnabled = false;

            try
            {
                await work();
            }
            catch (Exception ex)
            {
                AppLog.Write("RunSetupAsync", ex);
                MessageBox.Show(this, $"Setup step failed: {ex.Message}", "Setup",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                RebuildSetupRows();
                SetupSubtitle.Text = GetSetupSubtitle();
                SetupPanel.IsEnabled = true;
                _updateRunning = false;
                _setupBusy = false;
            }
        }

        // Downloads a Windows program and only keeps it if it looks like one.
        private static async Task DownloadExecutableAsync(string url, string targetPath, long minimumBytes)
        {
            var tempPath = targetPath + ".download";

            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("RLLauncher");

                await using (var source = await http.GetStreamAsync(url))
                await using (var target = File.Create(tempPath))
                {
                    await source.CopyToAsync(target);
                }

                var header = new byte[2];
                using (var check = File.OpenRead(tempPath))
                    _ = check.Read(header, 0, 2);

                if (new FileInfo(tempPath).Length < minimumBytes || header[0] != (byte)'M' || header[1] != (byte)'Z')
                    throw new InvalidDataException("The downloaded file doesn't look like a valid program.");

                File.Move(tempPath, targetPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }
    }
}
