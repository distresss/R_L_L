// RL Launcher - MatchMapPatcher.cs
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
using System.Text.Json;

namespace RLLauncher.GameMods
{
    // One step of a long match-map run, for the panel's status line.
    internal readonly record struct MatchMapProgress(int Completed, int Total, string Label);

    internal sealed class MatchMapApplyResult
    {
        public bool Succeeded { get; init; }
        public string Message { get; init; } = string.Empty;
        public int Replaced { get; init; }
        public int Skipped { get; init; }
        public IReadOnlyList<GameModResult> Problems { get; init; } = Array.Empty<GameModResult>();
    }

    // Replaces every stock standard Soccar arena with a copy of one chosen arena, so every match loads
    // that arena no matter which map the server picked. Each replaced file keeps its own key, package
    // id, network object count and forced packages, which is what makes it safe online.
    //
    // The real files are only ever built from stock bytes (checked against known SHA-256 values) and
    // always go through GameModBackup, so the original is saved and Restore puts it back.
    internal sealed class MatchMapPatcher
    {
        public const string Feature = "match-map";
        public const string PatcherVersion = "match-map-1";

        private readonly string _installRoot;
        private readonly string _dataDirectory;
        private readonly UpkKeyring? _keys;
        private readonly GameModBackup _backup;
        private readonly Action<string>? _log;

        public MatchMapPatcher(string installRoot, string dataDirectory, UpkKeyring? keys,
            Action<string>? log = null)
        {
            _installRoot = installRoot;
            _dataDirectory = dataDirectory;
            _keys = keys;
            _log = log;
            _backup = new GameModBackup(installRoot, dataDirectory, log);
        }

        public string CookedFolder => Path.Combine(_installRoot, "TAGame", "CookedPCConsole");

        private string WorkFolder => Path.Combine(_dataDirectory, "match-map-work");

        private string StateFile => Path.Combine(_dataDirectory, "match-map.json");

        public static string RelativePath(string fileName) => "TAGame/CookedPCConsole/" + fileName;

        // A stock arena hash either comes from the built-in table or from an official Epic/Legendary
        // manifest, so a game update doesn't need a new launcher build just to refresh the hashes.
        private bool IsStock(string fileName, string? sha256)
        {
            if (sha256 == null)
                return false;
            var known = MatchMaps.StockHash(fileName);
            if (known != null && GameModFileOps.HashEquals(sha256, known))
                return true;
            return OfficialStock.Matches(_installRoot, RelativePath(fileName), sha256);
        }

        public bool KeysAvailable => _keys != null;

        public bool HasSavedOriginals => _backup.ManagedEntries(Feature).Count > 0;

        public int ManagedFileCount => _backup.ManagedEntries(Feature).Count;

        public int AppliedFileCount => _backup.ManagedEntries(Feature)
            .Count(entry => entry.State == GameModFileState.Applied);

        // The arena the installed files were built from. Only used for the panel's label; the
        // manifest remains the source of truth for what is installed.
        public string? RecordedDonor
        {
            get
            {
                try
                {
                    if (!File.Exists(StateFile))
                        return null;
                    using var document = JsonDocument.Parse(File.ReadAllText(StateFile));
                    return document.RootElement.TryGetProperty("donor", out var donor)
                        ? donor.GetString()
                        : null;
                }
                catch
                {
                    return null;
                }
            }
        }

        // The stock arenas this launcher is willing to work with, sorted the way the picker wants.
        public IReadOnlyList<MatchMapChoice> AvailableDonors() => MatchMaps.Available(CookedFolder);

        // ---- Apply ----------------------------------------------------------------------------------

        public MatchMapApplyResult Apply(string donorFile, Action<MatchMapProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (_keys == null)
                    return Failed("The package keys aren't set up yet, so game files can't be edited.");

                var donor = MatchMaps.PlainFileName(donorFile);
                if (donor == null || MatchMaps.Find(donor) == null)
                    return Failed("That arena isn't one of the game's standard Soccar arenas. Nothing was changed.");

                if (!Directory.Exists(CookedFolder))
                    return Failed("The game's CookedPCConsole folder wasn't found. Nothing was changed.");

                var donorPath = Path.Combine(CookedFolder, donor);
                if (!File.Exists(donorPath))
                    return Failed("That arena isn't in the game folder. Nothing was changed.");

                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = true,
                    MatchCasing = MatchCasing.CaseInsensitive
                };

