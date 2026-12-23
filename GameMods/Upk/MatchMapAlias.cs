// RL Launcher - MatchMapAlias.cs
// Copyright (C) 2026 distresss
// Portions derived from RocketSwap (https://github.com/RocketSwapDev/RocketSwap),
// Copyright (C) RocketSwap contributors. Licensed under GPL-3.0.
// Header rebuilding/repacking uses UPK helpers ported from rl_upk_editor.py by
// Crunchy (CrunchyRL) and JFXJ (https://github.com/CrunchyRL/RLUPKTools).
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
using System.Text;

namespace RLLauncher.GameMods
{
    // Everything the alias builder needs to know about the arena the player wants to see.
    internal sealed class MatchMapDonor
    {
        public required string FileName { get; init; }
        public required byte[] FileBytes { get; init; }
        public required UpkOpened Opened { get; init; }
        public required byte[] Plain { get; init; }
        public required UpkPackage Package { get; init; }

        public Dictionary<string, (int ExportIndex, string Name)> BoostActors { get; } =
            new(StringComparer.Ordinal);

        public Dictionary<string, int> AudioBanks { get; } = new(StringComparer.Ordinal);

        public Dictionary<(string Kind, string Archetype), (int ExportIndex, string Name)> Replicated { get; } =
            new();

        public Dictionary<(string Kind, string Archetype), (int ExportIndex, int Chunk, int RelativeOffset)>
            ReplicatedLocations { get; } = new();

        // Bank export table index -> the places in donor chunk data that name that bank.
        public Dictionary<int, List<(int Chunk, int RelativeOffset)>> BankPatches { get; } = new();

        public List<(int Chunk, int RelativeOffset, int NetIndex)> NonReplicatedNetObjects { get; } = new();

        public Dictionary<string, int> TopPackages { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int? SelfPackageExportIndex { get; set; }
        public int? PackageClassIndex { get; set; }
        public long? SelfSerialOffset { get; set; }
        public List<int> EmptySlots { get; } = new();

        public required byte[] ImportBytes { get; init; }
        public required byte[] GapBytes { get; init; }
        public required byte[] Prefix { get; init; }

        public int GenerationNetObjectCount =>
            Opened.Summary.Generations.Count == 0 ? 0 : Opened.Summary.Generations[^1].NetObjectCount;
    }

    // The stock arena package that will be replaced. Its own identity and networking data are kept;
    // only its game data comes from the donor.
    internal sealed class MatchMapTarget
    {
        public required string FileName { get; init; }
        public required byte[] FileBytes { get; init; }
        public required UpkOpened Opened { get; init; }
        public required byte[] Plain { get; init; }
        public required UpkPackage Package { get; init; }

        public Dictionary<string, (int ExportIndex, string Name)> BoostActors { get; } =
            new(StringComparer.Ordinal);

        public Dictionary<string, int> AudioBanks { get; } = new(StringComparer.Ordinal);

        public Dictionary<(string Kind, string Archetype), (int ExportIndex, string Name)> Replicated { get; } =
            new();

        public Dictionary<(string Kind, string Archetype), int> ReplicatedNetIndices { get; } = new();

        public Dictionary<string, (string Name, UpkExport Export)> ForcedPackages { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public byte[] PackageGuid => Opened.Summary.PackageGuid;

        public int GenerationNetObjectCount =>
            Opened.Summary.Generations.Count == 0 ? 0 : Opened.Summary.Generations[^1].NetObjectCount;
    }

    internal static class MatchMapAlias
    {
        private const ulong RfHasStack = 0x0200000000000000;
        private const int NameInstanceVersion = 343;
        private const ulong NewNameFlags = 0x0007001000000000;

        // ---- Analysis ------------------------------------------------------------------------------

