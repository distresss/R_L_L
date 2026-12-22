// RL Launcher - GameModBackup.cs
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
    internal enum GameModOutcome
    {
        BackedUp,         // a new backup of the original was made
        AlreadyBackedUp,  // the original was already saved and the file is original or R_L_L's version
        Applied,          // the new file was written and verified
        AlreadyApplied,   // the game file already was that exact file
        Restored,         // the original was written back and verified
        AlreadyOriginal,  // the game file already was the original
        Recovered,        // an interrupted change was settled
        Conflict,         // the game file is something else; it was left alone
        Refused,          // the request was unsafe or didn't make sense; nothing was changed
        Failed            // something went wrong; the message says what state things are in
    }

    internal sealed class GameModResult
    {
        public GameModResult(GameModOutcome outcome, string relativePath, string message)
        {
            Outcome = outcome;
            RelativePath = relativePath;
            Message = message;
        }

        public GameModOutcome Outcome { get; }
        public string RelativePath { get; }
        public string Message { get; }

        public bool Succeeded => Outcome is not (GameModOutcome.Conflict or GameModOutcome.Refused or GameModOutcome.Failed);

        public override string ToString() => $"{Outcome}: {RelativePath} - {Message}";
    }

    internal enum GameModFileStatus
    {
        NotManaged,  // no entry for this file
        Original,    // the file matches the saved original
        Applied,     // the file matches what R_L_L last wrote
        Pending,     // matches the target of an interrupted change (run Recover)
        Modified,    // matches neither; something else changed it (a game update, repair, another tool)
        Missing      // the file isn't there (or can't be read)
    }

    internal sealed class GameModInspection
    {
        public GameModFileStatus Status { get; init; }
        public string? CurrentSha256 { get; init; }
        public string? BackupPath { get; init; }
        public GameModFileEntry? Entry { get; init; }
        public string? Error { get; init; }
    }

    // Keeps the original of every game file R_L_L changes, outside the game folder, and only ever
    // changes or restores a file when its current hash proves it is a file R_L_L knows about:
    //
    //   current hash == saved original        -> already original
    //   current hash == hash R_L_L applied    -> R_L_L may replace or restore it
    //   anything else                         -> a conflict: the file is NOT touched
    //
    // Every change is written to a temporary file, verified, swapped in, and verified again before it is
    // reported as done. A "Pending" note is saved before each swap, so an interrupted change can be
    // settled later by Recover(). Nothing here deletes a backup.
    //
    // This class has no UI and no link to the rest of the launcher; callers pass the game folder in.
    internal sealed class GameModBackup
    {
        private const string BackupFolderName = "backups";
        private const string LockFileName = "gamemods.lock";

        private readonly string _installRoot;
        private readonly string _dataDirectory;
        private readonly Action<string>? _log;
        private readonly object _gate = new();

        // Next to the Name Changer's data: %LocalAppData%\RLLauncher\GameMods. Not the launcher folder,
        // because every *.json there counts as an account, and not inside the game folder.
        public static string DefaultDataDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RLLauncher", "GameMods");

        public GameModBackup(string installRoot, string dataDirectory, Action<string>? log = null)
        {
            if (string.IsNullOrWhiteSpace(installRoot))
                throw new ArgumentException("The game folder is required.", nameof(installRoot));
            if (string.IsNullOrWhiteSpace(dataDirectory))
                throw new ArgumentException("The data folder is required.", nameof(dataDirectory));

            _installRoot = GameModFileOps.NormalizeDirectory(installRoot);
            _dataDirectory = GameModFileOps.NormalizeDirectory(dataDirectory);

            if (GameModFileOps.IsInsideOrSame(_installRoot, _dataDirectory))
                throw new ArgumentException("The backup folder must be outside the Rocket League folder.", nameof(dataDirectory));

            _log = log;
        }

        private string BackupFolder => Path.Combine(_dataDirectory, BackupFolderName);

        // ---- Public operations ----------------------------------------------------------------------

        // Saves the original of a game file (once). Safe to call again: it never replaces a backup.
        // expectedOriginalSha256 is optional proof that the file really is stock (for example from
        // Legendary's own hashes); when given and different, nothing is backed up.
        public GameModResult EnsureBackup(string relativePath, string? expectedOriginalSha256 = null) =>
            RunTarget(relativePath, (manifest, rel, full) =>
            {
                var interrupted = CheckNotPending(manifest, rel);
                return interrupted ?? EnsureBackupCore(manifest, rel, full, expectedOriginalSha256);
            });

        // Writes sourceFile over the game file. The original is backed up first, and the swap only counts
        // once the game file hashes to the source's hash. "features" records what shaped the file.
        public GameModResult Apply(string relativePath, string sourceFile,
            IReadOnlyCollection<string> features, string? gameVersion = null, string? patcherVersion = null) =>
            RunTarget(relativePath, (manifest, rel, full) =>
                ApplyCore(manifest, rel, full, sourceFile, features, gameVersion, patcherVersion));

        // Puts the original back, but only when the game file is the original or exactly what R_L_L wrote.
        public GameModResult Restore(string relativePath) =>
            RunTarget(relativePath, RestoreCore);

        // For when the game file is a new official file (after a game update or repair) and you want
        // it to become the saved original. Refused if the file is the one R_L_L modified. The caller
        // must only use this for a file whose hash proves it is a stock build R_L_L recognises, or
        // after the user's explicit confirmation. The previous backup stays on disk.
        public GameModResult Rebaseline(string relativePath, string? expectedOriginalSha256 = null) =>
            RunTarget(relativePath, (manifest, rel, full) =>
                RebaselineCore(manifest, rel, full, expectedOriginalSha256));

        // Settles changes that were interrupted (a crash or power cut between "Pending" and "done"), by
        // looking at the game file's hash. Run it at startup, before anything else touches game files.
        public IReadOnlyList<GameModResult> Recover()
        {
            lock (_gate)
            {
                var results = new List<GameModResult>();
                try
                {
                    Directory.CreateDirectory(_dataDirectory);
                    using var processLock = TryAcquireLock(out var lockError);
                    if (processLock == null)
                        return new[] { Done(GameModOutcome.Failed, string.Empty, lockError) };

                    if (!TryOpenManifest(out var manifest, out var manifestError))
                        return new[] { Done(GameModOutcome.Failed, string.Empty, manifestError) };

                    GameModFileOps.CleanupTempFiles(BackupFolder, "*");

                    var changed = false;
                    foreach (var entry in manifest.Files.Where(f => f.State == GameModFileState.Pending).ToList())
                    {
                        if (!GameModFileOps.TryResolveTarget(_installRoot, entry.RelativePath, out var rel, out var full, out var pathError))
                        {
                            results.Add(Done(GameModOutcome.Failed, entry.RelativePath, "Can't check it: " + pathError));
                            continue;
                        }

                        GameModFileOps.CleanupTempFiles(Path.GetDirectoryName(full)!, Path.GetFileName(full));
                        results.Add(RecoverEntry(entry, rel, full));
                        changed = true;
                    }

                    if (changed)
                        manifest.Save(_dataDirectory);
                }
                catch (Exception ex)
                {
                    _log?.Invoke("GameMods: Recover failed: " + ex);
                    results.Add(Done(GameModOutcome.Failed, string.Empty, "Unexpected error: " + ex.Message));
                }

                return results;
            }
        }

        // Looks at a file without changing anything: what state is it in right now?
        public GameModInspection Inspect(string relativePath)
        {
            lock (_gate)
            {
                try
                {
                    if (!GameModFileOps.TryResolveTarget(_installRoot, relativePath, out var rel, out var full, out var pathError))
                        return new GameModInspection { Status = GameModFileStatus.NotManaged, Error = pathError };

                    if (!TryOpenManifest(out var manifest, out var manifestError))
                        return new GameModInspection { Status = GameModFileStatus.NotManaged, Error = manifestError };

                    var entry = manifest.Find(rel);
                    if (entry == null)
                        return new GameModInspection { Status = GameModFileStatus.NotManaged };

                    var backupPath = BackupPathOf(entry);
                    var current = GameModFileOps.TryHash(full);

                    var status =
                        current == null ? GameModFileStatus.Missing :
                        GameModFileOps.HashEquals(current, entry.AppliedSha256) ? GameModFileStatus.Applied :
                        GameModFileOps.HashEquals(current, entry.OriginalSha256) ? GameModFileStatus.Original :
                        entry.State == GameModFileState.Pending && GameModFileOps.HashEquals(current, entry.PendingSha256)
                            ? GameModFileStatus.Pending
                            : GameModFileStatus.Modified;

                    return new GameModInspection
                    {
                        Status = status,
                        CurrentSha256 = current,
                        BackupPath = backupPath,
                        Entry = entry
                    };
                }
                catch (Exception ex)
                {
                    return new GameModInspection { Status = GameModFileStatus.NotManaged, Error = ex.Message };
                }
            }
        }

        // Every managed file, optionally only those that were shaped by one feature. Used by the
        // match map, which changes many arena packages and needs to find them again for restoring.
        public IReadOnlyList<GameModFileEntry> ManagedEntries(string? feature = null)
        {
            lock (_gate)
            {
                try
                {
                    if (!TryOpenManifest(out var manifest, out _))
                        return Array.Empty<GameModFileEntry>();

                    return manifest.Files
                        .Where(f => feature == null ||
                                    f.Features.Contains(feature, StringComparer.OrdinalIgnoreCase))
                        .ToList();
                }
                catch
                {
                    return Array.Empty<GameModFileEntry>();
                }
            }
        }

        // The saved original of a managed file, or null when there isn't a usable backup name.
        public string? FindBackupPath(string relativePath)
        {
            lock (_gate)
            {
                try
                {
                    if (!TryOpenManifest(out var manifest, out _))
                        return null;

                    var entry = manifest.Find(relativePath.Replace('\\', '/'));
                    return entry == null ? null : BackupPathOf(entry);
                }
                catch
                {
                    return null;
                }
            }
        }

        // ---- Operations, once the path, lock and manifest are ready -----------------------------------

        private GameModResult EnsureBackupCore(GameModManifest manifest, string rel, string full, string? expectedSha256)
        {
            var entry = manifest.Find(rel);

            if (!File.Exists(full))
            {
                return entry == null
                    ? Done(GameModOutcome.Refused, rel, "The game file doesn't exist, so there is nothing to back up.")
                    : Done(GameModOutcome.Conflict, rel, "The game file is missing. Nothing was changed; the saved original is kept.");
            }

            var current = GameModFileOps.Sha256Hex(full);

            if (entry == null)
            {
                if (expectedSha256 != null && !GameModFileOps.HashEquals(current, expectedSha256))
                    return Done(GameModOutcome.Refused, rel,
                        "The game file isn't the expected original, so it wasn't saved as the original.");

                if (!TryCreateBackup(full, current, out var backupName, out var backupError))
                    return Done(GameModOutcome.Failed, rel, backupError);

                var now = DateTime.UtcNow;
                manifest.Files.Add(new GameModFileEntry
                {
                    RelativePath = rel,
                    BackupFileName = backupName,
                    OriginalSha256 = current,
                    State = GameModFileState.Original,
                    FirstBackedUpUtc = now,
                    LastChangedUtc = now
                });
                manifest.Save(_dataDirectory);
                return Done(GameModOutcome.BackedUp, rel, "Original saved.");
            }

            var isOriginal = GameModFileOps.HashEquals(current, entry.OriginalSha256);
            var isApplied = GameModFileOps.HashEquals(current, entry.AppliedSha256);

            if (!isOriginal && !isApplied)
            {
                entry.State = GameModFileState.Conflict;
                entry.LastChangedUtc = DateTime.UtcNow;
                manifest.Save(_dataDirectory);
                return Done(GameModOutcome.Conflict, rel,
                    "The game file is neither the saved original nor the version R_L_L applied " +
                    "(a game update, repair or another tool may have changed it). It was left alone and the saved original is kept.");
            }

            if (!VerifyBackup(entry, out var backupProblem))
            {
                // Only when the game file IS the original can a missing backup be remade from it.
                if (isOriginal && !isApplied)
                {
                    if (!TryCreateBackup(full, current, out var newName, out var recreateError))
                        return Done(GameModOutcome.Failed, rel, recreateError);

                    entry.BackupFileName = newName;
                    Settle(entry, current);
                    entry.LastChangedUtc = DateTime.UtcNow;
                    manifest.Save(_dataDirectory);
                    return Done(GameModOutcome.BackedUp, rel, "The saved original was missing and was made again from the unmodified file.");
                }

                return Done(GameModOutcome.Failed, rel,
                    "The saved original is unusable: " + backupProblem + " The game file was not touched.");
            }

            if (Settle(entry, current))
            {
                entry.LastChangedUtc = DateTime.UtcNow;
                manifest.Save(_dataDirectory);
            }

            return Done(GameModOutcome.AlreadyBackedUp, rel, "The original is already saved.");
        }

        private GameModResult ApplyCore(GameModManifest manifest, string rel, string full, string sourceFile,
            IReadOnlyCollection<string> features, string? gameVersion, string? patcherVersion)
        {
            var interrupted = CheckNotPending(manifest, rel);
            if (interrupted != null)
                return interrupted;

            if (!File.Exists(sourceFile))
                return Done(GameModOutcome.Refused, rel, "The file to apply doesn't exist: " + sourceFile);

            if (string.Equals(Path.GetFullPath(sourceFile), full, GameModFileOps.PathComparison))
                return Done(GameModOutcome.Refused, rel, "The file to apply is the game file itself.");

            var ensured = EnsureBackupCore(manifest, rel, full, null);
            if (!ensured.Succeeded)
                return ensured;

            var entry = manifest.Find(rel)!;
            var sourceHash = GameModFileOps.Sha256Hex(sourceFile);

            if (GameModFileOps.HashEquals(sourceHash, entry.OriginalSha256))
                return Done(GameModOutcome.Refused, rel, "The file to apply is identical to the original. Use Restore instead.");

            var current = GameModFileOps.Sha256Hex(full);

            if (GameModFileOps.HashEquals(current, sourceHash))
            {
                MarkApplied(entry, sourceHash, features, gameVersion, patcherVersion);
                manifest.Save(_dataDirectory);
                return Done(GameModOutcome.AlreadyApplied, rel, "The game file already is that file.");
            }

            // Note the intention first, so a crash during the swap can be settled by Recover().
            entry.State = GameModFileState.Pending;
            entry.PendingSha256 = sourceHash;
            entry.LastChangedUtc = DateTime.UtcNow;
            manifest.Save(_dataDirectory);

            var ok = GameModFileOps.TryWriteVerified(sourceFile, full, sourceHash, out var writeError);
            if (ok)
            {
                MarkApplied(entry, sourceHash, features, gameVersion, patcherVersion);
                manifest.Save(_dataDirectory);
                return Done(GameModOutcome.Applied, rel, "Applied and verified.");
            }

            if (GameModFileOps.HashEquals(GameModFileOps.TryHash(full), current))
            {
                // The game file is exactly as it was: undo the note.
                Settle(entry, current);
                manifest.Save(_dataDirectory);
                return Done(GameModOutcome.Failed, rel, "Couldn't apply it, and the game file was left unchanged: " + writeError);
            }

            // Unexpected state: keep the Pending note; Recover() will look at the file.
            return Done(GameModOutcome.Failed, rel,
                "Applying failed and the game file is in an unexpected state: " + writeError +
                " Run recovery before changing it again.");
        }

        private GameModResult RestoreCore(GameModManifest manifest, string rel, string full)
        {
            var entry = manifest.Find(rel);
            if (entry == null)
                return Done(GameModOutcome.Refused, rel, "R_L_L has no saved original for this file.");

            var interrupted = CheckNotPending(manifest, rel);
            if (interrupted != null)
                return interrupted;

            if (!File.Exists(full))
                return Done(GameModOutcome.Conflict, rel,
                    "The game file is missing. It wasn't recreated; the saved original is kept.");

            var current = GameModFileOps.Sha256Hex(full);

            if (GameModFileOps.HashEquals(current, entry.OriginalSha256))
            {
                if (Settle(entry, current))
                {
                    entry.LastChangedUtc = DateTime.UtcNow;
                    manifest.Save(_dataDirectory);
                }

                return Done(GameModOutcome.AlreadyOriginal, rel, "The game file already is the original.");
            }

            if (!GameModFileOps.HashEquals(current, entry.AppliedSha256))
            {
                entry.State = GameModFileState.Conflict;
                entry.LastChangedUtc = DateTime.UtcNow;
                manifest.Save(_dataDirectory);
                return Done(GameModOutcome.Conflict, rel,
                    "The game file is neither the saved original nor the version R_L_L applied, so it was NOT overwritten. " +
                    "The saved original is kept at " + BackupPathOf(entry) + ".");
            }

            if (!VerifyBackup(entry, out var backupProblem))
                return Done(GameModOutcome.Failed, rel,
                    "The saved original is unusable: " + backupProblem + " The game file was not touched.");

            entry.State = GameModFileState.Pending;
            entry.PendingSha256 = entry.OriginalSha256;
            entry.LastChangedUtc = DateTime.UtcNow;
            manifest.Save(_dataDirectory);

            var ok = GameModFileOps.TryWriteVerified(BackupPathOf(entry)!, full, entry.OriginalSha256, out var writeError);
            if (ok)
            {
                entry.State = GameModFileState.Original;
                entry.AppliedSha256 = null;
                entry.PendingSha256 = null;
                entry.Features = new List<string>();
                entry.LastChangedUtc = DateTime.UtcNow;
                manifest.Save(_dataDirectory);
                return Done(GameModOutcome.Restored, rel, "Original restored and verified.");
            }

            if (GameModFileOps.HashEquals(GameModFileOps.TryHash(full), current))
            {
                Settle(entry, current);
                manifest.Save(_dataDirectory);
                return Done(GameModOutcome.Failed, rel, "Couldn't restore it, and the game file was left unchanged: " + writeError);
            }

            return Done(GameModOutcome.Failed, rel,
                "Restoring failed and the game file is in an unexpected state: " + writeError +
                " Run recovery before changing it again.");
        }

        private GameModResult RebaselineCore(GameModManifest manifest, string rel, string full, string? expectedSha256)
        {
            var entry = manifest.Find(rel);
            if (entry == null)
                return Done(GameModOutcome.Refused, rel, "There is no saved original to replace. Use EnsureBackup.");

            var interrupted = CheckNotPending(manifest, rel);
            if (interrupted != null)
                return interrupted;

            if (!File.Exists(full))
                return Done(GameModOutcome.Refused, rel, "The game file doesn't exist.");

            var current = GameModFileOps.Sha256Hex(full);

            if (GameModFileOps.HashEquals(current, entry.AppliedSha256))
                return Done(GameModOutcome.Refused, rel,
                    "The game file is the version R_L_L modified, not an original. Restore it first.");

            if (GameModFileOps.HashEquals(current, entry.OriginalSha256))
                return Done(GameModOutcome.AlreadyBackedUp, rel, "The game file already is the saved original.");

            if (expectedSha256 != null && !GameModFileOps.HashEquals(current, expectedSha256))
                return Done(GameModOutcome.Refused, rel,
                    "The game file isn't the expected original, so it wasn't saved as the new original.");

            if (!TryCreateBackup(full, current, out var newName, out var backupError))
                return Done(GameModOutcome.Failed, rel, backupError);

            if (!string.IsNullOrEmpty(entry.BackupFileName) && !entry.SupersededBackups.Contains(entry.BackupFileName))
                entry.SupersededBackups.Add(entry.BackupFileName);

            entry.BackupFileName = newName;
            entry.OriginalSha256 = current;
            entry.AppliedSha256 = null;
            entry.PendingSha256 = null;
            entry.State = GameModFileState.Original;
            entry.Features = new List<string>();
            entry.LastChangedUtc = DateTime.UtcNow;
            manifest.Save(_dataDirectory);
            return Done(GameModOutcome.BackedUp, rel, "The current game file is now the saved original. The previous backup was kept.");
        }

        // Decides how an interrupted change ended, from the file's hash alone.
        private GameModResult RecoverEntry(GameModFileEntry entry, string rel, string full)
        {
            var current = GameModFileOps.TryHash(full);
            entry.LastChangedUtc = DateTime.UtcNow;

            if (current != null && GameModFileOps.HashEquals(current, entry.PendingSha256))
            {
                // The swap completed before the interruption.
                if (GameModFileOps.HashEquals(entry.PendingSha256, entry.OriginalSha256))
                {
                    entry.State = GameModFileState.Original;
                    entry.AppliedSha256 = null;
                    entry.Features = new List<string>();
                }
                else
                {
                    entry.State = GameModFileState.Applied;
                    entry.AppliedSha256 = entry.PendingSha256;
                }

                entry.PendingSha256 = null;
                return Done(GameModOutcome.Recovered, rel, "The interrupted change had finished; the file was verified.");
            }

            if (current != null && GameModFileOps.HashEquals(current, entry.OriginalSha256))
            {
                entry.State = GameModFileState.Original;
                entry.AppliedSha256 = null;
                entry.PendingSha256 = null;
                return Done(GameModOutcome.Recovered, rel, "The interrupted change never happened; the file is the original.");
            }

            if (current != null && GameModFileOps.HashEquals(current, entry.AppliedSha256))
            {
                entry.State = GameModFileState.Applied;
                entry.PendingSha256 = null;
                return Done(GameModOutcome.Recovered, rel, "The interrupted change never happened; the file is still R_L_L's version.");
            }

            entry.State = GameModFileState.Conflict;
            entry.PendingSha256 = null;
            return Done(GameModOutcome.Conflict, rel,
                (current == null ? "After an interrupted change the game file is missing or unreadable. "
                                 : "After an interrupted change the game file matches neither the original nor an R_L_L version. ") +
                "It was left alone and the saved original is kept.");
        }

        // ---- Helpers --------------------------------------------------------------------------------

        // The common wrapper: check the path, take the cross-process lock, load the manifest, run the
        // operation, and turn any unexpected exception into a Failed result.
        private GameModResult RunTarget(string relativePath, Func<GameModManifest, string, string, GameModResult> action)
        {
            lock (_gate)
            {
                if (!GameModFileOps.TryResolveTarget(_installRoot, relativePath, out var rel, out var full, out var pathError))
                    return Done(GameModOutcome.Refused, relativePath, pathError);

                try
                {
                    Directory.CreateDirectory(_dataDirectory);
                    using var processLock = TryAcquireLock(out var lockError);
                    if (processLock == null)
                        return Done(GameModOutcome.Failed, rel, lockError);

                    if (!TryOpenManifest(out var manifest, out var manifestError))
                        return Done(GameModOutcome.Failed, rel, manifestError);

                    return action(manifest, rel, full);
                }
                catch (Exception ex)
                {
                    _log?.Invoke($"GameMods: unexpected error on {rel}: {ex}");
                    return Done(GameModOutcome.Failed, rel,
                        "Unexpected error: " + ex.Message + " If the game file was being changed, run recovery.");
                }
            }
        }

        private bool TryOpenManifest(out GameModManifest manifest, out string error) =>
            GameModManifest.TryLoad(_dataDirectory, _installRoot, out manifest, out error);

        // Only one R_L_L at a time may change game files.
        private FileStream? TryAcquireLock(out string error)
        {
            error = string.Empty;
            try
            {
                return new FileStream(Path.Combine(_dataDirectory, LockFileName), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None, 1);
            }
            catch (IOException)
            {
                error = "Another R_L_L window is changing game files right now. Try again in a moment.";
                return null;
            }
        }

        private static GameModResult? CheckNotPending(GameModManifest manifest, string rel) =>
            manifest.Find(rel)?.State == GameModFileState.Pending
                ? new GameModResult(GameModOutcome.Failed, rel,
                    "An earlier change to this file was interrupted. Run recovery first; nothing was changed.")
                : null;

        // Brings the entry in line with a game file that is known to be the original or R_L_L's version
        // (callers only use it after checking that). Also drops a leftover Pending note. Returns true if
        // anything changed.
        private static bool Settle(GameModFileEntry entry, string current)
        {
            if (GameModFileOps.HashEquals(current, entry.OriginalSha256))
            {
                if (entry.State == GameModFileState.Original && entry.AppliedSha256 == null && entry.PendingSha256 == null)
                {
                    if (entry.Features.Count == 0)
                        return false;

                    entry.Features = new List<string>();
                    return true;
                }

                entry.State = GameModFileState.Original;
                entry.AppliedSha256 = null;
                entry.PendingSha256 = null;
                entry.Features = new List<string>();
                return true;
            }

            if (GameModFileOps.HashEquals(current, entry.AppliedSha256))
            {
                if (entry.State == GameModFileState.Applied && entry.PendingSha256 == null)
                    return false;

                entry.State = GameModFileState.Applied;
                entry.PendingSha256 = null;
                return true;
            }

            return false;
        }

        private static void MarkApplied(GameModFileEntry entry, string sourceHash,
            IReadOnlyCollection<string> features, string? gameVersion, string? patcherVersion)
        {
            entry.State = GameModFileState.Applied;
            entry.AppliedSha256 = sourceHash;
            entry.PendingSha256 = null;
            entry.Features = features.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            entry.GameVersion = gameVersion ?? entry.GameVersion;
            entry.PatcherVersion = patcherVersion ?? entry.PatcherVersion;
            entry.LastChangedUtc = DateTime.UtcNow;
        }

        // Copies the game file into the backups folder as "<sha256>_<name>". An existing backup with that
        // name is reused only if it really has that hash; it is never overwritten.
        private bool TryCreateBackup(string gameFile, string sha256, out string backupFileName, out string error)
        {
            error = string.Empty;
            backupFileName = sha256 + "_" + Path.GetFileName(gameFile);
            var backupPath = Path.Combine(BackupFolder, backupFileName);

            Directory.CreateDirectory(BackupFolder);

            if (File.Exists(backupPath))
            {
                if (GameModFileOps.HashEquals(GameModFileOps.TryHash(backupPath), sha256))
                    return true;

                error = "A file with the backup's name already exists but doesn't match, so it was not replaced: " + backupPath;
                return false;
            }

            if (!GameModFileOps.TryWriteVerified(gameFile, backupPath, sha256, out var writeError))
            {
                error = "Couldn't save the backup: " + writeError;
                return false;
            }

            return true;
        }

        private string? BackupPathOf(GameModFileEntry entry) =>
            string.IsNullOrEmpty(entry.BackupFileName) || Path.GetFileName(entry.BackupFileName) != entry.BackupFileName
                ? null
                : Path.Combine(BackupFolder, entry.BackupFileName);

        private bool VerifyBackup(GameModFileEntry entry, out string problem)
        {
            problem = string.Empty;
            var path = BackupPathOf(entry);
            if (path == null)
            {
                problem = "the manifest has no valid backup name for it.";
                return false;
            }

            if (!File.Exists(path))
            {
                problem = "the backup file is missing (" + path + ").";
                return false;
            }

            if (!GameModFileOps.HashEquals(GameModFileOps.TryHash(path), entry.OriginalSha256))
            {
                problem = "the backup file doesn't match its recorded hash (" + path + ").";
                return false;
            }

            return true;
        }

        private GameModResult Done(GameModOutcome outcome, string relativePath, string message)
        {
            var result = new GameModResult(outcome, relativePath, message);
            _log?.Invoke("GameMods: " + result);
            return result;
        }
    }
}