                // If a different arena (or anything else) is installed, put the originals back first so
                // the new copy is always built from the untouched game. This also keeps the donor itself
                // from being analysed as a previously built copy.
                var installed = _backup.ManagedEntries(Feature);
                var sameDonor = installed.Count > 0 &&
                                string.Equals(RecordedDonor, donor, StringComparison.OrdinalIgnoreCase) &&
                                installed.All(entry =>
                                    _backup.Inspect(entry.RelativePath).Status == GameModFileStatus.Applied);
                if (sameDonor)
                {
                    return new MatchMapApplyResult
                    {
                        Succeeded = true,
                        Message = MatchMaps.Label(donor) + " is already in use.",
                        Replaced = installed.Count
                    };
                }

                if (installed.Count > 0)
                {
                    var restored = RestoreCore(progress, cancellationToken, out var restoreError);
                    if (!restored.Succeeded)
                        return restored;
                    if (restoreError != null)
                        return Failed(restoreError);
                }

                // Arenas restored before a game update keep their old saved original in the manifest
                // even though the game has since replaced the file with a new stock build. Adopt any
                // such stock arena now so applying the match map doesn't stop on a false conflict.
                var adoptError = AdoptStockArenas();
                if (adoptError != null)
                    return Failed(adoptError);

                progress?.Invoke(new MatchMapProgress(0, 1, "Checking " + MatchMaps.Label(donor) + "..."));

                var donorHash = GameModFileOps.Sha256Hex(donorPath);
                if (!IsStock(donor, donorHash))
                    return Failed(
                        "This game version isn't recognised, so the match map wasn't changed. " +
                        "It only works with a stock game build.\n\n(" + donor + " SHA-256: " +
                        donorHash + ")");

                var donorBytes = File.ReadAllBytes(donorPath);
                MatchMapDonor donorInfo;
                try
                {
                    donorInfo = MatchMapAlias.AnalyzeDonor(donor, donorBytes, _keys);
                }
                catch (Exception ex) when (ex is UpkFormatException or IOException or UnauthorizedAccessException)
                {
                    _log?.Invoke("MatchMap: donor failed: " + ex);
                    return Failed("The chosen arena couldn't be read: " + ex.Message + " Nothing was changed.");
                }

                var candidates = new List<string>();
                foreach (var path in Directory.EnumerateFiles(CookedFolder, "*_P.upk", options))
                {
                    var name = Path.GetFileName(path);
                    if (!MatchMaps.IsCandidate(name) ||
                        !MatchMaps.IsKnownStock(name) ||
                        string.Equals(name, donor, StringComparison.OrdinalIgnoreCase))
                        continue;
                    candidates.Add(name);
                }

                candidates.Sort(StringComparer.OrdinalIgnoreCase);

                try
                {
                    GameModFileOps.CleanupTempFiles(WorkFolder, "*");
                }
                catch (Exception ex)
                {
                    _log?.Invoke("MatchMap: couldn't clean the work folder: " + ex.Message);
                }

                Directory.CreateDirectory(WorkFolder);

                var replaced = 0;
                var skipped = 0;
                var problems = new List<GameModResult>();
                var total = candidates.Count;
                var index = 0;

                foreach (var name in candidates)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    index++;
                    progress?.Invoke(new MatchMapProgress(index, total, name));

                    var path = Path.Combine(CookedFolder, name);
                    byte[] original;
                    try
                    {
                        original = File.ReadAllBytes(path);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        skipped++;
                        _log?.Invoke("MatchMap: skipped " + name + ": " + ex.Message);
                        continue;
                    }

                    // Only an exact stock file is replaced. A custom or half-updated arena is left alone.
                    var hash = GameModFileOps.Sha256Hex(original);
                    if (!IsStock(name, hash))
                    {
                        skipped++;
                        _log?.Invoke("MatchMap: skipped " + name + ": not the stock file.");
                        continue;
                    }