        public static MatchMapDonor AnalyzeDonor(string fileName, byte[] fileBytes, UpkKeyring keys)
        {
            var opened = UpkContainer.Open(fileBytes, keys);
            var plain = UpkContainer.Unpack(fileBytes, opened);
            var package = UpkPackage.Parse(plain);
            var summary = opened.Summary;

            if (opened.Chunks.Count == 0)
                throw new UpkFormatException("The chosen arena has no compressed data.");

            var donor = new MatchMapDonor
            {
                FileName = fileName,
                FileBytes = fileBytes,
                Opened = opened,
                Plain = plain,
                Package = package,
                ImportBytes = plain.AsSpan(summary.ImportOffset, summary.ExportOffset - summary.ImportOffset).ToArray(),
                GapBytes = fileBytes.AsSpan(
                    summary.NameOffset + opened.EncryptedRegion.Length,
                    (int)(opened.Chunks[0].CompressedOffset - (long)summary.NameOffset - opened.EncryptedRegion.Length))
                    .ToArray(),
                Prefix = fileBytes.AsSpan(0, summary.NameOffset).ToArray()
            };

            foreach (var pair in FindBoostActors(package))
                donor.BoostActors[pair.Key] = pair.Value;
            if (donor.BoostActors.Count != 34)
                throw new UpkFormatException(
                    "The chosen arena doesn't use the standard 34-pad Soccar layout: " + fileName);

            foreach (var pair in FindAudioBanks(package))
                donor.AudioBanks[pair.Key] = pair.Value;

            foreach (var pair in FindReplicatedActors(package))
                donor.Replicated[pair.Key] = pair.Value;

            var replicatedExports = new HashSet<int>();
            foreach (var pair in donor.Replicated)
            {
                var export = package.Exports[pair.Value.ExportIndex];
                var offset = NetIndexOffset(export, package.ExportClassName(export));
                if (offset == null)
                    continue;
                var location = FindChunkLocation(opened.Chunks, export.SerialOffset + offset.Value);
                if (location == null)
                    continue;
                donor.ReplicatedLocations[pair.Key] =
                    (pair.Value.ExportIndex, location.Value.Chunk, location.Value.RelativeOffset);
                replicatedExports.Add(pair.Value.ExportIndex);
            }

            FindBankPatches(donor);
            var netCount = donor.GenerationNetObjectCount;
            var actorNonReplicated = new List<(int Chunk, int RelativeOffset, int NetIndex)>();
            var otherNonReplicated = new List<(int Chunk, int RelativeOffset, int NetIndex)>();

            for (var i = 0; i < package.Exports.Count; i++)
            {
                if (replicatedExports.Contains(i))
                    continue;
                var export = package.Exports[i];
                if (!IsMapOwnedExport(package, export))
                    continue;

                var raw = package.ObjectData(export);
                var detected = DetectVerifiedNetIndexOffset(package, export, raw, netCount);
                if (detected == null)
                    continue;

                var (offset, netIndex) = detected.Value;
                if (netIndex < 0 || netIndex >= netCount)
                    continue;

                var location = FindChunkLocation(opened.Chunks, export.SerialOffset + offset);
                if (location == null)
                    continue;

                var entry = (location.Value.Chunk, location.Value.RelativeOffset, netIndex);
                if ((export.ObjectFlags & RfHasStack) != 0)
                    actorNonReplicated.Add(entry);
                else
                    otherNonReplicated.Add(entry);
            }

            donor.NonReplicatedNetObjects.AddRange(actorNonReplicated);
            donor.NonReplicatedNetObjects.AddRange(otherNonReplicated);

            foreach (var export in package.Exports)
            {
                if (export.OuterIndex != 0 || package.ExportClassName(export) != "Package")
                    continue;

                var name = package.ResolveName(export.ObjectName);
                donor.TopPackages[name] = export.TableIndex;
                donor.PackageClassIndex ??= export.ClassIndex;
                if (export.SerialSize == 12)
                    donor.SelfSerialOffset ??= export.SerialOffset;
            }

            var stem = Path.GetFileNameWithoutExtension(fileName);
            if (donor.TopPackages.TryGetValue(stem, out var selfIndex))
            {
                donor.SelfPackageExportIndex = selfIndex;
                var self = package.Exports[selfIndex];
                if (self.SerialSize == 12)
                    donor.SelfSerialOffset = self.SerialOffset;
            }

            foreach (var export in package.Exports)
            {
                if (export.SerialSize == 0 && export.ClassIndex == 0 && export.OuterIndex == 0 &&
                    export.SuperIndex == 0 && export.ArchetypeIndex == 0 &&
                    package.ResolveName(export.ObjectName) == "None")
                {
                    donor.EmptySlots.Add(export.TableIndex);
                }
            }

            return donor;
        }

