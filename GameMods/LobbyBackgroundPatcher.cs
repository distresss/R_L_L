// RL Launcher - LobbyBackgroundPatcher.cs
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

using System.Buffers.Binary;
using System.IO;

namespace RLLauncher.GameMods
{
    // One lobby background the menu can show. The id is saved in settings.json; the signature is the
    // streaming level the game uses for it (for example bg_eurostadium_dusk).
    internal sealed record LobbyBackgroundChoice(string Id, string Label, string Signature);

    internal static class LobbyBackgrounds
    {
        // The stock menu already wires these backgrounds to a numbered slot. Slots 1-20 would need
        // the cloning logic, and Drift Woods (Night) has an empty link in one of the two
        // menu switches, so they are deliberately left out.
        public static readonly IReadOnlyList<LobbyBackgroundChoice> Supported = new[]
        {
            new LobbyBackgroundChoice("MMBG_EuroDusk", "Mannfield (Dusk)", "bg_eurostadium_dusk"),
            new LobbyBackgroundChoice("MMBG_AquaGrass", "AquaDome (Salty Shallows)", "bg_underwater_grs"),
            new LobbyBackgroundChoice("MMBG_BeachNightGrass", "Salty Shores (Salty Fest)", "bg_beachnight_grs"),
            new LobbyBackgroundChoice("MMBG_Woods", "Drift Woods (Day)", "bg_woods_day_p"),
            new LobbyBackgroundChoice("MMBG_TokyoArcade", "Neo Tokyo (Arcade)", "bg_neotokyo_arcade"),
            new LobbyBackgroundChoice("MMBG_FutureUtopia", "Futura Garden (Day)", "bg_uf_day_p"),
            new LobbyBackgroundChoice("MMBG_Anniversary", "DFH Stadium (10th Anniversary)", "bg_stadium_10a_p"),
            new LobbyBackgroundChoice("MMBG_Mall", "The Block (Mall)", "bg_mall_day_p"),
            new LobbyBackgroundChoice("MMBG_Paris", "Estadio Vida (Dusk)", "bg_paname_dusk"),
            new LobbyBackgroundChoice("MMBG_FuturaNight", "Futura Garden (Night)", "bg_uf_night_p")
        };

        public static LobbyBackgroundChoice Default => Supported[0];

        public static LobbyBackgroundChoice? Find(string? id) =>
            Supported.FirstOrDefault(choice => string.Equals(choice.Id, id, StringComparison.Ordinal));
    }

    // Points the default menu slot at one of the backgrounds the stock menu already wires up. The two
    // menu switches each keep their own links, so slot 0 in both is changed to the same numbered slot.
    // The edit is an int32 in place, so the package keeps its loader layout.
    internal sealed class LobbyBackgroundPatcher
    {
        public const string PackagePath = "TAGame/CookedPCConsole/MENU_Main_p.upk";
        public const string Feature = "lobby-background";
        public const string PatcherVersion = "lobby-1";

        // SHA-256 of the stock MENU_Main_p.upk this patch was checked against.
        public static readonly IReadOnlySet<string> KnownStockSha256 = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "685663aca35d41941d4dda6cde7939b9b1eee8b8ab6e9d19ceb36933bebc45c4",
            "10545a484683bd2a3036c9978496e75c9608570ad89b33fa34fb103d0e25aeab",
            "b1f7cad680d91238dfee079709d5e99c00db89ba721d05d4fba83ec6b2c1fc46"
        };

        private readonly GameModBackup _backup;
        private readonly string _installRoot;
        private readonly string _dataDirectory;
        private readonly UpkKeyring _keys;
        private readonly IReadOnlySet<string> _knownStock;
        private readonly Action<string>? _log;

        public LobbyBackgroundPatcher(string installRoot, string dataDirectory, UpkKeyring keys,
            IReadOnlySet<string>? knownStock = null, Action<string>? log = null)
        {
            _installRoot = installRoot;
            _dataDirectory = dataDirectory;
            _keys = keys;
            _knownStock = knownStock ?? KnownStockSha256;
            _log = log;
            _backup = new GameModBackup(installRoot, dataDirectory, log);
        }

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

