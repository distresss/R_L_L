// RL Launcher - AutoGgPatcher.cs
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

namespace RLLauncher.GameMods
{
    // Installs and removes Auto GG in the game's UI package (GFxShell_SF.upk), using the backup layer for
    // every change to the game folder:
    //
    //   1. Only game builds R_L_L recognises are patched (the file's SHA-256 must be a known stock one).
    //   2. The patched package is built from the verified stock bytes and checked completely IN MEMORY
    //      first; if anything fails, nothing in the game folder has been touched.
    //   3. GameModBackup saves the original, swaps the file in atomically and verifies it.
    //   4. The file now in the game folder is opened again and checked; if that fails, the original is
    //      restored straight away.
    internal sealed class AutoGgPatcher
    {
        public const string PackagePath = "TAGame/CookedPCConsole/GFxShell_SF.upk";
        public const string Feature = "auto-gg";
        public const string PatcherVersion = "auto-gg-instantsuite-1";

        // SHA-256 of the stock GFxShell_SF.upk for known game builds (oldest first;
        // the last one is the build current at the time of writing).
        public static readonly IReadOnlySet<string> KnownStockSha256 = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "10f4abf4fdecddbee84a8076727932bbcf0b9b626baba04947c62fa67c14c95c",
            "5a636b32161918571b4a46111b995ad3d50fcd6a41c4c8ace89d97f307c1bdf1",
            "936ffb471c126bcb678836d7a76136d0b6041a8eecd6376371b70d008f839382",
            "5918e62740d77e9c00907aa8c33c4e545c73c4926a9aec5db50621f93539f40c",
            "9fbc7dc31074649fe647c2d840b2bdb3b9c0cb1cbde9a8eba871b16f01aea93f"
        };

        private readonly GameModBackup _backup;
        private readonly string _installRoot;
        private readonly string _dataDirectory;
        private readonly UpkKeyring _keys;
        private readonly byte[] _module;
        private readonly IReadOnlySet<string> _knownStock;
        private readonly Action<string>? _log;

        public AutoGgPatcher(string installRoot, string dataDirectory, UpkKeyring keys, byte[] module,
            IReadOnlySet<string>? knownStock = null, Action<string>? log = null)
        {
            _installRoot = installRoot;
            _dataDirectory = dataDirectory;
            _keys = keys;
            _module = module;
            _knownStock = knownStock ?? KnownStockSha256;
            _log = log;
            _backup = new GameModBackup(installRoot, dataDirectory, log);
        }

        // Test hook: an extra check of the installed file; a non-null answer triggers the rollback.
        internal Func<string, string?>? ExtraVerification { get; set; }

        public GameModInspection Inspect() => _backup.Inspect(PackagePath);

        public bool IsKnownStock(string sha256) => IsStock(sha256);

        // The built-in list is the first choice. The official Epic/Legendary manifest is the second, so
        // a game update that changes the stock file still works without a launcher update.
        private bool IsStock(string? sha256) =>
            sha256 != null &&
            (_knownStock.Contains(sha256) || OfficialStock.Matches(_installRoot, PackagePath, sha256));

        public GameModResult Restore()
        {
            var inspection = _backup.Inspect(PackagePath);
            if (inspection.Error == null &&
                inspection.Entry != null &&
                inspection.Status == GameModFileStatus.Modified &&
                inspection.CurrentSha256 != null &&
                IsStock(inspection.CurrentSha256))
                return _backup.Rebaseline(PackagePath, inspection.CurrentSha256);

            return _backup.Restore(PackagePath);
        }