                    MatchMapTarget target;
                    try
                    {
                        target = MatchMapAlias.AnalyzeTarget(name, original, _keys);
                    }
                    catch (Exception ex) when (ex is UpkFormatException or IOException)
                    {
                        skipped++;
                        _log?.Invoke("MatchMap: skipped " + name + ": " + ex.Message);
                        continue;
                    }

                    if (target.BoostActors.Count != 34 || !SameArchetypes(donorInfo, target))
                    {
                        skipped++;
                        _log?.Invoke("MatchMap: skipped " + name + ": different boost-pad layout.");
                        continue;
                    }

                    byte[] alias;
                    try
                    {
                        alias = MatchMapAlias.Build(donorInfo, target);
                    }
                    catch (Exception ex) when (ex is UpkFormatException or IOException or ArgumentException)
                    {
                        _log?.Invoke("MatchMap: building " + name + " failed: " + ex);
                        problems.Add(new GameModResult(GameModOutcome.Failed, RelativePath(name),
                            "The arena couldn't be rebuilt: " + ex.Message));
                        break;
                    }

                    var verifyProblem = VerifyAlias(alias, target, _keys);
                    if (verifyProblem != null)
                    {
                        _log?.Invoke("MatchMap: verifying " + name + " failed: " + verifyProblem);
                        problems.Add(new GameModResult(GameModOutcome.Failed, RelativePath(name),
                            "The rebuilt arena didn't pass its safety check: " + verifyProblem));
                        break;
                    }

                    var staged = Path.Combine(WorkFolder, name);
                    try
                    {
                        File.WriteAllBytes(staged, alias);
                        var applied = _backup.Apply(RelativePath(name), staged,
                            new[] { Feature }, patcherVersion: PatcherVersion);
                        if (applied.Outcome == GameModOutcome.Applied || applied.Outcome == GameModOutcome.AlreadyApplied)
                        {
                            replaced++;
                        }
                        else
                        {
                            problems.Add(applied);
                            _log?.Invoke("MatchMap: apply " + name + " said: " + applied.Message);
                            break;
                        }
                    }
                    finally
                    {
                        try
                        {
                            File.Delete(staged);
                        }
                        catch
                        {
                            // The work folder is cleaned on the next run.
                        }
                    }
                }

                if (replaced == 0 && problems.Count > 0)
                {
                    return new MatchMapApplyResult
                    {
                        Succeeded = false,
                        Message = "The match map couldn't be applied. " +
                                  string.Join(" ", problems.Take(3).Select(ProblemText)),
                        Skipped = skipped,
                        Problems = problems
                    };
                }

                if (replaced == 0)
                    return Failed("No standard Soccar arenas could be replaced, so nothing was changed. " +
                                  "Your game version may be newer than this build understands.");

                if (problems.Count > 0)
                {
                    return new MatchMapApplyResult
                    {
                        Succeeded = false,
                        Message = "The match map stopped after " + replaced + " arenas. " +
                                  string.Join(" ", problems.Take(3).Select(ProblemText)) +
                                  " The ones already replaced are safe and valid; apply again to finish.",
                        Replaced = replaced,
                        Skipped = skipped,
                        Problems = problems
                    };
                }