        public static MatchMapTarget AnalyzeTarget(string fileName, byte[] fileBytes, UpkKeyring keys)
        {
            var opened = UpkContainer.Open(fileBytes, keys);
            var plain = UpkContainer.Unpack(fileBytes, opened);
            var package = UpkPackage.Parse(plain);

            var target = new MatchMapTarget
            {
                FileName = fileName,
                FileBytes = fileBytes,
                Opened = opened,
                Plain = plain,
                Package = package
            };

            foreach (var pair in FindBoostActors(package))
                target.BoostActors[pair.Key] = pair.Value;
            foreach (var pair in FindAudioBanks(package))
                target.AudioBanks[pair.Key] = pair.Value;
            foreach (var pair in FindReplicatedActors(package))
                target.Replicated[pair.Key] = pair.Value;

            foreach (var pair in target.Replicated)
            {
                var export = package.Exports[pair.Value.ExportIndex];
                var offset = NetIndexOffset(export, package.ExportClassName(export));
                if (offset == null)
                    continue;
                var absolute = export.SerialOffset + offset.Value;
                if (absolute < 0 || absolute + 4 > plain.Length)
                    continue;
                target.ReplicatedNetIndices[pair.Key] =
                    BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan((int)absolute, 4));
            }

            foreach (var export in package.Exports)
            {
                if (export.OuterIndex != 0 || package.ExportClassName(export) != "Package" ||
                    export.NetObjects.Count == 0)
                    continue;
                var name = package.ResolveName(export.ObjectName);
                target.ForcedPackages[name] = (name, export);
            }

            return target;
        }

        // ---- Alias assembly ------------------------------------------------------------------------

        public static byte[] Build(MatchMapDonor donor, MatchMapTarget target)
        {
            var version = donor.Opened.Summary.FileVersion;
            var names = donor.Package.Names.Select(n => new AliasName(n.Name, n.Flags)).ToList();
            var nameToIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < names.Count; i++)
                nameToIndex[names[i].Text] = i;

            var exports = donor.Package.Exports.Select(AliasExport.From).ToList();

            int EnsureName(string text)
            {
                if (nameToIndex.TryGetValue(text, out var index))
                    return index;
                index = names.Count;
                names.Add(new AliasName(text, NewNameFlags));
                nameToIndex[text] = index;
                return index;
            }

            // 1. Give the donor's boost pads the names used by the server's map.
            foreach (var archetype in target.BoostActors.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                if (!donor.BoostActors.TryGetValue(archetype, out var donorActor))
                    throw new UpkFormatException("The arenas don't use the same boost pads.");

                var wanted = target.BoostActors[archetype].Name;
                var export = exports[donorActor.ExportIndex];
                if (donor.Package.ResolveName(export.ObjectName) == wanted)
                    continue;

                var (baseName, instance) = SplitNameInstance(wanted);
                var nameIndex = EnsureName(baseName);
                var inMemoryInstance = version >= NameInstanceVersion && instance == 0 ? -1 : instance;
                export.ObjectName = new UpkNameRef(nameIndex, inMemoryInstance);
            }

            // 2. Keep every forced-export package the server map asks for, so UE3 doesn't disconnect
            //    with "Required package '<X>' not found".
            var emptyPool = new List<int>(donor.EmptySlots);
            var targetStem = Path.GetFileNameWithoutExtension(target.FileName);

            foreach (var pair in target.ForcedPackages.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var (packageName, sourceExport) = pair.Value;
                var packageIndex = EnsureName(packageName);
                var packageRef = new UpkNameRef(packageIndex,
                    version >= NameInstanceVersion ? -1 : 0);

                if (string.Equals(pair.Key, targetStem, StringComparison.OrdinalIgnoreCase) &&
                    donor.SelfPackageExportIndex != null)
                {
                    OverwritePackage(exports[donor.SelfPackageExportIndex.Value], packageRef, sourceExport);
                }
                else if (donor.TopPackages.TryGetValue(pair.Key, out var donorIndex))
                {
                    OverwritePackage(exports[donorIndex], packageRef, sourceExport);
                }
                else
                {
                    if (emptyPool.Count == 0 || donor.PackageClassIndex == null || donor.SelfSerialOffset == null)
                        throw new UpkFormatException(
                            "There is no free package slot for " + packageName + " in " + target.FileName + ".");

                    var slot = emptyPool[0];
                    emptyPool.RemoveAt(0);
                    exports[slot] = new AliasExport
                    {
                        TableIndex = slot,
                        ClassIndex = donor.PackageClassIndex.Value,
                        SuperIndex = 0,
                        OuterIndex = 0,
                        ObjectName = packageRef,
                        ArchetypeIndex = 0,
                        ObjectFlags = sourceExport.ObjectFlags,
                        SerialSize = 12,
                        SerialOffset = donor.SelfSerialOffset.Value,
                        ExportFlags = sourceExport.ExportFlags,
                        NetObjects = sourceExport.NetObjects.ToList(),
                        PackageGuid = (byte[])sourceExport.PackageGuid.Clone(),
                        PackageFlags = sourceExport.PackageFlags
                    };
                }
            }

