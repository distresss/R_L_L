// RL Launcher - MainWindow.GameMods.cs
// Copyright (C) 2026 distresss
// Portions derived from RocketSwap (https://github.com/RocketSwapDev/RocketSwap),
// Copyright (C) RocketSwap contributors. Licensed under GPL-3.0.
// Changes: ported/adapted to C#/.NET and integrated into RL Launcher.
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
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RLLauncher.GameMods;

namespace RLLauncher
{
    // Mod manager UI. Game file changes are handled by the classes in GameMods.
    public partial class MainWindow
    {
        private const string InstantSuiteResource = "RLLauncher.GameMods.Resources.InstantSuite.abc";
        // The Mod manager fits inside the normal window, so opening it never resizes the window.
        private const double GameModsPanelExtraHeight = 0;
        private const int PaletteSquares = 10;

        private bool _gameModsBusy;
        private bool _gameModsKeysBusy;
        private string? _gameModsKeysNote;
        private string? _gameModsSettingsNote;
        private string? _gameModsLobbyId;
        private string? _gameModsMatchMapId;
        private bool _customFilesFromModManager;

        // Status checks hash large game packages, so they run in the background. Only the newest
        // request may update the panel, and repeated checks reuse hashes of unchanged files.
        private sealed class GameModsStatusRequest
        {
            public string InstallRoot = string.Empty;
            public string? MatchMapId;
            public string? KeysNote;
            public string? SettingsNote;
        }

        private sealed class GameModsStatusResult
        {
            public string Text = string.Empty;
            public string Details = string.Empty;
        }

        private sealed class GameModsInspectionCacheEntry
        {
            public string ManifestStamp = string.Empty;
            public long Length;
            public DateTime LastWriteUtc;
            public GameModInspection Inspection = null!;
        }

        private GameModsStatusRequest? _gameModsStatusRequest;
        private CancellationTokenSource? _gameModsStatusCts;
        private int _gameModsStatusRequestId;
        private bool _gameModsStatusRunning;
        private bool _gameModsStatusPending;
        private string _gameModsInspectionStamp = string.Empty;
        private readonly Dictionary<string, GameModsInspectionCacheEntry> _gameModsInspectionCache =
            new(StringComparer.OrdinalIgnoreCase);

        // The custom car color rows (Primary and Secondary) as the person is editing them.
        private sealed class CarRowState
        {
            public bool Enabled;
            public bool Blend = true;
            public readonly Color[] Colors = new Color[PaletteSquares];
            public readonly bool[] Anchors = new bool[PaletteSquares];
        }

        private readonly CarRowState[] _carRows = { new CarRowState(), new CarRowState() };
        private int _carRowView;
        private ColorPickerPopup? _colorPicker;

        // Same closing-click guard as the More (...) menu: clicking a dropdown button while its
        // menu is open closes that menu on mouse-down, and the button Click on mouse-up must not
        // immediately reopen it. The press/close timestamps identify that single closing click.
        private FrameworkElement? _gameModsMenuButton;
        private ContextMenu? _gameModsMenu;
        private FrameworkElement? _gameModsMenuPressButton;
        private FrameworkElement? _gameModsClosedMenuButton;
        private DateTime _gameModsMenuPressAt = DateTime.MinValue;
        private DateTime _gameModsMenuClosedAt = DateTime.MinValue;

        private static string GameModsDataDirectory => GameModBackup.DefaultDataDirectory;

        private static string GameModsKeysFile => GameKeysService.KeysFile;

        // ---- Opening and closing --------------------------------------------------------------------

        private void GameModsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            // Choosing "Mod manager" again while it is open closes it, instead of replaying the
            // opening animation and looking like it reappeared.
            if (GameModsPanel.Visibility == Visibility.Visible)
            {
                if (!_gameModsBusy)
                    CloseToolPanel(GameModsPanel);
                return;
            }

            CancelRename();
            CloseAccountPanelImmediate();
            CollapseAllAddViews();
            CloseNameChangerPanelsImmediate();

            LoadGameModsPanel();
            OpenToolPanel(GameModsPanel, GameModsPanelExtraHeight);
            StartGameKeysRefresh();
            RefreshGameModsStatus();
        }

        private void GameModsCloseButton_Click(object sender, RoutedEventArgs e)
        {
            if (_gameModsBusy)
                return;

            CloseToolPanel(GameModsPanel);
        }

        private void LoadGameModsPanel()
        {
            if (!GameModSettings.TryLoad(GameModsDataDirectory, out var settings, out var error))
                _gameModsSettingsNote = error;
            else
                _gameModsSettingsNote = null;

            // The manifest says what is really installed. It is the source of truth, so a feature that
            // was applied without a settings file (or the other way round) still shows the right switch.
            if (TryFindInstallRoot(out var installRoot, out _))
            {
                var backup = new GameModBackup(installRoot, GameModsDataDirectory);

                var autoGg = backup.Inspect(AutoGgPatcher.PackagePath);
                if (autoGg.Status == GameModFileStatus.Applied)
                    settings.AutoGg = autoGg.Entry?.Features.Contains(AutoGgPatcher.Feature) == true;
                else if (autoGg.Status == GameModFileStatus.Original)
                    settings.AutoGg = false;

                var appearance = backup.Inspect(AppearancePatcher.PackagePath);
                if (appearance.Status == GameModFileStatus.Applied && appearance.Entry != null)
                {
                    settings.HideDemoEffects = appearance.Entry.Features.Contains(AppearancePatcher.HideDemoFeature);
                    settings.FlipResetEnabled = appearance.Entry.Features.Contains(AppearancePatcher.FlipResetFeature);
                    settings.PrimaryColorRowEnabled =
                        appearance.Entry.Features.Contains(AppearancePatcher.PrimaryColorRowFeature);
                    settings.SecondaryColorRowEnabled =
                        appearance.Entry.Features.Contains(AppearancePatcher.SecondaryColorRowFeature);
                }
                else if (appearance.Status == GameModFileStatus.Original)
                {
                    settings.HideDemoEffects = false;
                    settings.FlipResetEnabled = false;
                    settings.PrimaryColorRowEnabled = false;
                    settings.SecondaryColorRowEnabled = false;
                }

                var lobby = backup.Inspect(LobbyBackgroundPatcher.PackagePath);
                if (lobby.Status == GameModFileStatus.Applied && lobby.Entry != null &&
                    lobby.Entry.Features.Contains(LobbyBackgroundPatcher.Feature))
                {
                    settings.LobbyBackground ??= LobbyBackgrounds.Default.Id;
                }
                else if (lobby.Status is GameModFileStatus.Original or GameModFileStatus.Applied)
                {
                    settings.LobbyBackground = null;
                }

                var matchMap = new MatchMapPatcher(installRoot, GameModsDataDirectory, null);
                if (matchMap.AppliedFileCount == 0)
                {
                    settings.MatchMap = null;
                }
                else if (settings.MatchMap == null)
                {
                    settings.MatchMap = matchMap.RecordedDonor;
                }
            }

            // The performance-mode record is the source of truth for that switch too, including when
            // the game rewrote TASystemSettings.ini after the last apply.
            var performance = new PerformanceModePatcher(GameModsDataDirectory).Inspect();
            if (performance.Status is PerformanceModeStatus.Applied or PerformanceModeStatus.Modified
                or PerformanceModeStatus.Missing)
            {
                settings.PerformanceMode = true;
            }
            else if (performance.Status == PerformanceModeStatus.NotManaged)
            {
                settings.PerformanceMode = false;
            }

            GameModsAutoGgToggle.IsChecked = settings.AutoGg;
            GameModsHideDemoToggle.IsChecked = settings.HideDemoEffects;
            GameModsPerformanceToggle.IsChecked = settings.PerformanceMode;
            GameModsFlipToggle.IsChecked = settings.FlipResetEnabled;
            GameModsFlipColorBox.Text = "#" + settings.FlipResetColor.TrimStart('#').ToUpperInvariant();
            UpdateFlipColorSwatch(settings.FlipResetColor);
            LoadCarRow(_carRows[0], settings.PrimaryColorRowEnabled, settings.PrimaryColorRow);
            LoadCarRow(_carRows[1], settings.SecondaryColorRowEnabled, settings.SecondaryColorRow);
            RenderCarRow();
            _gameModsLobbyId = settings.LobbyBackground;
            UpdateGameModsLobbyButton();
            _gameModsMatchMapId = settings.MatchMap;
            UpdateGameModsMatchMapButton();
            UpdateCustomFilesSummary();
        }

