// RL Launcher - MainWindow.CustomFiles.cs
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

using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace RLLauncher
{
    // Custom files: where each one goes in the game. The default is TAGame\CookedPCConsole; a file
    // can be given another folder inside the game folder. The choice is saved next to the files
    // (custom-files\custom-targets.json), so backups carry it along. A file is only ever copied
    // over a game file that already exists there, never into a place that has no such file.
    public partial class MainWindow
    {
        private const string CustomTargetsFileName = "custom-targets.json";
        private static readonly string DefaultCustomTarget = Path.Combine("TAGame", "CookedPCConsole");

        private string CustomTargetsPath => Path.Combine(CustomFilesFolder, CustomTargetsFileName);

        // ---- Saved folder choices (file name -> folder, relative to the game folder) -----------------
        private Dictionary<string, string> LoadCustomTargets()
        {
            try
            {
                if (File.Exists(CustomTargetsPath))
                {
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(CustomTargetsPath));
                    if (loaded != null)
                        return new Dictionary<string, string>(loaded, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch
            {
                // A damaged file just means "no folder choices".
            }

            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private void SaveCustomTargets(Dictionary<string, string> targets)
        {
            Directory.CreateDirectory(CustomFilesFolder);

            if (targets.Count == 0)
            {
                try { File.Delete(CustomTargetsPath); } catch { /* best effort */ }
                return;
            }

            File.WriteAllText(CustomTargetsPath,
                JsonSerializer.Serialize(targets, new JsonSerializerOptions { WriteIndented = true }));
        }

        // The folder as a full path, or null if it would lie outside the game folder.
        private static string? ResolveWithinInstall(string installRoot, string relativeFolder)
        {
            try
            {
                var separator = Path.DirectorySeparatorChar;
                var root = Path.GetFullPath(installRoot).TrimEnd(separator) + separator;
                var full = Path.GetFullPath(Path.Combine(installRoot, relativeFolder));

                return (full.TrimEnd(separator) + separator).StartsWith(root, StringComparison.OrdinalIgnoreCase)
                    ? full
                    : null;
            }
            catch
            {
                return null;
            }
        }

        // The game file a custom file belongs over, using the same rules as applying them.
        private static string? FindCustomTarget(string installRoot, string name,
            IReadOnlyDictionary<string, string> targets, out string searchedFolder, out string searchedLabel)
        {
            var gameDir = Path.Combine(installRoot, "TAGame");
            var defaultDir = Path.Combine(installRoot, DefaultCustomTarget);
            searchedFolder = defaultDir;
            searchedLabel = "the game";

            if (targets.TryGetValue(name, out var chosenRelative))
            {
                var chosenFolder = ResolveWithinInstall(installRoot, chosenRelative);
                searchedFolder = chosenFolder ?? defaultDir;
                searchedLabel = chosenRelative;
                var candidate = chosenFolder == null ? null : Path.Combine(chosenFolder, name);
                return candidate != null && File.Exists(candidate) ? candidate : null;
            }

            var defaultCandidate = Path.Combine(defaultDir, name);
            if (File.Exists(defaultCandidate))
                return defaultCandidate;

            if (!Directory.Exists(gameDir))
                return null;

            return Directory.EnumerateFiles(gameDir, name, SearchOption.AllDirectories).FirstOrDefault();
        }

        // True when at least one custom file is missing from the game or differs from its source.
        private bool CustomFilesNeedApply(string installRoot, CancellationToken cancellationToken = default)
        {
            var sources = GetCustomFiles();
            if (sources.Length == 0)
                return false;

            var targets = LoadCustomTargets();
            foreach (var source in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = Path.GetFileName(source);
                var target = FindCustomTarget(installRoot, name, targets, out _, out _);
                if (target == null || !FilesAreIdentical(source, target))
                    return true;
            }

            return false;
        }

        // ---- Near-miss names ----------------------------------------------------------------------------
        // Game files in the folder whose names are only a few characters different (for example
        // ...FrostyFest2021 vs ...FrostyFest2022), to help spot a mistyped or outdated file name.
        private static List<string> FindSimilarFileNames(string folder, string fileName, int max = 3)
        {
            var found = new List<(string Name, int Distance)>();
            if (!Directory.Exists(folder))
                return new List<string>();

            var wanted = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
            var extension = Path.GetExtension(fileName);
            var limit = wanted.Length >= 12 ? 3 : 2;

            try
            {
                foreach (var candidate in Directory.EnumerateFiles(folder, "*" + extension))
                {
                    var candidateName = Path.GetFileName(candidate);
                    if (candidateName.Equals(fileName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var distance = EditDistance(wanted,
                        Path.GetFileNameWithoutExtension(candidateName).ToLowerInvariant(), limit);
                    if (distance <= limit)
                        found.Add((candidateName, distance));
                }
            }
            catch
            {
                // Suggestions are a bonus; never fail because of them.
            }

            return found.OrderBy(f => f.Distance).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .Take(max).Select(f => f.Name).ToList();
        }

        // Number of single-character changes between two names (gives up early above the limit).
        private static int EditDistance(string a, string b, int limit)
        {
            if (Math.Abs(a.Length - b.Length) > limit)
                return limit + 1;

            var previous = new int[b.Length + 1];
            var current = new int[b.Length + 1];
            for (var j = 0; j <= b.Length; j++)
                previous[j] = j;

            for (var i = 1; i <= a.Length; i++)
            {
                current[0] = i;
                var rowBest = current[0];

                for (var j = 1; j <= b.Length; j++)
                {
                    var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
                    rowBest = Math.Min(rowBest, current[j]);
                }

                if (rowBest > limit)
                    return limit + 1;

                (previous, current) = (current, previous);
            }

            return previous[b.Length];
        }

        // ---- The "Custom files" card ----------------------------------------------------------------------
        private void OpenCustomFilesPanel(bool expandWindow = true)
        {
            Directory.CreateDirectory(CustomFilesFolder);
            RebuildCustomFilesList();
            OpenToolPanel(CustomFilesPanel, expandWindow ? null : 0);
        }

        private void RebuildCustomFilesList()
        {
            CustomFilesList.Children.Clear();

            var files = GetCustomFiles()
                .Select(file => Path.GetFileName(file))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var targets = LoadCustomTargets();

            CustomFilesEmptyText.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var name in files)
            {
                var fileName = name;
                var hasChoice = targets.TryGetValue(fileName, out var folder);

                var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock
                {
                    Text = fileName,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = fileName,
                    Foreground = (Brush)FindResource("TextBrush")
                });
                text.Children.Add(new TextBlock
                {
                    Text = hasChoice ? folder : "CookedPCConsole (default)",
                    FontSize = 11.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = hasChoice ? folder : DefaultCustomTarget,
                    Foreground = (Brush)FindResource("MutedBrush")
                });
                row.Children.Add(text);

                var choose = SmallActionButton("Choose folder", 104);
                choose.Click += (_, _) => ChooseCustomFileFolder(fileName);
                Grid.SetColumn(choose, 1);
                row.Children.Add(choose);

                if (hasChoice)
                {
                    var reset = SmallActionButton("Reset", 56);
                    reset.Click += (_, _) => ResetCustomFileFolder(fileName);
                    Grid.SetColumn(reset, 2);
                    row.Children.Add(reset);
                }

                CustomFilesList.Children.Add(row);
            }
        }

        private Button SmallActionButton(string label, double width) => new()
        {
            Style = (Style)FindResource("RefreshButtonStyle"),
            Width = width,
            Height = 28,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            BorderBrush = (Brush)FindResource("BorderBrush"),
            Content = new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = (Brush)FindResource("PurpleSoftBrush")
            }
        };

        private void ChooseCustomFileFolder(string fileName)
        {
            if (!TryFindInstallRoot(out var installRoot, out var details))
            {
                MessageBox.Show(this, "Couldn't find your Rocket League install folder.\n\n" + details,
                    "Custom files", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var targets = LoadCustomTargets();
            var currentRelative = targets.TryGetValue(fileName, out var saved) ? saved : DefaultCustomTarget;
            var currentFolder = ResolveWithinInstall(installRoot, currentRelative);

            var dialog = new OpenFolderDialog
            {
                Title = $"Folder for {fileName}",
                InitialDirectory = currentFolder != null && Directory.Exists(currentFolder) ? currentFolder : installRoot
            };
            if (dialog.ShowDialog(this) != true)
                return;

            var relative = Path.GetRelativePath(installRoot, dialog.FolderName);
            if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar) || Path.IsPathRooted(relative))
            {
                MessageBox.Show(this,
                    "Pick a folder inside the Rocket League folder:\n" + installRoot,
                    "Custom files", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (relative.Equals(DefaultCustomTarget, StringComparison.OrdinalIgnoreCase))
                targets.Remove(fileName);
            else
                targets[fileName] = relative;

            SaveCustomTargets(targets);
            RebuildCustomFilesList();

            // The file is only applied if the game already has one with this name there.
            if (!File.Exists(Path.Combine(dialog.FolderName, fileName)))
            {
                var similar = FindSimilarFileNames(dialog.FolderName, fileName);
                MessageBox.Show(this,
                    $"There's no file called {fileName} in that folder, so it won't be applied until the game has one there." +
                    (similar.Count > 0 ? "\n\nSimilar names in that folder: " + string.Join(", ", similar) : string.Empty),
                    "Custom files", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void ResetCustomFileFolder(string fileName)
        {
            var targets = LoadCustomTargets();
            if (targets.Remove(fileName))
                SaveCustomTargets(targets);

            RebuildCustomFilesList();
        }

        private void CustomFilesCloseButton_Click(object sender, RoutedEventArgs e)
        {
            var backToModManager = _customFilesFromModManager;
            _customFilesFromModManager = false;

            CloseToolPanel(CustomFilesPanel);

            if (backToModManager)
            {
                // Keep the in-memory selections intact. LoadGameModsPanel reads the last-applied
                // settings from disk and would overwrite any edits that haven't been applied yet.
                OpenToolPanel(GameModsPanel, GameModsPanelExtraHeight);
                RefreshGameModsStatus();
            }
        }

        private void CustomFilesOpenFolderButton_Click(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(CustomFilesFolder);

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{CustomFilesFolder}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppLog.Write("CustomFilesOpenFolderButton_Click", ex);
                MessageBox.Show(this,
                    $"Put your custom files in:\n{CustomFilesFolder}\n\n(The folder couldn't be opened: {ex.Message})",
                    "Custom files", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void CustomFilesApplyButton_Click(object sender, RoutedEventArgs e)
        {
            // Same action as the "Apply custom files" menu item (it shows its own result message).
            CustomFilesButton_Click(sender, e);
            RebuildCustomFilesList();
        }
    }
}
