// RL Launcher - GameModManifest.cs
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
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RLLauncher.GameMods
{
    internal enum GameModFileState
    {
        Original,   // the game file is the saved original
        Pending,    // a change was started; recovery decides how it ended (see GameModBackup.Recover)
        Applied,    // the game file is the version R_L_L wrote
        Conflict    // the game file matched neither the original nor R_L_L's version when last checked
    }

    // One game file that R_L_L manages.
    internal sealed class GameModFileEntry
    {
        // Relative to the game folder, always with "/" separators.
        public string RelativePath { get; set; } = string.Empty;

        // File name inside the backups folder (kept outside the game folder). Named after the
        // original's SHA-256, so a backup is never overwritten by a different file.
        public string BackupFileName { get; set; } = string.Empty;

        public string OriginalSha256 { get; set; } = string.Empty;

        // The hash R_L_L last wrote and verified; null while the file is in its original state.
        public string? AppliedSha256 { get; set; }

        // The hash a started-but-unfinished change was heading for (only meaningful while Pending).
        public string? PendingSha256 { get; set; }

        // The features that shaped the applied file (a shared package can carry several).
        public List<string> Features { get; set; } = new();

        public GameModFileState State { get; set; } = GameModFileState.Original;

        public DateTime FirstBackedUpUtc { get; set; }
        public DateTime LastChangedUtc { get; set; }

        // Optional notes for later: which game build the baseline came from, which patcher wrote the file.
        public string? GameVersion { get; set; }
        public string? PatcherVersion { get; set; }

        // Backups that an explicit rebaseline replaced. The files stay on disk; nothing deletes them.
        public List<string> SupersededBackups { get; set; } = new();
    }

    // Everything R_L_L knows about the game files it manages, saved as manifest.json in the data folder.
    internal sealed class GameModManifest
    {
        public const int CurrentVersion = 1;
        public const string FileName = "manifest.json";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public int Version { get; set; } = CurrentVersion;

        // The game folder these backups belong to.
        public string InstallPath { get; set; } = string.Empty;

        public List<GameModFileEntry> Files { get; set; } = new();

        public GameModFileEntry? Find(string relativePath) =>
            Files.FirstOrDefault(f => string.Equals(f.RelativePath, relativePath, GameModFileOps.PathComparison));

        // Loads manifest.json. No file at all means a fresh, empty manifest. A damaged file falls back
        // to manifest.json.bak; if that is unusable too, loading fails (and the damaged file is kept)
        // rather than starting empty, because an empty manifest would forget which backups exist.
        public static bool TryLoad(string dataDirectory, string installRoot,
            out GameModManifest manifest, out string error)
        {
            error = string.Empty;
            manifest = new GameModManifest { InstallPath = installRoot };

            var path = Path.Combine(dataDirectory, FileName);
            var backupPath = path + ".bak";
            if (!File.Exists(path) && !File.Exists(backupPath))
                return true;

            GameModManifest? loaded = null;
            string? problem = null;
            if (!TryRead(path, out loaded, out problem))
                TryRead(backupPath, out loaded, out _);

            if (loaded == null)
            {
                KeepDamagedCopy(path);
                error = "The game-mod manifest is damaged and no usable copy was found" +
                        (problem != null ? $" ({problem})" : string.Empty) +
                        ". Nothing was changed. Copy kept as " + FileName + ".damaged-*.";
                return false;
            }

            if (!string.IsNullOrEmpty(loaded.InstallPath) &&
                !string.Equals(GameModFileOps.NormalizeDirectory(loaded.InstallPath), installRoot,
                    GameModFileOps.PathComparison))
            {
                error = $"These game-file backups belong to a different Rocket League folder ({loaded.InstallPath}), " +
                        $"not {installRoot}. Nothing was changed.";
                return false;
            }

            loaded.InstallPath = installRoot;
            manifest = loaded;
            return true;
        }

        // Writes to a temporary file, checks it reads back, keeps the previous good file as .bak, then
        // swaps the new one in (the same approach as launcher-settings.json).
        public void Save(string dataDirectory)
        {
            Directory.CreateDirectory(dataDirectory);
            var path = Path.Combine(dataDirectory, FileName);
            var tempPath = path + ".tmp";
            var json = JsonSerializer.Serialize(this, JsonOptions);

            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(true);
            }

            if (!TryRead(tempPath, out _, out var readBackProblem))
                throw new InvalidDataException("The manifest didn't read back correctly: " + readBackProblem);

            if (TryRead(path, out _, out _))
            {
                try { File.Copy(path, path + ".bak", overwrite: true); }
                catch { /* the .bak is a bonus */ }
            }

            File.Move(tempPath, path, overwrite: true);
        }

        private static bool TryRead(string path, out GameModManifest? manifest, out string? problem)
        {
            manifest = null;
            problem = null;

            try
            {
                if (!File.Exists(path))
                {
                    problem = "file not found";
                    return false;
                }

                manifest = JsonSerializer.Deserialize<GameModManifest>(File.ReadAllText(path), JsonOptions);
                if (manifest == null)
                {
                    problem = "empty file";
                    return false;
                }

                if (manifest.Version > CurrentVersion)
                {
                    problem = $"written by a newer version of R_L_L (manifest version {manifest.Version})";
                    manifest = null;
                    return false;
                }

                manifest.Files ??= new List<GameModFileEntry>();
                return true;
            }
            catch (Exception ex)
            {
                manifest = null;
                problem = ex.Message;
                return false;
            }
        }

        private static void KeepDamagedCopy(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Copy(path, path + ".damaged-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"), overwrite: false);
            }
            catch
            {
                // Best effort.
            }
        }
    }
}