        public GameModResult Apply()
        {
            try
            {
                if (!GameModFileOps.TryResolveTarget(_installRoot, PackagePath, out var rel, out var full, out var pathError))
                    return new GameModResult(GameModOutcome.Refused, PackagePath, pathError);

                var inspection = _backup.Inspect(PackagePath);
                if (inspection.Error != null)
                    return new GameModResult(GameModOutcome.Failed, rel, inspection.Error);

                // If a game update replaced a file R_L_L had already managed, adopt the new stock file as
                // the saved original, but only when its hash is a recognised stock build. Anything else
                // is refused and left untouched.
                if (inspection.Entry != null && inspection.Status == GameModFileStatus.Modified)
                {
                    var currentHash = inspection.CurrentSha256;
                    if (currentHash == null || !IsStock(currentHash))
                        return new GameModResult(GameModOutcome.Refused, rel,
                            "This game version isn't recognised (the file's SHA-256 is " + (currentHash ?? "unknown") +
                            "). Auto GG only patches game builds it knows, so nothing was changed.");

                    var rebased = _backup.Rebaseline(PackagePath, currentHash);
                    if (!rebased.Succeeded)
                        return rebased;

                    inspection = _backup.Inspect(PackagePath);
                    if (inspection.Error != null)
                        return new GameModResult(GameModOutcome.Failed, rel, inspection.Error);
                }

                // 1. The baseline: the stock bytes the patch is built from.
                byte[] baseline;
                if (inspection.Entry == null)
                {
                    if (!File.Exists(full))
                        return new GameModResult(GameModOutcome.Refused, rel, "GFxShell_SF.upk was not found in the game folder.");

                    baseline = File.ReadAllBytes(full);
                    var hash = Sha256(baseline);
                    if (!IsStock(hash))
                        return new GameModResult(GameModOutcome.Refused, rel,
                            "This game version isn't recognised (the file's SHA-256 is " + hash + "). Auto GG only patches " +
                            "game builds it knows, so nothing was changed.");
                }
                else
                {
                    if (!IsStock(inspection.Entry.OriginalSha256))
                        return new GameModResult(GameModOutcome.Refused, rel,
                            "The saved original isn't a recognised game build, so nothing was changed.");

                    if (inspection.BackupPath == null || !File.Exists(inspection.BackupPath))
                        return new GameModResult(GameModOutcome.Failed, rel, "The saved original is missing. Nothing was changed.");

                    baseline = File.ReadAllBytes(inspection.BackupPath);
                    if (!string.Equals(Sha256(baseline), inspection.Entry.OriginalSha256, StringComparison.OrdinalIgnoreCase))
                        return new GameModResult(GameModOutcome.Failed, rel, "The saved original doesn't match its recorded hash. Nothing was changed.");
                }

                // 2. Build and check the patched package without touching the game folder.
                var patched = BuildPatched(baseline, out var movieCount);

                // 3. Let the backup layer back up, swap in and verify.
                var workFolder = Path.Combine(_dataDirectory, "work");
                Directory.CreateDirectory(workFolder);
                var workFile = Path.Combine(workFolder, "GFxShell_SF.upk.patched");
                File.WriteAllBytes(workFile, patched);
                try
                {
                    var result = _backup.Apply(PackagePath, workFile, new[] { Feature }, null, PatcherVersion);
                    if (!result.Succeeded)
                        return result;

                    // 4. Open what is in the game folder now; roll back if it doesn't hold up.
                    var problem = VerifyInstalled(full, movieCount);
                    if (problem != null)
                    {
                        var rollback = _backup.Restore(PackagePath);
                        return new GameModResult(GameModOutcome.Failed, rel,
                            "The installed file failed its final check (" + problem + "). " +
                            (rollback.Succeeded ? "The original was restored." : "Restoring the original also failed: " + rollback.Message));
                    }

                    return result;
                }
                finally
                {
                    GameModFileOps.TryDelete(workFile);
                }
            }
            catch (UpkFormatException ex)
            {
                _log?.Invoke("AutoGg: " + ex);
                return new GameModResult(GameModOutcome.Failed, PackagePath, ex.Message + " Nothing was changed.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException)
            {
                _log?.Invoke("AutoGg: " + ex);
                return new GameModResult(GameModOutcome.Failed, PackagePath, "Couldn't complete: " + ex.Message);
            }
        }

        // The stock package with Auto GG added to every UI movie that has the stock methods. Throws
        // UpkFormatException when anything about it is off.
        private byte[] BuildPatched(byte[] baseline, out int patchedMovies)
        {
            var opened = UpkContainer.Open(baseline, _keys);
            var plain = UpkContainer.Unpack(baseline, opened);
            var movies = UpkPackage.Parse(plain).FindMovies();
            if (movies.Count == 0)
                throw new UpkFormatException("No UI movies were found in the package.");

            var edited = (byte[])plain.Clone();
            var wire = UpkInstantSuite.AutoGgOnlyWire;
            patchedMovies = 0;
            foreach (var movie in movies)
            {
                var raw = plain.AsSpan(movie.BlobOffset, movie.BlobLength).ToArray();
                var result = UpkInstantSuite.PatchMovie(raw, _module, wire);
                if (result == null)
                    continue;

                result.CopyTo(edited, movie.BlobOffset);
                patchedMovies++;
            }

            if (patchedMovies == 0)
                throw new UpkFormatException("None of the UI movies has the methods Auto GG hooks into (the game's UI may have changed).");

            var repacked = UpkContainer.RepackSameLayout(baseline, edited, _keys);
            var problem = UpkContainer.VerifyLayoutPreserved(baseline, repacked, _keys)
                ?? UpkContainer.VerifyRepack(repacked, edited, _keys, exact: true)
                ?? VerifyInstalledBytes(repacked, patchedMovies);
            if (problem != null)
                throw new UpkFormatException("The patched package failed its check: " + problem);

            return repacked;
        }

        private string? VerifyInstalled(string fullPath, int expectedMovies)
        {
            try
            {
                return VerifyInstalledBytes(File.ReadAllBytes(fullPath), expectedMovies) ?? ExtraVerification?.Invoke(fullPath);
            }
            catch (IOException ex)
            {
                return ex.Message;
            }
        }

        // Opens a patched package and checks that the expected number of movies carry the module.
        private string? VerifyInstalledBytes(byte[] file, int expectedMovies)
        {
            try
            {
                var package = UpkPackage.Parse(UpkContainer.Unpack(file, _keys));
                var carrying = 0;
                foreach (var movie in package.FindMovies())
                {
                    var swf = UpkSwf.Plain(package.Data.AsSpan(movie.BlobOffset, movie.BlobLength).ToArray());
                    if (UpkSwf.AbcBlocks(swf, UpkSwf.Tags(swf)).Any(a => a.Name == "RLLauncher_InstantSuite"))
                        carrying++;
                }

                return carrying == expectedMovies ? null : $"{carrying} movie(s) carry the module, expected {expectedMovies}";
            }
            catch (UpkFormatException ex)
            {
                return ex.Message;
            }
        }

        private static string Sha256(byte[] data) =>
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();
    }
}