            // 3. Serialize the tables and shift every export by the exact number of bytes the tables grew.
            var nameBytes = SerializeNames(names);
            var importBytes = donor.ImportBytes;
            var exportBytes = SerializeExports(exports, version);
            var originalTableLength = donor.Opened.Summary.DependsOffset - donor.Opened.Summary.NameOffset;
            var tableDelta = nameBytes.Length + importBytes.Length + exportBytes.Length - originalTableLength;

            if (tableDelta != 0)
            {
                foreach (var export in exports)
                {
                    if (export.SerialSize > 0)
                        export.SerialOffset += tableDelta;
                }

                exportBytes = SerializeExports(exports, version);
            }

            var newNameOffset = donor.Opened.Summary.NameOffset;
            var newImportOffset = newNameOffset + nameBytes.Length;
            var newExportOffset = newImportOffset + importBytes.Length;
            var newDependsOffset = newExportOffset + exportBytes.Length;
            var newGuidsOffset = donor.Opened.Summary.ImportExportGuidsOffset == 0
                ? 0
                : donor.Opened.Summary.ImportExportGuidsOffset + tableDelta;
            var newThumbnailOffset = donor.Opened.Summary.ThumbnailTableOffset == 0
                ? 0
                : donor.Opened.Summary.ThumbnailTableOffset + tableDelta;

            // 4. Work out the chunk-level int32 edits.
            var patches = new Dictionary<(int Chunk, int RelativeOffset), int>();

            foreach (var bank in donor.AudioBanks)
            {
                if (target.AudioBanks.ContainsKey(bank.Key))
                    continue;
                if (!donor.BankPatches.TryGetValue(bank.Value, out var locations))
                    continue;
                foreach (var (chunk, relativeOffset) in locations)
                    patches[(chunk, relativeOffset)] = 0;
            }

            var claimedNetIndices = new HashSet<int>();
            foreach (var pair in donor.ReplicatedLocations)
            {
                var (_, chunk, relativeOffset) = pair.Value;
                if (target.ReplicatedNetIndices.TryGetValue(pair.Key, out var netIndex))
                {
                    patches[(chunk, relativeOffset)] = netIndex;
                    if (netIndex >= 0)
                        claimedNetIndices.Add(netIndex);
                }
                else
                {
                    patches[(chunk, relativeOffset)] = -1;
                }
            }

            var keptNetIndices = new HashSet<int>(claimedNetIndices);
            var reassign = new List<(int Chunk, int RelativeOffset)>();
            foreach (var (chunk, relativeOffset, netIndex) in donor.NonReplicatedNetObjects)
            {
                if (keptNetIndices.Contains(netIndex) ||
                    (target.GenerationNetObjectCount > 0 && netIndex >= target.GenerationNetObjectCount))
                {
                    reassign.Add((chunk, relativeOffset));
                }
                else
                {
                    keptNetIndices.Add(netIndex);
                }
            }

            if (reassign.Count > 0)
            {
                var free = new List<int>();
                if (target.GenerationNetObjectCount > 0)
                {
                    for (var i = 0; i < target.GenerationNetObjectCount; i++)
                    {
                        if (!keptNetIndices.Contains(i))
                            free.Add(i);
                    }
                }

                var freeIndex = 0;
                foreach (var (chunk, relativeOffset) in reassign)
                {
                    if (freeIndex < free.Count)
                    {
                        patches[(chunk, relativeOffset)] = free[freeIndex++];
                    }
                    else
                    {
                        patches[(chunk, relativeOffset)] = -1;
                    }
                }
            }

