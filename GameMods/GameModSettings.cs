// RL Launcher - GameModSettings.cs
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
using System.Text.RegularExpressions;

namespace RLLauncher.GameMods
{
    // The user's choices for the game mods, saved as settings.json in the GameMods data folder (next to
    // manifest.json; never in the launcher folder, where every *.json counts as an account).
    //
    // Everything is off until the user turns it on, and each feature is a single, plain choice so the
    // screen built on top of this can stay simple. Values are checked on both save and load, so a
    // hand-edited or damaged file can never feed an odd name or path to a patcher.
    internal sealed class GameModSettings
    {
        public const int CurrentVersion = 3;
        public const string FileName = "settings.json";
        public const string DefaultFlipResetColor = "B8B6E3";
        public const string DefaultColorRow = "000000 FFFFFF";

        private static readonly Regex ColorPattern = new("^[0-9A-F]{6}$", RegexOptions.CultureInvariant);
        private static readonly Regex IdPattern = new("^[A-Za-z0-9_]{1,64}$", RegexOptions.CultureInvariant);
        private static readonly Regex MapPattern = new(@"^[A-Za-z0-9_]{1,64}\.upk$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        public int Version { get; set; } = CurrentVersion;

        // Send "gg" automatically when an online match ends.
        public bool AutoGg { get; set; }

        // Hide demo smoke, the BOOM! text and the demolition banner, as one choice.
        public bool HideDemoEffects { get; set; }

        // Lower graphics quality (textures, shadows, effects) while keeping personal settings.
        public bool PerformanceMode { get; set; }

        // Flip reset indicator color: six hex digits, no "#" (stored upper-case).
        public bool FlipResetEnabled { get; set; }
        public string FlipResetColor { get; set; } = DefaultFlipResetColor;

        // Map and lobby background are identified by the game's own names (letters, digits, underscore);
        // null means "leave the game alone". The patchers check the name against the real catalog.
        public string? MatchMap { get; set; }
        public string? LobbyBackground { get; set; }

        // The extra car-palette rows. Primary is the blue/orange team palette (10 swatches wide);
        // secondary is the accent palette (15 swatches wide). They are independent choices.
        public bool PrimaryColorRowEnabled { get; set; }
        public string PrimaryColorRow { get; set; } = DefaultColorRow;
        public bool SecondaryColorRowEnabled { get; set; }
        public string SecondaryColorRow { get; set; } = DefaultColorRow;

        // Version 1 had a single row for both palettes. It is read once, to upgrade old settings.
        public bool CustomColorRow { get; set; }

        [JsonIgnore]
        public bool AnyEnabled =>
            AutoGg || HideDemoEffects || PerformanceMode || FlipResetEnabled || MatchMap != null ||
            LobbyBackground != null || PrimaryColorRowEnabled || SecondaryColorRowEnabled;

        // Tidies values the way a user might type them: trims spaces, drops a leading "#", upper-cases
        // the color, and turns empty names into null. Rows that are left empty fall back to a plain
        // black-to-white gradient so the patcher always has something valid to draw.
        public void Normalize()
        {
            FlipResetColor = (FlipResetColor ?? string.Empty).Trim().TrimStart('#').ToUpperInvariant();
            MatchMap = string.IsNullOrWhiteSpace(MatchMap) ? null : MatchMap.Trim();
            LobbyBackground = string.IsNullOrWhiteSpace(LobbyBackground) ? null : LobbyBackground.Trim();

            UpgradeFromVersion1();

            PrimaryColorRow = ColorRow.Normalize(PrimaryColorRow);
            if (PrimaryColorRow.Length == 0)
                PrimaryColorRow = DefaultColorRow;

            SecondaryColorRow = ColorRow.Normalize(SecondaryColorRow);
            if (SecondaryColorRow.Length == 0)
                SecondaryColorRow = DefaultColorRow;
        }

        // Version 1 stored one on/off switch for a row that was added to both palettes at once.
        // Treat that as "both rows on" so an existing installation keeps working after the upgrade.
        private void UpgradeFromVersion1()
        {
            if (Version < 2 && CustomColorRow)
            {
                PrimaryColorRowEnabled = true;
                SecondaryColorRowEnabled = true;
            }
        }

        // True when every value is allowed (call Normalize first).
        public bool Validate(out string error)
        {
            error = string.Empty;

            if (!ColorPattern.IsMatch(FlipResetColor ?? string.Empty))
            {
                error = "The flip reset color must be six hex digits, like B8B6E3.";
                return false;
            }

            if (MatchMap != null && !MapPattern.IsMatch(MatchMap))
            {
                error = "The match map name isn't valid (it must be a package name like Park_Rainy_P.upk).";
                return false;
            }

            if (LobbyBackground != null && !IdPattern.IsMatch(LobbyBackground))
            {
                error = "The lobby background name isn't valid.";
                return false;
            }

            if (PrimaryColorRowEnabled && !ColorRow.TryParse(PrimaryColorRow, out _, out var primaryError))
            {
                error = "Primary car colors: " + primaryError;
                return false;
            }

            if (SecondaryColorRowEnabled && !ColorRow.TryParse(SecondaryColorRow, out _, out var secondaryError))
            {
                error = "Secondary car colors: " + secondaryError;
                return false;
            }

            return true;
        }

        // Loads settings.json. No file at all means fresh defaults (everything off). A damaged file falls
        // back to settings.json.bak; if that is unusable too, loading FAILS and the damaged file is kept.
        // Callers must check the result: on failure "settings" holds defaults, and treating that as
        // "the user turned everything off" would wrongly take their mods away.
        public static bool TryLoad(string dataDirectory, out GameModSettings settings, out string error)
        {
            error = string.Empty;
            settings = new GameModSettings();

            var path = Path.Combine(dataDirectory, FileName);
            var backupPath = path + ".bak";
            if (!File.Exists(path) && !File.Exists(backupPath))
                return true;

            GameModSettings? loaded = null;
            string? problem = null;
            if (!TryRead(path, out loaded, out problem))
                TryRead(backupPath, out loaded, out _);

            if (loaded == null)
            {
                KeepDamagedCopy(path);
                error = "The game-mod settings file is damaged and no usable copy was found" +
                        (problem != null ? $" ({problem})" : string.Empty) +
                        ". Nothing was changed. Copy kept as " + FileName + ".damaged-*.";
                return false;
            }

            settings = loaded;
            return true;
        }

        // Writes to a temporary file, checks it reads back, keeps the previous good file as .bak, then
        // swaps the new one in (the same approach as the manifest and launcher-settings.json).
        // Throws ArgumentException for values that aren't allowed.
        public void Save(string dataDirectory)
        {
            Normalize();
            if (!Validate(out var error))
                throw new ArgumentException(error);

            Version = CurrentVersion;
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
                throw new InvalidDataException("The settings didn't read back correctly: " + readBackProblem);

            if (TryRead(path, out _, out _))
            {
                try { File.Copy(path, path + ".bak", overwrite: true); }
                catch { /* the .bak is a bonus */ }
            }

            File.Move(tempPath, path, overwrite: true);
        }

        private static bool TryRead(string path, out GameModSettings? settings, out string? problem)
        {
            settings = null;
            problem = null;

            try
            {
                if (!File.Exists(path))
                {
                    problem = "file not found";
                    return false;
                }

                var parsed = JsonSerializer.Deserialize<GameModSettings>(File.ReadAllText(path), JsonOptions);
                if (parsed == null)
                {
                    problem = "empty file";
                    return false;
                }

                if (parsed.Version > CurrentVersion)
                {
                    problem = $"written by a newer version of R_L_L (settings version {parsed.Version})";
                    return false;
                }

                parsed.Normalize();
                if (!parsed.Validate(out var invalid))
                {
                    problem = invalid;
                    return false;
                }

                settings = parsed;
                return true;
            }
            catch (Exception ex)
            {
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