        // ---- Tabs -----------------------------------------------------------------------------------

        // The pages sit in one cell, so the card keeps the same size whichever tab is open.
        private void GameModsTab_Checked(object sender, RoutedEventArgs e)
        {
            // Checked also fires while the window is still being built, before every page exists.
            if (GameModsPageGeneral == null || GameModsPageColours == null || GameModsPageArena == null)
                return;

            GameModsPageGeneral.Visibility = GameModsTabGeneral.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            GameModsPageColours.Visibility = GameModsTabColours.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            GameModsPageArena.Visibility = GameModsTabArena.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            _colorPicker?.Close();
        }

        // ---- Status ---------------------------------------------------------------------------------

        private void RefreshGameModsStatus()
        {
            if (_gameModsBusy)
                return;

            if (!GameModSettings.TryLoad(GameModsDataDirectory, out _, out var settingsError))
                _gameModsSettingsNote = settingsError;
            else
                _gameModsSettingsNote = null;

            if (!TryFindInstallRoot(out var installRoot, out var details))
            {
                CancelGameModsStatusRefresh();
                SetGameModsStatus("Rocket League folder not found.", "Rocket League folder not found.\n" + details);
                return;
            }

            _gameModsStatusRequest = new GameModsStatusRequest
            {
                InstallRoot = installRoot,
                MatchMapId = _gameModsMatchMapId,
                KeysNote = _gameModsKeysNote,
                SettingsNote = _gameModsSettingsNote
            };
            _gameModsStatusRequestId++;

            if (string.IsNullOrEmpty(GameModsStatusText.Text))
                SetGameModsStatus(_gameModsKeysNote ?? "Checking game files...");

            if (_gameModsStatusRunning)
            {
                _gameModsStatusPending = true;
                return;
            }

            StartGameModsStatusRefresh();
        }

        private void CancelGameModsStatusRefresh()
        {
            _gameModsStatusRequestId++;
            _gameModsStatusPending = false;
            _gameModsStatusCts?.Cancel();
        }

        private void StartGameModsStatusRefresh()
        {
            if (_gameModsStatusRequest == null)
                return;

            _gameModsStatusPending = false;
            _gameModsStatusRunning = true;
            var request = _gameModsStatusRequest;
            var id = _gameModsStatusRequestId;
            var cts = new CancellationTokenSource();
            _gameModsStatusCts = cts;
            _ = RunGameModsStatusRefreshAsync(request, id, cts);
        }

        private async Task RunGameModsStatusRefreshAsync(GameModsStatusRequest request, int id,
            CancellationTokenSource cts)
        {
            GameModsStatusResult? result = null;
            try
            {
                result = await Task.Run(() => BuildGameModsStatus(request, cts.Token));
            }
            catch (OperationCanceledException)
            {
                // A newer request or a file-changing operation superseded this check.
            }
            catch (Exception ex)
            {
                AppLog.Write("RefreshGameModsStatus", ex);
            }
            finally
            {
                if (ReferenceEquals(_gameModsStatusCts, cts))
                    _gameModsStatusCts = null;
                cts.Dispose();
            }

            if (result != null && id == _gameModsStatusRequestId && !_gameModsBusy)
            {
                SetGameModsStatus(result.Text, result.Details);
                UpdateCustomFilesSummary();
            }

            _gameModsStatusRunning = false;
            if (_gameModsStatusPending && !_gameModsBusy && _gameModsStatusRequest != null)
                StartGameModsStatusRefresh();
        }

        private GameModsStatusResult BuildGameModsStatus(GameModsStatusRequest request,
            CancellationToken cancellationToken)
        {
            var installRoot = request.InstallRoot;
            cancellationToken.ThrowIfCancellationRequested();

            var manifestPath = Path.Combine(GameModsDataDirectory, "manifest.json");
            var manifestInfo = new FileInfo(manifestPath);
            var manifestStamp = manifestInfo.Exists
                ? manifestInfo.Length + ":" + manifestInfo.LastWriteTimeUtc.Ticks
                : "none";
            if (!string.Equals(_gameModsInspectionStamp, manifestStamp, StringComparison.Ordinal))
            {
                _gameModsInspectionCache.Clear();
                _gameModsInspectionStamp = manifestStamp;
            }

            var backup = new GameModBackup(installRoot, GameModsDataDirectory);
            var autoGg = InspectCached(backup, installRoot, AutoGgPatcher.PackagePath, manifestStamp,
                cancellationToken);
            var appearance = InspectCached(backup, installRoot, AppearancePatcher.PackagePath, manifestStamp,
                cancellationToken);
            var lobby = InspectCached(backup, installRoot, LobbyBackgroundPatcher.PackagePath, manifestStamp,
                cancellationToken);
            var matchMap = new MatchMapPatcher(installRoot, GameModsDataDirectory, null);
            var matchMapEntries = backup.ManagedEntries(MatchMapPatcher.Feature);
            var matchMapCount = matchMapEntries.Count(entry => entry.State == GameModFileState.Applied);
            var performance = new PerformanceModePatcher(GameModsDataDirectory).Inspect();

            // One short line for the card; the full detail is in the tooltip.
            var notes = new List<string>();
            var reapply = new List<(string Tab, string Name)>();

            if (IsOfficialUpdate(autoGg, installRoot, AutoGgPatcher.PackagePath) &&
                HasFeature(autoGg, AutoGgPatcher.Feature))
                reapply.Add(("General", "Auto GG"));

            if (IsOfficialUpdate(appearance, installRoot, AppearancePatcher.PackagePath))
            {
                if (HasFeature(appearance, AppearancePatcher.HideDemoFeature))
                    reapply.Add(("General", "Hide demo"));
                if (HasFeature(appearance, AppearancePatcher.FlipResetFeature))
                    reapply.Add(("Colors", "Flip reset"));
                if (HasFeature(appearance, AppearancePatcher.PrimaryColorRowFeature) ||
                    HasFeature(appearance, AppearancePatcher.SecondaryColorRowFeature))
                    reapply.Add(("Colors", "Palettes"));
            }

            if (IsOfficialUpdate(lobby, installRoot, LobbyBackgroundPatcher.PackagePath) &&
                HasFeature(lobby, LobbyBackgroundPatcher.Feature))
                reapply.Add(("Arena", "Lobby"));

            foreach (var entry in matchMapEntries)
            {
                if (entry.State != GameModFileState.Applied)
                    continue;
                cancellationToken.ThrowIfCancellationRequested();
                var inspection = InspectCached(backup, installRoot, entry.RelativePath, manifestStamp,
                    cancellationToken);
                if (IsOfficialUpdate(inspection, installRoot, entry.RelativePath))
                {
                    reapply.Add(("Arena", "Match map"));
                    break;
                }
            }

            if (performance.Status == PerformanceModeStatus.Modified)
                reapply.Add(("General", "Performance mode"));

            cancellationToken.ThrowIfCancellationRequested();
            if (CustomFilesNeedApply(installRoot, cancellationToken))
                reapply.Add(("General", "Custom files"));

            if (reapply.Count > 0)
                notes.Insert(0, "Reapply: " + DescribeReapply(reapply));

            foreach (var (name, inspection, path) in new[]
                     {
                         ("Auto GG", autoGg, AutoGgPatcher.PackagePath),
                         ("Appearance", appearance, AppearancePatcher.PackagePath),
                         ("Lobby background", lobby, LobbyBackgroundPatcher.PackagePath)
                     })
            {
                if (IsOfficialUpdate(inspection, installRoot, path))
                    continue;

                var text = Describe(inspection, installRoot, path);
                if (text != "installed" && !text.StartsWith("original file", StringComparison.Ordinal))
                    notes.Add(name + ": " + text);
            }

            if (matchMapCount > 0 && matchMapCount != matchMap.ManagedFileCount)
                notes.Add("Match map: some arena files are missing or need recovery.");

            if (performance.Status == PerformanceModeStatus.Missing)
                notes.Add("Performance mode: settings file missing.");
            else if (performance.Status == PerformanceModeStatus.Error)
                notes.Add("Performance mode: can't check (" + (performance.Error ?? "unknown error") + ").");

            // Keep the compact status area for actionable problems only. A list of installed
            // features duplicates the switches and takes up space without helping the user.
            var lines = new List<string>();
            lines.AddRange(notes);

            var full = new List<string>
            {
                "Auto GG: " + Describe(autoGg, installRoot, AutoGgPatcher.PackagePath),
                "Appearance: " + Describe(appearance, installRoot, AppearancePatcher.PackagePath),
                "Lobby background: " + Describe(lobby, installRoot, LobbyBackgroundPatcher.PackagePath),
                "Performance mode: " + DescribePerformance(performance),
                "Match map: " + (matchMapCount == 0
                    ? "original files"
                    : MatchMaps.Label(matchMap.RecordedDonor ?? request.MatchMapId) +
                      " (" + matchMapCount + " arena files replaced)")
            };

            if (!string.IsNullOrEmpty(request.KeysNote))
            {
                lines.Add(request.KeysNote!);
                full.Add(request.KeysNote!);
            }
            else if (!GameKeysService.HaveKeys)
            {
                lines.Add("Package keys download automatically.");
                full.Add("The signed game package keys are downloaded automatically the first time " +
                         "they are needed.");
            }

            if (!string.IsNullOrEmpty(request.SettingsNote))
            {
                lines.Add(request.SettingsNote!);
                full.Add(request.SettingsNote!);
            }

            return new GameModsStatusResult
            {
                Text = string.Join("\n", lines),
                Details = string.Join("\n", full)
            };
        }