            // 5. Build the encrypted header and the chunks. Untouched donor chunk payloads are copied
            //    byte for byte; only chunks that carry an edit are decompressed, patched and compressed.
            var chunkTableLength = 4 + donor.Opened.Chunks.Count * donor.Opened.ChunkEntrySize;
            var newChunkTableOffset = newDependsOffset - newNameOffset;
            var requiredPlainLength = newChunkTableOffset + chunkTableLength;
            var encryptedPlainLength = (requiredPlainLength + 15) & ~15;
            var aesPadding = encryptedPlainLength - requiredPlainLength;
            var newGarbageSize = checked(donor.GapBytes.Length + aesPadding);
            var newTotalHeaderSize = checked(newNameOffset + encryptedPlainLength + donor.GapBytes.Length);
            var lastBlockSize = donor.GapBytes.Length % 16;

            var newChunks = new List<UpkChunk>(donor.Opened.Chunks.Count);
            var payloads = new List<byte[]>(donor.Opened.Chunks.Count);
            long compressedOffset = newTotalHeaderSize;

            for (var i = 0; i < donor.Opened.Chunks.Count; i++)
            {
                var chunk = donor.Opened.Chunks[i];
                var chunkPatches = patches
                    .Where(p => p.Key.Chunk == i)
                    .OrderBy(p => p.Key.RelativeOffset)
                    .Select(p => (p.Key.RelativeOffset, p.Value))
                    .ToList();

                byte[] payload;
                if (chunkPatches.Count == 0)
                {
                    payload = donor.FileBytes.AsSpan((int)chunk.CompressedOffset, chunk.CompressedSize).ToArray();
                }
                else
                {
                    var data = donor.Plain.AsSpan((int)chunk.UncompressedOffset, chunk.UncompressedSize).ToArray();
                    foreach (var (relativeOffset, value) in chunkPatches)
                    {
                        if (relativeOffset < 0 || relativeOffset + 4 > data.Length)
                            throw new UpkFormatException("An edit falls outside the donor's chunk data.");
                        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(relativeOffset, 4), value);
                    }

                    payload = UpkContainer.CompressPayload(data);
                }

                payloads.Add(payload);
                newChunks.Add(new UpkChunk(
                    chunk.UncompressedOffset + tableDelta,
                    chunk.UncompressedSize,
                    compressedOffset,
                    payload.Length));
                compressedOffset += payload.Length;
            }

            var headerPlain = new byte[encryptedPlainLength];
            nameBytes.CopyTo(headerPlain, 0);
            importBytes.CopyTo(headerPlain, newImportOffset - newNameOffset);
            exportBytes.CopyTo(headerPlain, newExportOffset - newNameOffset);
            var chunkTable = UpkContainer.SerializeChunkTable(newChunks, donor.Opened.ChunkEntrySize);
            chunkTable.CopyTo(headerPlain, newChunkTableOffset);
            var encryptedHeader = UpkContainer.AesEcb(target.Opened.Key, headerPlain, encrypt: true);

            var prefix = (byte[])donor.Prefix.Clone();
            var summary = donor.Opened.Summary;
            PatchI32(prefix, summary.TotalHeaderSizeAt, newTotalHeaderSize);
            PatchI32(prefix, summary.NameCountAt, names.Count);
            PatchI32(prefix, summary.ExportCountAt, exports.Count);
            PatchI32(prefix, summary.ExportOffsetAt, newExportOffset);
            PatchI32(prefix, summary.ImportOffsetAt, newImportOffset);
            PatchI32(prefix, summary.DependsOffsetAt, newDependsOffset);
            PatchI32(prefix, summary.ImportExportGuidsOffsetAt, newGuidsOffset);
            PatchI32(prefix, summary.ThumbnailTableOffsetAt, newThumbnailOffset);
            PatchI32(prefix, summary.GarbageSizeAt, newGarbageSize);
            PatchI32(prefix, summary.CompressedChunksOffsetAt, newChunkTableOffset);
            PatchI32(prefix, summary.LastBlockSizeAt, lastBlockSize);

            // Stock packages keep these three loader invariants. Refuse to build one that breaks them.
            if (newTotalHeaderSize != newChunks[0].CompressedOffset ||
                newTotalHeaderSize - newGarbageSize - newNameOffset != requiredPlainLength ||
                lastBlockSize != donor.GapBytes.Length % 16)
                throw new UpkFormatException("The rebuilt arena header doesn't match the stock layout.");

            // Only the newest generation carries the live counts; older ones are history.
            if (summary.GenerationCount > 0)
            {
                var last = summary.GenerationEntriesAt + (summary.GenerationCount - 1) * 12;
                PatchI32(prefix, last, exports.Count);
                PatchI32(prefix, last + 4, names.Count);
            }