        public GameModResult Apply(string backgroundId)
        {
            var choice = LobbyBackgrounds.Find(backgroundId);
            if (choice == null)
                return new GameModResult(GameModOutcome.Refused, PackagePath,
                    "That lobby background isn't available. Nothing was changed.");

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
                            "). The lobby background only patches game builds R_L_L knows, so nothing was changed.");

                    var rebased = _backup.Rebaseline(PackagePath, currentHash);
                    if (!rebased.Succeeded)
                        return rebased;

                    inspection = _backup.Inspect(PackagePath);
                    if (inspection.Error != null)
                        return new GameModResult(GameModOutcome.Failed, rel, inspection.Error);
                }

                // 1. The stock bytes the patch is built from.
                byte[] baseline;
                if (inspection.Entry == null)
                {
                    if (!File.Exists(full))
                        return new GameModResult(GameModOutcome.Refused, rel, "MENU_Main_p.upk was not found in the game folder.");

                    baseline = File.ReadAllBytes(full);
                    var hash = Sha256(baseline);
                    if (!IsStock(hash))
                        return new GameModResult(GameModOutcome.Refused, rel,
                            "This game version isn't recognised (the file's SHA-256 is " + hash + "). The lobby " +
                            "background only patches game builds R_L_L knows, so nothing was changed.");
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
                        return new GameModResult(GameModOutcome.Failed, rel,
                            "The saved original doesn't match its recorded hash. Nothing was changed.");
                }

                // 2. Build and check the patched package without touching the game folder.
                var patched = BuildPatched(baseline, choice);

                // 3. Let the backup layer back up, swap in and verify.
                var workFolder = Path.Combine(_dataDirectory, "work");
                Directory.CreateDirectory(workFolder);
                var workFile = Path.Combine(workFolder, "MENU_Main_p.upk.patched");
                File.WriteAllBytes(workFile, patched);
                try
                {
                    var result = _backup.Apply(PackagePath, workFile, new[] { Feature }, null, PatcherVersion);
                    if (!result.Succeeded)
                        return result;

                    // 4. Open what is in the game folder now; roll back if it doesn't hold up.
                    var problem = VerifyInstalled(full, choice);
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
                _log?.Invoke("Lobby background: " + ex);
                return new GameModResult(GameModOutcome.Failed, PackagePath, ex.Message + " Nothing was changed.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException)
            {
                _log?.Invoke("Lobby background: " + ex);
                return new GameModResult(GameModOutcome.Failed, PackagePath, "Couldn't complete: " + ex.Message);
            }
        }

        internal byte[] BuildPatched(byte[] baseline, LobbyBackgroundChoice choice)
        {
            var opened = UpkContainer.Open(baseline, _keys);
            var plain = UpkContainer.Unpack(baseline, opened);
            var package = UpkPackage.Parse(plain);

            var switches = FindSwitches(package);
            var slot = FindBackgroundSlot(package, switches, choice);
            var edited = (byte[])plain.Clone();

            PatchSlotZero(package, edited, switches.SetInt, slot);
            PatchSlotZero(package, edited, switches.Streaming, slot);

            var repacked = UpkContainer.RepackSameLayout(baseline, edited, _keys);
            var problem = UpkContainer.VerifyLayoutPreserved(baseline, repacked, _keys)
                ?? UpkContainer.VerifyRepack(repacked, edited, _keys, exact: true)
                ?? VerifyBytes(repacked, choice);
            if (problem != null)
                throw new UpkFormatException("The patched package failed its check: " + problem);

            return repacked;
        }

        private void PatchSlotZero(UpkPackage package, byte[] edited, UpkExport switchExport, int slot)
        {
            var slots = ReadSlots(package, switchExport);
            if (slot < 0 || slot >= slots.Count)
                throw new UpkFormatException("The menu background slot isn't in the switch.");

            var zero = FirstLinkedOp(package, switchExport, slots[0])
                ?? throw new UpkFormatException("The default menu slot has no link to change.");
            var target = FirstLinkedOp(package, switchExport, slots[slot])
                ?? throw new UpkFormatException("The chosen menu background has no link.");

            var at = checked((int)switchExport.SerialOffset + zero.Property.ValueOffset);
            if (at < 0 || at + 4 > edited.Length)
                throw new UpkFormatException("The menu switch link is outside the package.");

            BinaryPrimitives.WriteInt32LittleEndian(edited.AsSpan(at, 4), target.Value);
        }

        private string? VerifyInstalled(string fullPath, LobbyBackgroundChoice choice)
        {
            try
            {
                return VerifyBytes(File.ReadAllBytes(fullPath), choice);
            }
            catch (IOException ex)
            {
                return ex.Message;
            }
        }

        private string? VerifyBytes(byte[] file, LobbyBackgroundChoice choice)
        {
            try
            {
                var package = UpkPackage.Parse(UpkContainer.Unpack(file, _keys));
                var switches = FindSwitches(package);
                var slot = FindBackgroundSlot(package, switches, choice);

                foreach (var switchExport in new[] { switches.SetInt, switches.Streaming })
                {
                    var slots = ReadSlots(package, switchExport);
                    var zero = FirstLinkedOp(package, switchExport, slots[0]);
                    var target = FirstLinkedOp(package, switchExport, slots[slot]);
                    if (zero == null || target == null || zero.Value.Value != target.Value.Value)
                        return "the default menu slot wasn't pointed at the chosen background";
                }

                return null;
            }
            catch (UpkFormatException ex)
            {
                return ex.Message;
            }
        }

        private sealed record SwitchPair(UpkExport SetInt, UpkExport Streaming);

        private static SwitchPair FindSwitches(UpkPackage package)
        {
            var switches = package.Exports
                .Where(export => package.ExportClassName(export) == "SeqAct_MainMenuSwitch_TA")
                .ToList();
            if (switches.Count != 2)
                throw new UpkFormatException("The menu switches weren't found in MENU_Main_p.upk.");

            UpkExport? setInt = null;
            UpkExport? streaming = null;
            foreach (var export in switches)
            {
                var slots = ReadSlots(package, export);
                var first = slots.Count > 0 ? FirstLinkedOp(package, export, slots[0]) : null;
                var target = first == null ? null : TargetExport(package, first.Value.Value);
                var className = target == null ? string.Empty : package.ExportClassName(target);

                if (className == "SeqAct_SetInt")
                    setInt = export;
                else if (className == "SeqAct_MultiLevelStreaming")
                    streaming = export;
            }

            if (setInt == null || streaming == null)
                throw new UpkFormatException("The menu switches don't have the expected layout.");

            return new SwitchPair(setInt, streaming);
        }

        // Finds the first numbered slot that already streams the chosen background in BOTH switches.
        private static int FindBackgroundSlot(UpkPackage package, SwitchPair switches, LobbyBackgroundChoice choice)
        {
            var streamSlots = ReadSlots(package, switches.Streaming);
            var setIntSlots = ReadSlots(package, switches.SetInt);
            var count = Math.Min(streamSlots.Count, setIntSlots.Count);

            for (var slot = 1; slot < count; slot++)
            {
                var streamLink = FirstLinkedOp(package, switches.Streaming, streamSlots[slot]);
                var streamTarget = streamLink == null ? null : TargetExport(package, streamLink.Value.Value);
                if (streamTarget == null || package.ExportClassName(streamTarget) != "SeqAct_MultiLevelStreaming")
                    continue;
                if (!LevelsContain(package, streamTarget, choice.Signature))
                    continue;

                var setLink = FirstLinkedOp(package, switches.SetInt, setIntSlots[slot]);
                var setTarget = setLink == null ? null : TargetExport(package, setLink.Value.Value);
                if (setTarget == null || package.ExportClassName(setTarget) != "SeqAct_SetInt")
                    continue;

                // Follow the SetInt node's own output to its streaming level.
                var innerSlots = ReadSlots(package, setTarget);
                var innerLink = innerSlots.Count > 0 ? FirstLinkedOp(package, setTarget, innerSlots[0]) : null;
                var innerTarget = innerLink == null ? null : TargetExport(package, innerLink.Value.Value);
                if (innerTarget == null || !LevelsContain(package, innerTarget, choice.Signature))
                    continue;

                return slot;
            }

            throw new UpkFormatException(
                $"The menu doesn't have a safe link for {choice.Label}. Nothing was changed.");
        }

        private sealed record SwitchSlot(int Start, int End, UpkProperty? Links);

        // The generic reader picks whichever stream parses "best", and a switch's OutputLinks payload is
        // itself full of small property streams. For switches the right stream is the one that ends at
        // the end of the export and holds OutputLinks, so look for exactly that.
        private static IReadOnlyList<UpkProperty> ReadTopLevelProperties(UpkPackage package, UpkExport export,
            string requiredArray)
        {
            var raw = package.ObjectData(export);
            for (var start = 0; start + 24 <= raw.Length; start++)
            {
                var props = package.ReadNestedProperties(export, start, out var end);
                if (props.Count == 0 || end != raw.Length)
                    continue;
                if (props.Any(p => p.ArrayIndex == 0 && p.Name == requiredArray && p.Type == "ArrayProperty"))
                    return props;
            }

            throw new UpkFormatException($"The object's {requiredArray} property wasn't found.");
        }

        private static List<SwitchSlot> ReadSlots(UpkPackage package, UpkExport switchExport)
        {
            var outputs = ReadTopLevelProperties(package, switchExport, "OutputLinks")
                .FirstOrDefault(p => p.ArrayIndex == 0 && p.Name == "OutputLinks" && p.Type == "ArrayProperty");
            if (outputs == null)
                throw new UpkFormatException("The menu switch has no output links.");

            var slots = new List<SwitchSlot>();
            var at = outputs.ValueOffset + 4;
            var end = outputs.ValueOffset + outputs.Size;
            while (at < end)
            {
                var props = package.ReadNestedProperties(switchExport, at, out var next);
                if (props.Count == 0 || next <= at)
                    throw new UpkFormatException("The menu switch output links are damaged.");

                var links = props.FirstOrDefault(p =>
                    p.ArrayIndex == 0 && p.Name == "Links" && p.Type == "ArrayProperty");
                slots.Add(new SwitchSlot(at, next, links));
                at = next;
            }

            if (at != end)
                throw new UpkFormatException("The menu switch output links have an unexpected size.");

            return slots;
        }

        private static (int Value, UpkProperty Property)? FirstLinkedOp(UpkPackage package, UpkExport owner,
            SwitchSlot slot)
        {
            if (slot.Links == null)
                return null;

            var at = slot.Links.ValueOffset + 4;
            if (at >= slot.Links.ValueOffset + slot.Links.Size)
                return null;

            var props = package.ReadNestedProperties(owner, at, out _);
            var linkedOp = props.FirstOrDefault(p =>
                p.ArrayIndex == 0 && p.Name == "LinkedOp" && p.Type == "ObjectProperty");
            if (linkedOp == null)
                return null;

            var raw = package.ObjectData(owner);
            if (linkedOp.ValueOffset < 0 || linkedOp.ValueOffset + 4 > raw.Length)
                return null;

            return (BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(linkedOp.ValueOffset, 4)), linkedOp);
        }

        private static UpkExport? TargetExport(UpkPackage package, int reference) =>
            reference > 0 && reference <= package.Exports.Count ? package.Exports[reference - 1] : null;

        private static bool LevelsContain(UpkPackage package, UpkExport streamingExport, string signature)
        {
            var levels = ReadTopLevelProperties(package, streamingExport, "Levels")
                .FirstOrDefault(p => p.ArrayIndex == 0 && p.Name == "Levels" && p.Type == "ArrayProperty");
            if (levels == null)
                return false;

            var raw = package.ObjectData(streamingExport);
            if (levels.ValueOffset < 0 || levels.ValueOffset + 4 > raw.Length)
                return false;

            var count = BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(levels.ValueOffset, 4));
            if (count < 0 || levels.Size < 4)
                return false;

            var at = levels.ValueOffset + 4;
            var end = levels.ValueOffset + levels.Size;
            for (var i = 0; i < count && at < end; i++)
            {
                var props = package.ReadNestedProperties(streamingExport, at, out var next);
                if (props.Count == 0 || next <= at)
                    return false;

                var levelName = props.FirstOrDefault(p =>
                    p.ArrayIndex == 0 && p.Name == "LevelName" && p.Type == "NameProperty");
                if (levelName != null && levelName.ValueOffset >= 0 && levelName.ValueOffset + 8 <= raw.Length)
                {
                    var index = BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(levelName.ValueOffset, 4));
                    var instance = BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(levelName.ValueOffset + 4, 4)) - 1;
                    if (package.ResolveName(new UpkNameRef(index, instance)) == signature)
                        return true;
                }

                at = next;
            }

            return false;
        }

        private static string Sha256(byte[] data) =>
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();
    }
}