                WriteState(donor);
                var label = MatchMaps.Label(donor);
                var message = skipped == 0
                    ? "Every match will now use " + label + " (" + replaced + " arena files replaced)."
                    : "Matches will now use " + label + " (" + replaced + " arena files replaced). " +
                      skipped + (skipped == 1
                          ? " arena keeps the original look."
                          : " arenas keep the original look.");
                return new MatchMapApplyResult
                {
                    Succeeded = true,
                    Message = message,
                    Replaced = replaced,
                    Skipped = skipped
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log?.Invoke("MatchMap: unexpected apply error: " + ex);
                return Failed("The match map couldn't be applied: " + ex.Message +
                              " Any arena files that were replaced are safe and valid.");
            }
        }

        // ---- Restore --------------------------------------------------------------------------------

        public MatchMapApplyResult Restore(Action<MatchMapProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var result = RestoreCore(progress, cancellationToken, out var error);
                if (error != null)
                    return Failed(error);
                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log?.Invoke("MatchMap: unexpected restore error: " + ex);
                return Failed("The original arenas couldn't be put back: " + ex.Message);
            }
        }

        private MatchMapApplyResult RestoreCore(Action<MatchMapProgress>? progress,
            CancellationToken cancellationToken, out string? error)
        {
            error = null;
            var entries = _backup.ManagedEntries(Feature);
            var problems = new List<GameModResult>();
            var restored = 0;
            var index = 0;

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                index++;
                progress?.Invoke(new MatchMapProgress(index, entries.Count, Path.GetFileName(entry.RelativePath)));

                var inspection = _backup.Inspect(entry.RelativePath);
                if (inspection.Status is GameModFileStatus.NotManaged or GameModFileStatus.Missing)
                    continue;

                // A game update may have replaced an arena R_L_L had modified. When the new file is
                // proven stock, adopt it as the saved original instead of refusing to restore.
                if (inspection.Status == GameModFileStatus.Modified &&
                    inspection.CurrentSha256 != null &&
                    IsStock(Path.GetFileName(entry.RelativePath), inspection.CurrentSha256))
                {
                    var rebased = _backup.Rebaseline(entry.RelativePath, inspection.CurrentSha256);
                    if (!rebased.Succeeded)
                    {
                        problems.Add(rebased);
                        _log?.Invoke("MatchMap: rebaseline " + entry.RelativePath + " said: " + rebased.Message);
                    }
                    else
                    {
                        restored++;
                    }
                    continue;
                }

                var result = _backup.Restore(entry.RelativePath);
                if (result.Outcome == GameModOutcome.Restored ||
                    result.Outcome == GameModOutcome.AlreadyOriginal)
                {
                    restored++;
                }
                else
                {
                    problems.Add(result);
                    _log?.Invoke("MatchMap: restore " + entry.RelativePath + " said: " + result.Message);
                }
            }

            if (problems.Count == 0)
            {
                DeleteState();
                if (entries.Count == 0)
                    return new MatchMapApplyResult
                    {
                        Succeeded = true,
                        Message = "The arena files were already original."
                    };

                return new MatchMapApplyResult
                {
                    Succeeded = true,
                    Message = "The original arena files are back (" + restored + " restored).",
                    Replaced = restored
                };
            }

            error = "Some arena files couldn't be put back, so nothing else was changed. " +
                    string.Join(" ", problems.Take(3).Select(p => Path.GetFileName(p.RelativePath) + ": " + p.Message));
            return new MatchMapApplyResult
            {
                Succeeded = false,
                Message = error,
                Problems = problems
            };
        }

        // ---- Checks ---------------------------------------------------------------------------------

        private static string ProblemText(GameModResult problem) =>
            Path.GetFileName(problem.RelativePath) + ": " + problem.Message;

        // A game update can replace arena files R_L_L had restored earlier while their saved
        // originals still point at the previous build. When the live file is proven to be a stock
        // package, make it the new saved original; leave any unknown-looking file untouched.
        private string? AdoptStockArenas()
        {
            var problems = new List<GameModResult>();
            foreach (var entry in _backup.ManagedEntries())
            {
                var name = Path.GetFileName(entry.RelativePath);
                if (!string.Equals(entry.RelativePath.Replace('\\', '/'), RelativePath(name),
                        StringComparison.OrdinalIgnoreCase) ||
                    !MatchMaps.IsCandidate(name) || !MatchMaps.IsKnownStock(name))
                    continue;

                var inspection = _backup.Inspect(entry.RelativePath);
                if (inspection.Error != null ||
                    inspection.Status != GameModFileStatus.Modified ||
                    inspection.CurrentSha256 == null ||
                    !IsStock(name, inspection.CurrentSha256))
                    continue;

                var rebased = _backup.Rebaseline(entry.RelativePath, inspection.CurrentSha256);
                if (rebased.Succeeded)
                {
                    _log?.Invoke("MatchMap: adopted updated stock arena " + name);
                }
                else
                {
                    problems.Add(rebased);
                    _log?.Invoke("MatchMap: could not adopt stock arena " + name + ": " + rebased.Message);
                }
            }

            if (problems.Count == 0)
                return null;
            return "The saved arena originals couldn't be updated for this game version. " +
                   string.Join(" ", problems.Take(3).Select(ProblemText));
        }

        private static bool SameArchetypes(MatchMapDonor donor, MatchMapTarget target)
        {
            if (donor.BoostActors.Count != target.BoostActors.Count)
                return false;
            foreach (var archetype in donor.BoostActors.Keys)
            {
                if (!target.BoostActors.ContainsKey(archetype))
                    return false;
            }

            return true;
        }

        // Reads the rebuilt file back the same way the game will, and checks the things that make it a
        // valid online arena: its own key, its own package id, its network object count, its boost pads
        // and the packages it forces to load.
        private static string? VerifyAlias(byte[] alias, MatchMapTarget target, UpkKeyring keys)
        {
            UpkOpened reopened;
            try
            {
                reopened = UpkContainer.Open(alias, keys);
            }
            catch (Exception ex)
            {
                return "it can't be read back (" + ex.Message + ")";
            }

            if (reopened.KeyIndex != target.Opened.KeyIndex)
                return "it isn't encrypted with the arena's own key";

            if (!reopened.Summary.PackageGuid.AsSpan().SequenceEqual(target.PackageGuid))
                return "it lost the arena's package id";

            var networkCount = reopened.Summary.Generations.Count == 0
                ? 0
                : reopened.Summary.Generations[^1].NetObjectCount;
            if (target.GenerationNetObjectCount > 0 && networkCount != target.GenerationNetObjectCount)
                return "its network object count doesn't match";

            byte[] plain;
            try
            {
                plain = UpkContainer.Unpack(alias, reopened);
            }
            catch (Exception ex)
            {
                return "its data can't be unpacked (" + ex.Message + ")";
            }

            UpkPackage package;
            try
            {
                package = UpkPackage.Parse(plain);
            }
            catch (Exception ex)
            {
                return "its package tables can't be read (" + ex.Message + ")";
            }

            var pads = MatchMapAlias.FindBoostActors(package);
            if (pads.Count != 34)
                return "it doesn't have the standard 34 boost pads";

            foreach (var pair in target.BoostActors)
            {
                if (!pads.TryGetValue(pair.Key, out var pad) ||
                    !string.Equals(pad.Name, pair.Value.Name, StringComparison.Ordinal))
                    return "its boost pads have the wrong names";
            }

            foreach (var pair in target.ForcedPackages)
            {
                var match = package.Exports.FirstOrDefault(export =>
                    export.OuterIndex == 0 &&
                    package.ExportClassName(export) == "Package" &&
                    string.Equals(package.ResolveName(export.ObjectName), pair.Key,
                        StringComparison.OrdinalIgnoreCase));
                if (match == null ||
                    !match.NetObjects.SequenceEqual(pair.Value.Export.NetObjects) ||
                    !match.PackageGuid.AsSpan().SequenceEqual(pair.Value.Export.PackageGuid))
                    return "it doesn't load the same sub-packages (" + pair.Key + ")";
            }

            return null;
        }

        // ---- Small pieces ---------------------------------------------------------------------------

        private static MatchMapApplyResult Failed(string message) =>
            new() { Succeeded = false, Message = message };

        private void WriteState(string donor)
        {
            try
            {
                Directory.CreateDirectory(_dataDirectory);
                var stage = StateFile + ".tmp";
                File.WriteAllText(stage, JsonSerializer.Serialize(new { donor }));
                File.Move(stage, StateFile, overwrite: true);
            }
            catch (Exception ex)
            {
                _log?.Invoke("MatchMap: couldn't write the state file: " + ex.Message);
            }
        }

        private void DeleteState()
        {
            try
            {
                if (File.Exists(StateFile))
                    File.Delete(StateFile);
            }
            catch (Exception ex)
            {
                _log?.Invoke("MatchMap: couldn't delete the state file: " + ex.Message);
            }
        }
    }
}