            if (summary.GenerationCount > 0 && target.GenerationNetObjectCount > 0)
            {
                for (var i = 0; i < summary.GenerationCount; i++)
                    PatchI32(prefix, summary.GenerationEntriesAt + i * 12 + 8, target.GenerationNetObjectCount);
            }

            target.PackageGuid.CopyTo(prefix, summary.PackageGuidAt);

            var total = (long)prefix.Length + encryptedHeader.Length + donor.GapBytes.Length +
                        payloads.Sum(p => (long)p.Length);
            if (total > int.MaxValue)
                throw new UpkFormatException("The rebuilt arena is too large to handle in memory.");

            var output = new byte[total];
            var position = 0;
            prefix.CopyTo(output, position);
            position += prefix.Length;
            encryptedHeader.CopyTo(output, position);
            position += encryptedHeader.Length;
            donor.GapBytes.CopyTo(output, position);
            position += donor.GapBytes.Length;
            foreach (var payload in payloads)
            {
                payload.CopyTo(output, position);
                position += payload.Length;
            }

            return output;
        }

        // ---- Small pieces --------------------------------------------------------------------------

        private sealed class AliasName
        {
            public AliasName(string text, ulong flags)
            {
                Text = text;
                Flags = flags;
            }

            public string Text { get; }
            public ulong Flags { get; }
        }

        private sealed class AliasExport
        {
            public int TableIndex;
            public int ClassIndex;
            public int SuperIndex;
            public int OuterIndex;
            public UpkNameRef ObjectName;
            public int ArchetypeIndex;
            public ulong ObjectFlags;
            public int SerialSize;
            public long SerialOffset;
            public int ExportFlags;
            public List<int> NetObjects = new();
            public byte[] PackageGuid = new byte[16];
            public int PackageFlags;

            public static AliasExport From(UpkExport export) => new()
            {
                TableIndex = export.TableIndex,
                ClassIndex = export.ClassIndex,
                SuperIndex = export.SuperIndex,
                OuterIndex = export.OuterIndex,
                ObjectName = export.ObjectName,
                ArchetypeIndex = export.ArchetypeIndex,
                ObjectFlags = export.ObjectFlags,
                SerialSize = export.SerialSize,
                SerialOffset = export.SerialOffset,
                ExportFlags = export.ExportFlags,
                NetObjects = export.NetObjects.ToList(),
                PackageGuid = (byte[])export.PackageGuid.Clone(),
                PackageFlags = export.PackageFlags
            };
        }

        private static void OverwritePackage(AliasExport destination, UpkNameRef name, UpkExport source)
        {
            destination.ObjectName = name;
            destination.ExportFlags = source.ExportFlags;
            destination.NetObjects = source.NetObjects.ToList();
            destination.PackageGuid = (byte[])source.PackageGuid.Clone();
            destination.PackageFlags = source.PackageFlags;
        }

        private static byte[] SerializeNames(IReadOnlyList<AliasName> names)
        {
            using var output = new MemoryStream();
            foreach (var name in names)
            {
                WriteFString(output, name.Text);
                WriteU64(output, name.Flags);
            }

            return output.ToArray();
        }

        private static byte[] SerializeExports(IReadOnlyList<AliasExport> exports, int fileVersion)
        {
            using var output = new MemoryStream();
            foreach (var export in exports)
            {
                WriteI32(output, export.ClassIndex);
                WriteI32(output, export.SuperIndex);
                WriteI32(output, export.OuterIndex);
                WriteName(output, export.ObjectName, fileVersion);
                WriteI32(output, export.ArchetypeIndex);
                WriteU64(output, export.ObjectFlags);
                WriteI32(output, export.SerialSize);
                WriteI64(output, export.SerialOffset);
                WriteI32(output, export.ExportFlags);
                WriteI32(output, export.NetObjects.Count);
                foreach (var value in export.NetObjects)
                    WriteI32(output, value);
                output.Write(export.PackageGuid);
                WriteI32(output, export.PackageFlags);
            }

            return output.ToArray();
        }

        private static void WriteFString(Stream output, string text)
        {
            if (text.Length == 0)
            {
                WriteI32(output, 0);
                return;
            }

            if (text.All(c => c < 0x80))
            {
                var bytes = Encoding.ASCII.GetBytes(text);
                WriteI32(output, bytes.Length + 1);
                output.Write(bytes);
                output.WriteByte(0);
                return;
            }

            var unicode = Encoding.Unicode.GetBytes(text);
            WriteI32(output, -(text.Length + 1));
            output.Write(unicode);
            output.WriteByte(0);
            output.WriteByte(0);
        }