        // Hashing the same unchanged package again is wasted work. A file is re-checked when either
        // the file or the manifest changes.
        private GameModInspection InspectCached(GameModBackup backup, string installRoot, string relativePath,
            string manifestStamp, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!GameModFileOps.TryResolveTarget(installRoot, relativePath, out _, out var full, out _))
                return backup.Inspect(relativePath);

            long length;
            DateTime lastWriteUtc;
            try
            {
                var info = new FileInfo(full);
                if (!info.Exists)
                    return backup.Inspect(relativePath);
                length = info.Length;
                lastWriteUtc = info.LastWriteTimeUtc;
            }
            catch
            {
                return backup.Inspect(relativePath);
            }

            if (_gameModsInspectionCache.TryGetValue(relativePath, out var cached) &&
                string.Equals(cached.ManifestStamp, manifestStamp, StringComparison.Ordinal) &&
                cached.Length == length &&
                cached.LastWriteUtc == lastWriteUtc)
                return cached.Inspection;

            cancellationToken.ThrowIfCancellationRequested();
            var inspection = backup.Inspect(relativePath);
            _gameModsInspectionCache[relativePath] = new GameModsInspectionCacheEntry
            {
                ManifestStamp = manifestStamp,
                Length = length,
                LastWriteUtc = lastWriteUtc,
                Inspection = inspection
            };
            return inspection;
        }

        private void SetGameModsStatus(string text, string? details = null)
        {
            GameModsStatusText.Text = text;
            GameModsStatusText.ToolTip = details ?? text;
        }

        // Checks the signed package keys in the background. Existing keys are used immediately; a
        // fresh PC downloads them once, so the Mod manager works without RocketSwap being installed.
        private void StartGameKeysRefresh()
        {
            if (_gameModsKeysBusy)
                return;

            _gameModsKeysBusy = true;
            _gameModsKeysNote = GameKeysService.HaveKeys ? null : "Getting the package keys...";

            _ = Task.Run(async () =>
            {
                var result = await GameKeysService.EnsureAsync();
                try
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        _gameModsKeysBusy = false;
                        _gameModsKeysNote = result.Ok ? null : result.Message;
                        RefreshGameModsStatus();
                    });
                }
                catch
                {
                    // The window may be closing; the keys are already in place either way.
                }
            });
        }

        private static bool IsOfficialUpdate(GameModInspection inspection, string installRoot,
            string relativePath) =>
            inspection.Status == GameModFileStatus.Modified &&
            IsKnownStockFile(installRoot, relativePath, inspection.CurrentSha256);

        private static bool IsKnownStockFile(string installRoot, string relativePath, string? sha256)
        {
            if (string.IsNullOrEmpty(sha256))
                return false;

            if (OfficialStock.Matches(installRoot, relativePath, sha256))
                return true;

            if (string.Equals(relativePath, AutoGgPatcher.PackagePath, StringComparison.OrdinalIgnoreCase))
                return AutoGgPatcher.KnownStockSha256.Contains(sha256);
            if (string.Equals(relativePath, AppearancePatcher.PackagePath, StringComparison.OrdinalIgnoreCase))
                return AppearancePatcher.KnownStockSha256.Contains(sha256);
            if (string.Equals(relativePath, LobbyBackgroundPatcher.PackagePath, StringComparison.OrdinalIgnoreCase))
                return LobbyBackgroundPatcher.KnownStockSha256.Contains(sha256);

            var arenaHash = MatchMaps.StockHash(Path.GetFileName(relativePath));
            return arenaHash != null && GameModFileOps.HashEquals(arenaHash, sha256);
        }

        private static bool HasFeature(GameModInspection inspection, string feature) =>
            inspection.Entry?.Features.Contains(feature, StringComparer.OrdinalIgnoreCase) == true;

        // A single feature is named directly. Two or more in the same tab are shortened to the tab,
        // which keeps the status line small without hiding what needs attention.
        private static string DescribeReapply(IEnumerable<(string Tab, string Name)> items)
        {
            var labels = new List<string>();
            foreach (var group in items.GroupBy(item => item.Tab))
            {
                var names = group.Select(item => item.Name)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                labels.Add(names.Count > 1 ? group.Key + " tab" : names[0]);
            }

            return string.Join(", ", labels);
        }

        private static string DescribePerformance(PerformanceModeInspection inspection) =>
            inspection.Status switch
            {
                PerformanceModeStatus.NotManaged => "original file",
                PerformanceModeStatus.Applied => "installed",
                PerformanceModeStatus.Modified => inspection.ChangedOverrideCount == 1
                    ? "1 optimization changed, apply again"
                    : inspection.ChangedOverrideCount + " optimizations changed, apply again",
                PerformanceModeStatus.Missing => "settings file missing",
                PerformanceModeStatus.Error => "can't check (" + (inspection.Error ?? "unknown error") + ")",
                _ => "unknown"
            };

        private static string Describe(GameModInspection inspection, string installRoot, string relativePath)
        {
            if (inspection.Error != null)
                return "can't check (" + inspection.Error + ")";

            if (IsOfficialUpdate(inspection, installRoot, relativePath))
                return "game updated, apply again";

            return inspection.Status switch
            {
                GameModFileStatus.NotManaged => "original file",
                GameModFileStatus.Original => "original file (backup saved)",
                GameModFileStatus.Applied => "installed",
                GameModFileStatus.Pending => "an interrupted change needs recovery",
                GameModFileStatus.Modified => "changed by something else",
                GameModFileStatus.Missing => "file missing",
                _ => "unknown"
            };
        }

        // ---- Apply ----------------------------------------------------------------------------------

        private async void GameModsApplyButton_Click(object sender, RoutedEventArgs e)
        {
            if (_gameModsBusy)
                return;

            if (ShowIfRocketLeagueRunning("Mod manager", "changing game files"))
                return;

            if (!TryFindInstallRoot(out var installRoot, out var details))
            {
                MessageBox.Show(this, "Couldn't find your Rocket League install folder.\n\n" + details,
                    "Mod manager", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var settings = LoadSettingsForApply();
            settings.AutoGg = GameModsAutoGgToggle.IsChecked == true;
            settings.HideDemoEffects = GameModsHideDemoToggle.IsChecked == true;
            settings.PerformanceMode = GameModsPerformanceToggle.IsChecked == true;
            settings.FlipResetEnabled = GameModsFlipToggle.IsChecked == true;
            settings.FlipResetColor = GameModsFlipColorBox.Text;
            settings.PrimaryColorRowEnabled = _carRows[0].Enabled;
            settings.PrimaryColorRow = CarRowText(_carRows[0]);
            settings.SecondaryColorRowEnabled = _carRows[1].Enabled;
            settings.SecondaryColorRow = CarRowText(_carRows[1]);
            settings.LobbyBackground = _gameModsLobbyId;
            settings.MatchMap = _gameModsMatchMapId;
            settings.Normalize();

            if (!settings.Validate(out var error))
            {
                SetGameModsStatus(error);
                MessageBox.Show(this, error, "Mod manager", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var needsKeys = settings.AutoGg || settings.HideDemoEffects || settings.FlipResetEnabled ||
                            settings.PrimaryColorRowEnabled || settings.SecondaryColorRowEnabled ||
                            settings.LobbyBackground != null || settings.MatchMap != null;

            // The match map rewrites dozens of arena files, so ask once before doing it.
            if (settings.MatchMap != null && MatchMapWouldChange(installRoot, settings.MatchMap))
            {
                var answer = MessageBox.Show(this,
                    "Use " + MatchMaps.Label(settings.MatchMap) + " for your matches?\n\n" +
                    "This replaces the game's standard arena files the first time (a few GB) and can " +
                    "take a minute or two. A few arenas with unusual layouts keep their original look. " +
                    "The originals are saved first, and Restore original puts them back.",
                    "Match map", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes)
                    return;
            }

            // The signed package keys come from RocketSwap's data host. They are downloaded once and
            // kept with the Mod manager's data. A copy left by RocketSwap is imported once.
            if (needsKeys)
            {
                SetGameModsBusy(true, "Getting the package keys...");
                var keys = await Task.Run(() => GameKeysService.EnsureAsync());
                if (!keys.Ok)
                {
                    SetGameModsBusy(false);
                    _gameModsKeysNote = keys.Message;
                    RefreshGameModsStatus();
                    MessageBox.Show(this,
                        keys.Message + "\n\nYou can also put keys.txt here:\n" + GameKeysService.KeysFolder,
                        "Mod manager", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                SetGameModsBusy(false);
                _gameModsKeysNote = null;
            }

            byte[]? module = null;
            if (settings.AutoGg)
            {
                try
                {
                    module = LoadInstantSuiteModule();
                }
                catch (Exception ex)
                {
                    AppLog.Write("GameModsApplyButton_Click", ex);
                    MessageBox.Show(this, "The Auto GG module couldn't be loaded from the launcher: " + ex.Message,
                        "Mod manager", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
            }

            SetGameModsBusy(true, "Applying game mods...");

            try
            {
                var results = await Task.Run(() => ApplyGameMods(installRoot, settings, module,
                    GameModProgress("Applying match map: ")));
                TrySaveSettings(settings);

                var text = results.Count == 0
                    ? "Nothing needed changing."
                    : string.Join("\n", results.Select(r => Path.GetFileName(r.RelativePath) + ": " + r.Message));
                var failed = results.Any(r => !r.Succeeded);

                MessageBox.Show(this, text, "Mod manager",
                    MessageBoxButton.OK, failed ? MessageBoxImage.Warning : MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                AppLog.Write("GameModsApplyButton_Click", ex);
                MessageBox.Show(this,
                    "The game mods couldn't be applied. Nothing else was changed.\n\n" + ex.Message,
                    "Mod manager", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetGameModsBusy(false);
                RefreshGameModsStatus();
            }
        }

        private static GameModSettings LoadSettingsForApply()
        {
            return GameModSettings.TryLoad(GameModsDataDirectory, out var settings, out _)
                ? settings
                : new GameModSettings();
        }

        private void TrySaveSettings(GameModSettings settings)
        {
            try
            {
                settings.Save(GameModsDataDirectory);
            }
            catch (Exception ex)
            {
                AppLog.Write("GameMods Save", ex);
                _gameModsSettingsNote = "The choices couldn't be saved: " + ex.Message;
            }
        }

        // Runs on a background thread. It rebuilds each package from its saved original with the full set
        // of choices, so turning something off restores exactly that part instead of leaving it behind.
        private static List<GameModResult> ApplyGameMods(string installRoot, GameModSettings settings,
            byte[]? module, Action<MatchMapProgress>? matchMapProgress = null)
        {
            var dataDirectory = GameModsDataDirectory;
            var results = new List<GameModResult>();
            var backup = new GameModBackup(installRoot, dataDirectory);
            backup.Recover();

            var needsKeys = settings.AutoGg || settings.HideDemoEffects || settings.FlipResetEnabled ||
                            settings.PrimaryColorRowEnabled || settings.SecondaryColorRowEnabled ||
                            settings.LobbyBackground != null || settings.MatchMap != null;
            var keys = needsKeys ? UpkKeyring.Load(GameModsKeysFile) : null;

            if (settings.AutoGg)
            {
                var patcher = new AutoGgPatcher(installRoot, dataDirectory, keys!, module!);
                results.Add(patcher.Apply());
            }
            else
            {
                var inspection = backup.Inspect(AutoGgPatcher.PackagePath);
                if (inspection.Status is GameModFileStatus.Applied or GameModFileStatus.Original
                    or GameModFileStatus.Pending or GameModFileStatus.Modified)
                {
                    results.Add(RestoreGameFile(backup, installRoot, AutoGgPatcher.PackagePath));
                }
            }

            var options = new AppearanceOptions
            {
                HideDemoEffects = settings.HideDemoEffects,
                FlipResetEnabled = settings.FlipResetEnabled,
                FlipResetColor = settings.FlipResetColor,
                PrimaryColorRowEnabled = settings.PrimaryColorRowEnabled,
                PrimaryColorRow = settings.PrimaryColorRow,
                SecondaryColorRowEnabled = settings.SecondaryColorRowEnabled,
                SecondaryColorRow = settings.SecondaryColorRow
            };

            if (options.Any)
            {
                var patcher = new AppearancePatcher(installRoot, dataDirectory, keys!);
                results.Add(patcher.Apply(options));
            }
            else
            {
                var inspection = backup.Inspect(AppearancePatcher.PackagePath);
                if (inspection.Status is GameModFileStatus.Applied or GameModFileStatus.Original
                    or GameModFileStatus.Pending or GameModFileStatus.Modified)
                {
                    results.Add(RestoreGameFile(backup, installRoot, AppearancePatcher.PackagePath));
                }
            }

            if (settings.LobbyBackground != null)
            {
                var patcher = new LobbyBackgroundPatcher(installRoot, dataDirectory, keys!);
                results.Add(patcher.Apply(settings.LobbyBackground));
            }
            else
            {
                var inspection = backup.Inspect(LobbyBackgroundPatcher.PackagePath);
                if (inspection.Status is GameModFileStatus.Applied or GameModFileStatus.Original
                    or GameModFileStatus.Pending or GameModFileStatus.Modified)
                {
                    results.Add(RestoreGameFile(backup, installRoot, LobbyBackgroundPatcher.PackagePath));
                }
            }

            var performance = new PerformanceModePatcher(dataDirectory);
            if (settings.PerformanceMode)
            {
                results.Add(performance.Apply());
            }
            else if (performance.Inspect().Status != PerformanceModeStatus.NotManaged)
            {
                results.Add(performance.Restore());
            }

            // The match map goes last: it replaces many arena packages, and the other features never
            // touch arena files, so this keeps the run easy to follow and easy to undo.
            if (settings.MatchMap != null)
            {
                var patcher = new MatchMapPatcher(installRoot, dataDirectory, keys);
                var applied = patcher.Apply(settings.MatchMap, matchMapProgress);
                results.Add(DescribeMatchMap(applied));
            }
            else
            {
                var patcher = new MatchMapPatcher(installRoot, dataDirectory, keys);
                if (patcher.HasSavedOriginals)
                {
                    var restored = patcher.Restore(matchMapProgress);
                    if (restored.Replaced > 0 || !restored.Succeeded)
                        results.Add(DescribeMatchMap(restored));
                }
            }

            return results;
        }

        private static GameModResult DescribeMatchMap(MatchMapApplyResult result) =>
            new(result.Succeeded ? GameModOutcome.Applied : GameModOutcome.Failed,
                "TAGame/CookedPCConsole", result.Message);

        private Action<MatchMapProgress> GameModProgress(string prefix) =>
            progress =>
            {
                try
                {
                    Dispatcher.Invoke(() =>
                    {
                        if (!_gameModsBusy)
                            return;
                        GameModsStatusText.Text = prefix + progress.Completed + "/" + progress.Total +
                                                  "  " + Path.GetFileNameWithoutExtension(progress.Label);
                    });
                }
                catch
                {
                    // The window may be closing; the work itself is unaffected.
                }
            };

        // Rocket League can rewrite TASystemSettings.ini while changing graphics settings, so
        // reassert the optimization values just before the game starts. Personal settings from the
        // newest file are kept by the merge; when performance mode is off this does nothing.
        private static string? ReapplyPerformanceModeBeforeLaunch()
        {
            try
            {
                var patcher = new PerformanceModePatcher(GameModsDataDirectory);
                if (patcher.Inspect().Status != PerformanceModeStatus.Modified)
                    return null;

                var result = patcher.Apply();
                if (result.Succeeded)
                    return null;

                AppLog.Write("ReapplyPerformanceModeBeforeLaunch: " + result.Message);
                return result.Message;
            }
            catch (Exception ex)
            {
                AppLog.Write("ReapplyPerformanceModeBeforeLaunch", ex);
                return ex.Message;
            }
        }

        // ---- Restore --------------------------------------------------------------------------------

        private async void GameModsRestoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (_gameModsBusy)
                return;

            if (ShowIfRocketLeagueRunning("Restore game files", "restoring game files"))
                return;

            if (!TryFindInstallRoot(out var installRoot, out var details))
            {
                MessageBox.Show(this, "Couldn't find your Rocket League install folder.\n\n" + details,
                    "Restore game files", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var answer = MessageBox.Show(this,
                "Put the original game files back?\n\nYour saves, accounts and custom files are not touched.",
                "Restore game files", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
                return;

            SetGameModsBusy(true, "Restoring the original game files...");

            try
            {
                var results = await Task.Run(() => RestoreGameMods(installRoot));
                ClearGameModSettings();

                var text = results.Count == 0
                    ? "The game files were already original."
                    : string.Join("\n", results.Select(r => Path.GetFileName(r.RelativePath) + ": " + r.Message));
                var failed = results.Any(r => !r.Succeeded);

                MessageBox.Show(this, text, "Restore game files",
                    MessageBoxButton.OK, failed ? MessageBoxImage.Warning : MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                AppLog.Write("GameModsRestoreButton_Click", ex);
                MessageBox.Show(this,
                    "The original game files couldn't be restored.\n\n" + ex.Message,
                    "Restore game files", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetGameModsBusy(false);
                RefreshGameModsStatus();
            }
        }

        // Puts one managed file back. If a game update replaced it with a new official file, that stock
        // file becomes the saved original instead of blocking the restore as an unknown change.
        private static GameModResult RestoreGameFile(GameModBackup backup, string installRoot, string path)
        {
            var inspection = backup.Inspect(path);
            if (inspection.Error == null &&
                inspection.Entry != null &&
                inspection.Status == GameModFileStatus.Modified &&
                IsKnownStockFile(installRoot, path, inspection.CurrentSha256))
                return backup.Rebaseline(path, inspection.CurrentSha256);

            return backup.Restore(path);
        }

        private static List<GameModResult> RestoreGameMods(string installRoot)
        {
            var backup = new GameModBackup(installRoot, GameModsDataDirectory);
            backup.Recover();

            var results = new List<GameModResult>();
            foreach (var path in new[]
                     {
                         AutoGgPatcher.PackagePath,
                         AppearancePatcher.PackagePath,
                         LobbyBackgroundPatcher.PackagePath
                     })
            {
                var inspection = backup.Inspect(path);
                if (inspection.Status is GameModFileStatus.NotManaged or GameModFileStatus.Missing)
                    continue;

                results.Add(RestoreGameFile(backup, installRoot, path));
            }

            var performance = new PerformanceModePatcher(GameModsDataDirectory);
            if (performance.Inspect().Status != PerformanceModeStatus.NotManaged)
                results.Add(performance.Restore());

            var matchMap = new MatchMapPatcher(installRoot, GameModsDataDirectory, null);
            if (matchMap.HasSavedOriginals)
            {
                var restored = matchMap.Restore();
                if (restored.Replaced > 0 || !restored.Succeeded)
                    results.Add(DescribeMatchMap(restored));
            }

            return results;
        }

        private void ClearGameModSettings()
        {
            var settings = LoadSettingsForApply();
            settings.AutoGg = false;
            settings.HideDemoEffects = false;
            settings.PerformanceMode = false;
            settings.FlipResetEnabled = false;
            settings.PrimaryColorRowEnabled = false;
            settings.SecondaryColorRowEnabled = false;
            settings.LobbyBackground = null;
            settings.MatchMap = null;
            TrySaveSettings(settings);

            GameModsAutoGgToggle.IsChecked = false;
            GameModsHideDemoToggle.IsChecked = false;
            GameModsPerformanceToggle.IsChecked = false;
            GameModsFlipToggle.IsChecked = false;
            _carRows[0].Enabled = false;
            _carRows[1].Enabled = false;
            RenderCarRow();
            _gameModsLobbyId = null;
            UpdateGameModsLobbyButton();
            _gameModsMatchMapId = null;
            UpdateGameModsMatchMapButton();
        }

        // ---- Helpers --------------------------------------------------------------------------------

        private void SetGameModsBusy(bool busy, string? message = null)
        {
            if (busy)
                CancelGameModsStatusRefresh();

            _gameModsBusy = busy;
            GameModsApplyButton.IsEnabled = !busy;
            GameModsRestoreButton.IsEnabled = !busy;
            GameModsAutoGgToggle.IsEnabled = !busy;
            GameModsHideDemoToggle.IsEnabled = !busy;
            GameModsPerformanceToggle.IsEnabled = !busy;
            GameModsFlipToggle.IsEnabled = !busy;
            GameModsFlipColorBox.IsEnabled = !busy;
            GameModsFlipColorPickButton.IsEnabled = !busy;
            GameModsCarTabPrimary.IsEnabled = !busy;
            GameModsCarTabSecondary.IsEnabled = !busy;
            GameModsCarAddButton.IsEnabled = !busy;
            GameModsCarEditor.IsEnabled = !busy;
            GameModsLobbyButton.IsEnabled = !busy;
            GameModsMatchMapButton.IsEnabled = !busy;
            GameModsCustomManageButton.IsEnabled = !busy;

            if (message != null)
                SetGameModsStatus(message);
        }

        // ---- Flip reset color ----------------------------------------------------------------------

        private void GameModsFlipColorBox_TextChanged(object sender, TextChangedEventArgs e) =>
            UpdateFlipColorSwatch(GameModsFlipColorBox.Text);

        // A complete color is tidied to "#RRGGBB" when the box loses focus.
        private void GameModsFlipColorBox_LostFocus(object sender, RoutedEventArgs e)
        {
            var color = TryParseHex(GameModsFlipColorBox.Text);
            if (color.HasValue)
                GameModsFlipColorBox.Text = "#" + HexOf(color.Value);
        }

        private void GameModsFlipColorPickButton_Click(object sender, RoutedEventArgs e)
        {
            if (_gameModsBusy)
                return;

            var start = TryParseHex(GameModsFlipColorBox.Text) ?? Color.FromRgb(0xB8, 0xB6, 0xE3);
            _colorPicker ??= new ColorPickerPopup(this);
            _colorPicker.Show(GameModsFlipColorPickButton, start,
                color => GameModsFlipColorBox.Text = "#" + HexOf(color));
        }

        private static string HexOf(Color color) =>
            color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2");

        // ---- Car color row ---------------------------------------------------------------------------
        // One row of squares like the garage's color picker. Click a square to pick its color. With
        // Gradient on, the squares you pick are fixed points and the squares between them blend from
        // one to the next. The row is saved as plain hex colors, one per square.

        private void LoadCarRow(CarRowState state, bool enabled, string text)
        {
            state.Enabled = enabled;
            state.Blend = true;
            Array.Clear(state.Anchors, 0, state.Anchors.Length);

            List<RgbColor> stops;
            if (!ColorRow.TryParse(text, out stops))
                stops = new List<RgbColor> { new RgbColor(0, 0, 0), new RgbColor(255, 255, 255) };

            var squares = ColorRow.Resample(stops, PaletteSquares);
            for (var i = 0; i < PaletteSquares; i++)
                state.Colors[i] = Color.FromRgb(squares[i].R, squares[i].G, squares[i].B);

            if (stops.Count == PaletteSquares)
            {
                // A full row is a list of plain colors; Gradient can be switched on to blend them.
                state.Blend = false;
            }
            else
            {
                // A short row (like the default black to white) is a few colors spread across the
                // squares, which is exactly a gradient between fixed points.
                for (var i = 0; i < stops.Count; i++)
                {
                    var index = (int)Math.Round((double)i / (stops.Count - 1) * (PaletteSquares - 1));
                    state.Anchors[index] = true;
                }
            }
        }

        private static string CarRowText(CarRowState state) =>
            string.Join(" ", state.Colors.Select(c => HexOf(c)));

        // Fills the squares that were not picked from the picked ones on either side.
        private static void ApplyBlend(CarRowState state)
        {
            for (var i = 0; i < PaletteSquares; i++)
            {
                if (state.Anchors[i])
                    continue;

                var left = -1;
                for (var a = i - 1; a >= 0; a--)
                {
                    if (state.Anchors[a]) { left = a; break; }
                }

                var right = -1;
                for (var a = i + 1; a < PaletteSquares; a++)
                {
                    if (state.Anchors[a]) { right = a; break; }
                }

                if (left < 0 && right < 0)
                    continue;

                if (left < 0)
                    state.Colors[i] = state.Colors[right];
                else if (right < 0)
                    state.Colors[i] = state.Colors[left];
                else
                {
                    var amount = (double)(i - left) / (right - left);
                    state.Colors[i] = Color.FromRgb(
                        MixChannel(state.Colors[left].R, state.Colors[right].R, amount),
                        MixChannel(state.Colors[left].G, state.Colors[right].G, amount),
                        MixChannel(state.Colors[left].B, state.Colors[right].B, amount));
                }
            }
        }

        private static byte MixChannel(byte from, byte to, double amount) =>
            (byte)Math.Clamp((int)Math.Round(from + (to - from) * amount), 0, 255);

        private void BuildCarSquares()
        {
            GameModsRowSquares.Children.Clear();
            for (var i = 0; i < PaletteSquares; i++)
            {
                var index = i;
                var square = new Button
                {
                    Style = (Style)FindResource("PaletteSquareStyle")
                };
                square.Click += (_, _) => PickCarSquare(square, index);
                square.MouseRightButtonUp += (_, _) => UnpickCarSquare(index);
                GameModsRowSquares.Children.Add(square);
            }
        }

        private void RenderCarRow()
        {
            if (GameModsRowSquares == null || GameModsCarEditor == null || GameModsCarAddButton == null ||
                GameModsCarBlendToggle == null || GameModsCarTabPrimary == null || GameModsCarTabSecondary == null)
                return;

            if (GameModsRowSquares.Children.Count != PaletteSquares)
                BuildCarSquares();

            var state = _carRows[_carRowView];
            GameModsCarAddButton.Visibility = state.Enabled ? Visibility.Collapsed : Visibility.Visible;
            GameModsCarEditor.Visibility = state.Enabled ? Visibility.Visible : Visibility.Collapsed;
            GameModsCarBlendToggle.IsChecked = state.Blend;

            // A dot after the name shows which rows are switched on.
            GameModsCarTabPrimary.Content = _carRows[0].Enabled ? "Primary \u2022" : "Primary";
            GameModsCarTabSecondary.Content = _carRows[1].Enabled ? "Secondary \u2022" : "Secondary";

            UpdateCarSquares();
        }

        private void UpdateCarSquares()
        {
            var state = _carRows[_carRowView];
            for (var i = 0; i < GameModsRowSquares.Children.Count && i < PaletteSquares; i++)
            {
                if (GameModsRowSquares.Children[i] is not Button square)
                    continue;

                var color = state.Colors[i];
                var brightness = (color.R * 299 + color.G * 587 + color.B * 114) / 1000;
                square.Background = new SolidColorBrush(color);
                square.Foreground = brightness > 140 ? Brushes.Black : Brushes.White;
                square.Tag = state.Blend && state.Anchors[i] ? "A" : null;
                square.ToolTip = "#" + HexOf(color);
            }
        }

        private void GameModsCarTab_Checked(object sender, RoutedEventArgs e)
        {
            // Checked also fires while the window is still being built.
            if (GameModsCarTabPrimary == null || GameModsCarTabSecondary == null || GameModsCarBlendToggle == null)
                return;

            _carRowView = GameModsCarTabSecondary.IsChecked == true ? 1 : 0;
            _colorPicker?.Close();
            RenderCarRow();
        }

        private void GameModsCarAddButton_Click(object sender, RoutedEventArgs e)
        {
            if (_gameModsBusy)
                return;

            _carRows[_carRowView].Enabled = true;
            RenderCarRow();
        }

        private void GameModsCarRemoveButton_Click(object sender, RoutedEventArgs e)
        {
            if (_gameModsBusy)
                return;

            _carRows[_carRowView].Enabled = false;
            RenderCarRow();
        }

        private void GameModsCarBlendToggle_Click(object sender, RoutedEventArgs e)
        {
            var state = _carRows[_carRowView];
            state.Blend = GameModsCarBlendToggle.IsChecked == true;

            if (state.Blend)
            {
                // A gradient needs at least two fixed points; the two ends are the natural ones.
                if (state.Anchors.Count(a => a) < 2)
                {
                    state.Anchors[0] = true;
                    state.Anchors[PaletteSquares - 1] = true;
                }

                ApplyBlend(state);
            }

            UpdateCarSquares();
        }

        private void PickCarSquare(Button square, int index)
        {
            if (_gameModsBusy)
                return;

            var state = _carRows[_carRowView];
            _colorPicker ??= new ColorPickerPopup(this);
            _colorPicker.Show(square, state.Colors[index], color =>
            {
                state.Colors[index] = color;
                if (state.Blend)
                {
                    state.Anchors[index] = true;
                    ApplyBlend(state);
                }

                if (ReferenceEquals(state, _carRows[_carRowView]))
                    UpdateCarSquares();
            });
        }

        // Right-click on a picked square lets the gradient fill it again (two points always remain).
        private void UnpickCarSquare(int index)
        {
            var state = _carRows[_carRowView];
            if (_gameModsBusy || !state.Blend || !state.Anchors[index] || state.Anchors.Count(a => a) <= 2)
                return;

            state.Anchors[index] = false;
            ApplyBlend(state);
            UpdateCarSquares();
        }

        // ---- Lobby background and match map ---------------------------------------------------------

        // ---- Dropdown menus -----------------------------------------------------------------------

        private void GameModsMenuButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement button)
            {
                _gameModsMenuPressButton = button;
                _gameModsMenuPressAt = DateTime.UtcNow;
            }
        }

        private void GameModsMenu_Closed(object sender, RoutedEventArgs e)
        {
            if (Mouse.LeftButton != MouseButtonState.Pressed ||
                sender is not ContextMenu menu ||
                !ReferenceEquals(menu, _gameModsMenu))
                return;

            _gameModsClosedMenuButton = _gameModsMenuButton;
            _gameModsMenuClosedAt = DateTime.UtcNow;
        }

        private bool TryShowGameModsMenu(ContextMenu menu, FrameworkElement button)
        {
            // Clicking the button that owns the open menu closes that menu before Click fires.
            // Skip only that closing click; a deliberate second click has a new press time.
            if (ReferenceEquals(_gameModsMenuButton, button) &&
                _gameModsMenu != null && _gameModsMenu.IsOpen)
            {
                _gameModsMenu.IsOpen = false;
                return false;
            }

            if (ReferenceEquals(_gameModsMenuPressButton, button) &&
                ReferenceEquals(_gameModsClosedMenuButton, button) &&
                _gameModsMenuClosedAt != DateTime.MinValue &&
                Math.Abs((_gameModsMenuClosedAt - _gameModsMenuPressAt).TotalMilliseconds) < 80)
            {
                _gameModsMenuClosedAt = DateTime.MinValue;
                _gameModsClosedMenuButton = null;
                return false;
            }

            _gameModsMenuButton = button;
            _gameModsMenu = menu;
            menu.Closed += GameModsMenu_Closed;
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
            return true;
        }

        private Border CreateGameModsMenuSeparator()
        {
            return new Border
            {
                Height = 1,
                Margin = new Thickness(6, 4, 6, 4),
                Background = (Brush)FindResource("BorderBrush")
            };
        }

        private void UpdateGameModsLobbyButton()
        {
            var choice = LobbyBackgrounds.Find(_gameModsLobbyId);
            GameModsLobbyButtonText.Text = choice?.Label ?? "Game default";
        }

        private void GameModsLobbyButton_Click(object sender, RoutedEventArgs e)
        {
            if (_gameModsBusy)
                return;

            ShowChoiceGridWindow("Lobby background", "Choose the background shown in the main menu.",
                new[] { (Id: (string?)null, Label: "Game default") }
                    .Concat(LobbyBackgrounds.Supported.Select(x => ((string?)x.Id, x.Label))),
                _gameModsLobbyId,
                id =>
                {
                    _gameModsLobbyId = id;
                    UpdateGameModsLobbyButton();
                });
        }

        // ---- Match map ------------------------------------------------------------------------------

        private void UpdateGameModsMatchMapButton()
        {
            var choice = MatchMaps.Find(_gameModsMatchMapId);
            GameModsMatchMapButtonText.Text = choice?.Label ?? "Game default";
        }

        private void GameModsMatchMapButton_Click(object sender, RoutedEventArgs e)
        {
            if (_gameModsBusy)
                return;

            string? cookedFolder = null;
            if (TryFindInstallRoot(out var installRoot, out _))
                cookedFolder = Path.Combine(installRoot, "TAGame", "CookedPCConsole");

            var choices = new[] { (Id: (string?)null, Label: "Game default") }
                .Concat(MatchMaps.Available(cookedFolder).Select(x => ((string?)x.Id, x.Label)));
            ShowChoiceGridWindow("Match map", "Choose the arena you want to play matches in.",
                choices, _gameModsMatchMapId,
                id =>
                {
                    _gameModsMatchMapId = id;
                    UpdateGameModsMatchMapButton();
                });
        }

        // The picker is a small in-app overlay (not a separate window). It is sized to fit inside the
        // launcher: the header stays put, the choices sit in a three-column grid below it, and the
        // grid scrolls on its own only when there are more choices than fit (the arena list).
        private void ShowChoiceGridWindow(string title, string subtitle,
            IEnumerable<(string? Id, string Label)> choices, string? selectedId,
            Action<string?> choose)
        {
            var choiceList = choices.ToList();

            // Opaque and covering the whole window, exactly like the Mod manager panel, so the picker
            // replaces it instead of floating over it.
            var panel = new Grid
            {
                Background = (Brush)FindResource("WindowBrush"),
                Margin = new Thickness(-24, -20, -24, -22),
                Visibility = Visibility.Visible
            };
            Panel.SetZIndex(panel, 300);
            Grid.SetRowSpan(panel, Math.Max(1, MainContentRoot.RowDefinitions.Count));

            void ClosePicker() => MainContentRoot.Children.Remove(panel);

            // Clicking the dimmed area around the card closes the picker.
            panel.MouseLeftButtonDown += (_, args) =>
            {
                if (ReferenceEquals(args.OriginalSource, panel))
                    ClosePicker();
            };

            var card = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = (Brush)FindResource("SurfaceBrush"),
                BorderBrush = (Brush)FindResource("BorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(22, 16, 22, 16)
            };

            // Same size as the Mod manager card, so opening a picker feels like the same card
            // changing its content. Falls back to sensible numbers if that card was never measured.
            var cardWidth = GameModsCard.ActualWidth > 0 ? GameModsCard.ActualWidth : 456;
            var cardHeight = GameModsCard.ActualHeight > 0 ? GameModsCard.ActualHeight : 344;

            void FitCardToViewport(double width, double height)
            {
                card.Width = Math.Max(160, Math.Min(cardWidth, width - 24));
                card.Height = Math.Max(120, Math.Min(cardHeight, height - 24));
            }

            FitCardToViewport(GameModsPanel.ActualWidth, GameModsPanel.ActualHeight);
            panel.SizeChanged += (_, args) =>
                FitCardToViewport(args.NewSize.Width, args.NewSize.Height);

            // Header (title, hint, close) on top; the grid takes whatever height is left.
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var header = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var heading = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            heading.Children.Add(new TextBlock
            {
                Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextBrush")
            });
            heading.Children.Add(new TextBlock
            {
                Text = subtitle, FontSize = 12, Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)FindResource("MutedBrush")
            });
            header.Children.Add(heading);

            var closeButton = new Button
            {
                Width = 30, Height = 30, Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Style = (Style)FindResource("RefreshButtonStyle"),
                Content = new System.Windows.Shapes.Path
                {
                    Width = 9, Height = 9, Stretch = Stretch.Fill,
                    Stroke = (Brush)FindResource("MutedBrush"), StrokeThickness = 1.6,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                    Data = Geometry.Parse("M 0,0 L 8,8 M 8,0 L 0,8")
                }
            };
            closeButton.Click += (_, _) => ClosePicker();
            Grid.SetColumn(closeButton, 1);
            header.Children.Add(closeButton);
            root.Children.Add(header);

            var scroll = new ScrollViewer
            {
                CanContentScroll = false,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false
            };
            scroll.Resources.Add(typeof(ScrollBar), new Style(typeof(ScrollBar),
                (Style)FindResource("AccountScrollBarStyle")));
            Grid.SetRow(scroll, 1);

            var grid = new UniformGrid
            {
                Columns = 3,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 6, 0)
            };

            Button? selectedItem = null;
            foreach (var choice in choiceList)
            {
                var isSelected = string.Equals(choice.Id, selectedId, StringComparison.OrdinalIgnoreCase);
                var item = new Button
                {
                    Tag = choice.Id,
                    Height = 40,
                    Margin = new Thickness(0, 0, 8, 8),
                    Padding = new Thickness(6, 3, 6, 3),
                    Background = (Brush)FindResource(isSelected ? "SurfacePressedBrush" : "WindowBrush"),
                    Foreground = (Brush)FindResource(isSelected ? "PurpleSoftBrush" : "TextBrush"),
                    BorderBrush = (Brush)FindResource(isSelected ? "PurpleSoftBrush" : "BorderBrush"),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Focusable = false,
                    ToolTip = choice.Label,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Template = BuildChoiceCardTemplate()
                };

                // Long names (for example "DFH Stadium (10th Anniversary)") wrap onto a second line
                // instead of being cut off.
                item.Content = new TextBlock
                {
                    Text = choice.Label,
                    FontSize = 12,
                    LineHeight = 15,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Medium,
                    Foreground = (Brush)FindResource(isSelected ? "PurpleSoftBrush" : "TextBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                item.Click += (_, _) =>
                {
                    choose((string?)item.Tag);
                    ClosePicker();
                };
                grid.Children.Add(item);
                if (isSelected)
                    selectedItem = item;
            }

            scroll.Content = grid;
            root.Children.Add(scroll);
            card.Child = root;
            panel.Children.Add(card);
            MainContentRoot.Children.Add(panel);

            // A long list opens already scrolled to the current choice.
            if (selectedItem != null)
            {
                Dispatcher.BeginInvoke(new Action(() => selectedItem.BringIntoView()),
                    System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        private ControlTemplate BuildChoiceCardTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "ChoiceCardBorder";
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            presenter.SetValue(ContentPresenter.MarginProperty, new Thickness(2));
            border.AppendChild(presenter);

            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Control.BackgroundProperty, FindResource("SurfaceHoverBrush"), "ChoiceCardBorder"));
            hover.Setters.Add(new Setter(Control.BorderBrushProperty, FindResource("BorderHoverBrush"), "ChoiceCardBorder"));
            template.Triggers.Add(hover);
            var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(Control.BackgroundProperty, FindResource("SurfacePressedBrush"), "ChoiceCardBorder"));
            template.Triggers.Add(pressed);
            return template;
        }

        // True when applying would actually change the arena files: nothing installed yet, only part
        // of the files installed, or a different arena was chosen.
        private static bool MatchMapWouldChange(string installRoot, string donor)
        {
            var patcher = new MatchMapPatcher(installRoot, GameModsDataDirectory, null);
            if (patcher.AppliedFileCount != patcher.ManagedFileCount)
                return true;
            return !string.Equals(patcher.RecordedDonor, donor, StringComparison.OrdinalIgnoreCase);
        }

        // ---- Custom files ---------------------------------------------------------------------------

        private void UpdateCustomFilesSummary()
        {
            var count = GetCustomFiles().Length;
            GameModsCustomFilesText.Text = count switch
            {
                0 => "No files yet.",
                1 => "1 file ready.",
                _ => $"{count} files ready."
            };
        }

        private void GameModsManageCustomFilesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_gameModsBusy)
                return;

            _customFilesFromModManager = true;
            CloseToolPanel(GameModsPanel);
            OpenCustomFilesPanel(expandWindow: false);
        }

        private void GameModsApplyCustomFilesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_gameModsBusy)
                return;

            // The custom-files action shows its own result message and checks the game is closed.
            CustomFilesButton_Click(sender, e);
            UpdateCustomFilesSummary();
        }

        private static byte[] LoadInstantSuiteModule()
        {
            var assembly = typeof(MainWindow).Assembly;
            using var stream = assembly.GetManifestResourceStream(InstantSuiteResource)
                ?? throw new InvalidOperationException("the Auto GG module is missing from this build");
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        // ---- Color helpers -------------------------------------------------------------------------

        private static System.Windows.Media.Color? TryParseHex(string hex)
        {
            var h = hex.Trim().TrimStart('#');
            if (h.Length != 6)
                return null;
            try
            {
                var r = Convert.ToByte(h.Substring(0, 2), 16);
                var g = Convert.ToByte(h.Substring(2, 2), 16);
                var b = Convert.ToByte(h.Substring(4, 2), 16);
                return System.Windows.Media.Color.FromRgb(r, g, b);
            }
            catch
            {
                return null;
            }
        }

        private void UpdateFlipColorSwatch(string hex)
        {
            var color = TryParseHex(hex);
            if (color.HasValue && GameModsFlipColorSwatch != null)
            {
                GameModsFlipColorSwatch.Background = new SolidColorBrush(color.Value);
            }
        }

        // Clicking the dim overlay (the panel grid itself, not the card) closes the panel.
        private void GameModsPanel_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!_gameModsBusy && ReferenceEquals(e.OriginalSource, GameModsPanel))
                CloseToolPanel(GameModsPanel);
        }
    }
}