        private static void WriteName(Stream output, UpkNameRef name, int fileVersion)
        {
            WriteI32(output, name.Index);
            WriteI32(output, fileVersion >= NameInstanceVersion ? name.Instance + 1 : name.Instance);
        }

        private static void WriteI32(Stream output, int value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
            output.Write(buffer);
        }

        private static void WriteI64(Stream output, long value)
        {
            Span<byte> buffer = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
            output.Write(buffer);
        }

        private static void WriteU64(Stream output, ulong value)
        {
            Span<byte> buffer = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
            output.Write(buffer);
        }

        private static void PatchI32(byte[] data, int at, int value) =>
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at, 4), value);

        private static (string BaseName, int Instance) SplitNameInstance(string text)
        {
            var underscore = text.LastIndexOf('_');
            if (underscore > 0 && underscore + 1 < text.Length)
            {
                var suffix = text[(underscore + 1)..];
                if (suffix.All(char.IsAsciiDigit) && int.TryParse(suffix, out var instance))
                    return (text[..underscore], instance);
            }

            return (text, 0);
        }

        internal static Dictionary<string, (int ExportIndex, string Name)> FindBoostActors(UpkPackage package)
        {
            var actors = new Dictionary<string, (int ExportIndex, string Name)>(StringComparer.Ordinal);
            foreach (var export in package.Exports)
            {
                var path = package.ExportPath(export);
                var className = package.ExportClassName(export);
                if (!className.EndsWith("VehiclePickup_Boost_TA", StringComparison.Ordinal) ||
                    !path.StartsWith("TheWorld.PersistentLevel.", StringComparison.Ordinal))
                    continue;

                if (export.ArchetypeIndex == 0)
                    throw new UpkFormatException("A boost pad has no archetype.");

                var archetype = package.ObjectPath(export.ArchetypeIndex);
                var name = path[(path.LastIndexOf('.') + 1)..];
                actors[archetype] = (export.TableIndex, name);
            }

            return actors;
        }

        private static Dictionary<string, int> FindAudioBanks(UpkPackage package)
        {
            var banks = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var export in package.Exports)
            {
                if (package.ExportClassName(export) != "AkBank")
                    continue;
                var path = package.ExportPath(export);
                var dot = path.IndexOf('.');
                banks[dot < 0 ? path : path[..dot]] = export.TableIndex;
            }

            return banks;
        }

        private static Dictionary<(string Kind, string Archetype), (int ExportIndex, string Name)>
            FindReplicatedActors(UpkPackage package)
        {
            var actors = new Dictionary<(string Kind, string Archetype), (int ExportIndex, string Name)>();
            foreach (var export in package.Exports)
            {
                var path = package.ExportPath(export);
                if (!path.StartsWith("TheWorld.PersistentLevel.", StringComparison.Ordinal))
                    continue;

                var className = package.ExportClassName(export);
                var name = path[(path.LastIndexOf('.') + 1)..];
                var archetype = package.ObjectPath(export.ArchetypeIndex);

                switch (className)
                {
                    case "VehiclePickup_Boost_TA":
                        actors[("boost", archetype)] = (export.TableIndex, name);
                        break;
                    case "GoalVolume_TA":
                        actors[("goal", archetype)] = (export.TableIndex, name);
                        break;
                    case "Goal_TA":
                        actors[("goal_obj", archetype)] = (export.TableIndex, name);
                        break;
                    case "GoalCrossbarVolume_TA":
                        actors[("crossbar", archetype)] = (export.TableIndex, name);
                        break;
                    case "GoalCrossbarVolumeManager_TA":
                        actors[("crossbar_mgr", archetype)] = (export.TableIndex, name);
                        break;
                    case "Pylon_Soccar_TA":
                        actors[("pylon", archetype)] = (export.TableIndex, name);
                        break;
                    case "PlayerStart_TA":
                        actors[("spawn", archetype)] = (export.TableIndex, name);
                        break;
                    case "MapInfo_TA":
                        actors[("mapinfo", "MapInfo_TA")] = (export.TableIndex, name);
                        break;
                    case "WorldInfo":
                        actors[("worldinfo", "WorldInfo")] = (export.TableIndex, name);
                        break;
                }
            }

            return actors;
        }

        private static int? NetIndexOffset(UpkExport export, string className)
        {
            if (export.SerialSize < 4)
                return null;
            if ((export.ObjectFlags & RfHasStack) != 0)
                return export.SerialSize >= 26 ? 22 : null;
            if (className == "Goal_TA")
                return export.SerialSize >= 8 ? 4 : null;
            return 0;
        }

        private static (int Offset, int NetIndex)? DetectVerifiedNetIndexOffset(
            UpkPackage package, UpkExport export, ReadOnlySpan<byte> raw, int maxNetIndex)
        {
            if (raw.Length < 12 || package.ExportClassName(export) == "Package")
                return null;

            int[] candidates;
            if ((export.ObjectFlags & RfHasStack) != 0)
            {
                candidates = new[] { 22 };
            }
            else
            {
                var list = new List<int>(3);
                var toc = BinaryPrimitives.ReadInt32LittleEndian(raw[..4]);
                if (toc == 0 && raw.Length >= 16)
                {
                    list.Add(4);
                }
                else if (toc != 0 && raw.Length >= 24)
                {
                    var typeNameIndex = BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(4, 4));
                    if (typeNameIndex >= 0 && typeNameIndex < package.Names.Count)
                        list.Add(12);
                }

                list.Add(0);
                candidates = list.ToArray();
            }

            foreach (var offset in candidates)
            {
                if (offset + 12 > raw.Length)
                    continue;

                var netIndex = BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(offset, 4));
                if (netIndex != -1 && (netIndex < 0 || netIndex >= maxNetIndex))
                    continue;

                if (!package.TryParsePropertyStream(export, offset + 4, out _, out _))
                    continue;

                return (offset, netIndex);
            }

            return null;
        }

        private static (int Chunk, int RelativeOffset)? FindChunkLocation(
            IReadOnlyList<UpkChunk> chunks, long absoluteOffset)
        {
            for (var i = 0; i < chunks.Count; i++)
            {
                var chunk = chunks[i];
                if (chunk.UncompressedOffset <= absoluteOffset &&
                    absoluteOffset < chunk.UncompressedOffset + chunk.UncompressedSize)
                    return (i, (int)(absoluteOffset - chunk.UncompressedOffset));
            }

            return null;
        }

        private static bool IsMapOwnedExport(UpkPackage package, UpkExport export)
        {
            if (package.ExportClassName(export) == "Package")
                return false;

            var current = export;
            var seen = new HashSet<int>();
            while (current.OuterIndex > 0)
            {
                if (!seen.Add(current.OuterIndex))
                    return false;
                if (current.OuterIndex - 1 >= package.Exports.Count)
                    return false;
                current = package.Exports[current.OuterIndex - 1];
            }

            if (current.OuterIndex == 0 && package.ExportClassName(current) == "Package")
                return false;
            return true;
        }

        private static void FindBankPatches(MatchMapDonor donor)
        {
            var requiredBankName = donor.Package.NameIndex("RequiredBank");
            if (requiredBankName == null || donor.AudioBanks.Count == 0)
                return;

            var bankByReference = donor.AudioBanks.Values.ToDictionary(index => index + 1, index => index);
            var needle = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(needle, requiredBankName.Value);

            foreach (var export in donor.Package.Exports)
            {
                var raw = donor.Package.ObjectData(export);
                if (raw.IndexOf(needle) < 0)
                    continue;

                foreach (var property in donor.Package.ReadProperties(export))
                {
                    if (property.Name != "RequiredBank" || property.Type != "ObjectProperty")
                        continue;

                    if (property.ValueOffset + 4 <= raw.Length)
                    {
                        var value = BinaryPrimitives.ReadInt32LittleEndian(
                            raw.Slice(property.ValueOffset, 4));
                        if (bankByReference.TryGetValue(value, out var bankIndex))
                        {
                            var location = FindChunkLocation(donor.Opened.Chunks,
                                export.SerialOffset + property.ValueOffset);
                            if (location != null)
                            {
                                if (!donor.BankPatches.TryGetValue(bankIndex, out var list))
                                {
                                    list = new List<(int, int)>();
                                    donor.BankPatches[bankIndex] = list;
                                }

                                list.Add((location.Value.Chunk, location.Value.RelativeOffset));
                            }
                        }
                    }

                    break;
                }
            }
        }
    }
}
