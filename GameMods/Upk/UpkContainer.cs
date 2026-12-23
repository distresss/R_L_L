// RL Launcher - UpkContainer.cs
// Copyright (C) 2026 distresss
// UPK container parsing, encryption/decryption, chunk handling and unpacking/repacking
// ported from rl_upk_editor.py by Crunchy (CrunchyRL) and JFXJ
// (https://github.com/CrunchyRL/RLUPKTools).
// Portions also derived from RocketSwap (https://github.com/RocketSwapDev/RocketSwap),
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
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace RLLauncher.GameMods
{
    internal sealed class UpkFormatException : Exception
    {
        public UpkFormatException(string message) : base(message) { }
        public UpkFormatException(string message, Exception inner) : base(message, inner) { }
    }

    // One compressed block range of a package: where its plain bytes sit, and where its zlib data sits.
    internal readonly record struct UpkChunk(long UncompressedOffset, int UncompressedSize, long CompressedOffset, int CompressedSize);

    // One entry of the package's "generations" table, which records how many exports, names and
    // network objects the cooked package has.
    internal readonly record struct UpkGeneration(int ExportCount, int NameCount, int NetObjectCount);

    // The start of a package: the file summary plus the three "compression metadata" numbers that follow
    // it. The "...At" fields are where each value sits in the file, so they can be patched in place.
    internal sealed class UpkSummary
    {
        public int FileVersion { get; private set; }
        public int LicenseeVersion { get; private set; }
        public int TotalHeaderSize { get; private set; }
        public string FolderName { get; private set; } = string.Empty;
        public uint PackageFlags { get; private set; }
        public int NameCount { get; private set; }
        public int NameOffset { get; private set; }
        public int ExportCount { get; private set; }
        public int ExportOffset { get; private set; }
        public int ImportCount { get; private set; }
        public int ImportOffset { get; private set; }
        public int DependsOffset { get; private set; }
        public int ImportExportGuidsOffset { get; private set; }
        public int ThumbnailTableOffset { get; private set; }
        public uint EngineVersion { get; private set; }
        public uint CookerVersion { get; private set; }
        public uint CompressionFlags { get; private set; }
        public int GenerationCount { get; private set; }
        public IReadOnlyList<UpkGeneration> Generations { get; private set; } = Array.Empty<UpkGeneration>();

        // The package's own GUID, and where it sits in the file prefix.
        public byte[] PackageGuid { get; private set; } = new byte[16];
        public int PackageGuidAt { get; private set; }

        // Compression metadata (right after the summary).
        public int GarbageSize { get; private set; }
        public int CompressedChunksOffset { get; private set; }
        public int LastBlockSize { get; private set; }

        public int TotalHeaderSizeAt { get; private set; }
        public int PackageFlagsAt { get; private set; }
        public int NameCountAt { get; private set; }
        public int NameOffsetAt { get; private set; }
        public int ExportCountAt { get; private set; }
        public int ExportOffsetAt { get; private set; }
        public int ImportCountAt { get; private set; }
        public int ImportOffsetAt { get; private set; }
        public int DependsOffsetAt { get; private set; }
        public int ImportExportGuidsOffsetAt { get; private set; }
        public int ThumbnailTableOffsetAt { get; private set; }
        public int GenerationEntriesAt { get; private set; }
        public int CompressionFlagsAt { get; private set; }
        public int MetaAt { get; private set; }

        public int GarbageSizeAt => MetaAt;
        public int CompressedChunksOffsetAt => MetaAt + 4;
        public int LastBlockSizeAt => MetaAt + 8;

        public static UpkSummary Parse(byte[] data)
        {
            var r = new HeaderReader(data);
            var s = new UpkSummary();

            if (r.ReadU32() != UpkContainer.PackageTag)
                throw new UpkFormatException("This isn't an Unreal Engine package (wrong file tag).");

            s.FileVersion = r.ReadU16();
            s.LicenseeVersion = r.ReadU16();
            s.TotalHeaderSizeAt = r.Position;
            s.TotalHeaderSize = r.ReadI32();
            s.FolderName = r.ReadFString();
            s.PackageFlagsAt = r.Position;
            s.PackageFlags = r.ReadU32();
            s.NameCountAt = r.Position;
            s.NameCount = r.ReadI32();
            s.NameOffsetAt = r.Position;
            s.NameOffset = r.ReadI32();
            s.ExportCountAt = r.Position;
            s.ExportCount = r.ReadI32();
            s.ExportOffsetAt = r.Position;
            s.ExportOffset = r.ReadI32();
            s.ImportCountAt = r.Position;
            s.ImportCount = r.ReadI32();
            s.ImportOffsetAt = r.Position;
            s.ImportOffset = r.ReadI32();
            s.DependsOffsetAt = r.Position;
            s.DependsOffset = r.ReadI32();
            s.ImportExportGuidsOffsetAt = r.Position;
            s.ImportExportGuidsOffset = r.ReadI32();
            r.ReadI32(); // import guids count
            r.ReadI32(); // export guids count
            s.ThumbnailTableOffsetAt = r.Position;
            s.ThumbnailTableOffset = r.ReadI32();
            s.PackageGuidAt = r.Position;
            s.PackageGuid = r.ReadBytes(16);

            s.GenerationCount = r.ReadCount();
            s.GenerationEntriesAt = r.Position;
            var generations = new UpkGeneration[s.GenerationCount];
            for (var i = 0; i < generations.Length; i++)
                generations[i] = new UpkGeneration(r.ReadI32(), r.ReadI32(), r.ReadI32());
            s.Generations = generations;

            s.EngineVersion = r.ReadU32();
            s.CookerVersion = r.ReadU32();
            s.CompressionFlagsAt = r.Position;
            s.CompressionFlags = r.ReadU32();

            var chunkCount32 = r.ReadCount();
            r.Skip((long)chunkCount32 * 16); // the 32-bit chunk list; Rocket League keeps the real table encrypted
            r.ReadI32();

            var stringCount = r.ReadCount();
            for (var i = 0; i < stringCount; i++)
                r.ReadFString();

            var allocationCount = r.ReadCount();
            for (var i = 0; i < allocationCount; i++)
            {
                for (var j = 0; j < 5; j++)
                    r.ReadI32();

                var entries = r.ReadCount();
                r.Skip((long)entries * 4);
            }

            s.MetaAt = r.Position;
            s.GarbageSize = r.ReadI32();
            s.CompressedChunksOffset = r.ReadI32();
            s.LastBlockSize = r.ReadI32();
            return s;
        }

        // True when two summaries put every patchable field at the same place in the file.
        public bool SameLayoutAs(UpkSummary other) =>
            TotalHeaderSizeAt == other.TotalHeaderSizeAt && PackageFlagsAt == other.PackageFlagsAt &&
            NameCountAt == other.NameCountAt && NameOffsetAt == other.NameOffsetAt &&
            ExportCountAt == other.ExportCountAt && ExportOffsetAt == other.ExportOffsetAt &&
            ImportCountAt == other.ImportCountAt && ImportOffsetAt == other.ImportOffsetAt &&
            DependsOffsetAt == other.DependsOffsetAt && ImportExportGuidsOffsetAt == other.ImportExportGuidsOffsetAt &&
            ThumbnailTableOffsetAt == other.ThumbnailTableOffsetAt && GenerationCount == other.GenerationCount &&
            GenerationEntriesAt == other.GenerationEntriesAt && CompressionFlagsAt == other.CompressionFlagsAt &&
            MetaAt == other.MetaAt;

        private sealed class HeaderReader
        {
            private const int MaxCount = 10_000_000;
            private const int MaxStringLength = 100_000;
            private readonly byte[] _data;

            public HeaderReader(byte[] data) => _data = data;

            public int Position { get; private set; }

            private void Need(long count)
            {
                if (count < 0 || Position + count > _data.Length)
                    throw new UpkFormatException("The package ends before its header does (truncated or damaged file).");
            }

            public void Skip(long count)
            {
                Need(count);
                Position += (int)count;
            }

            public uint ReadU32()
            {
                Need(4);
                var value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(Position, 4));
                Position += 4;
                return value;
            }

            public int ReadI32()
            {
                Need(4);
                var value = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(Position, 4));
                Position += 4;
                return value;
            }

            public int ReadU16()
            {
                Need(2);
                var value = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(Position, 2));
                Position += 2;
                return value;
            }

            public byte[] ReadBytes(int count)
            {
                Need(count);
                var value = _data.AsSpan(Position, count).ToArray();
                Position += count;
                return value;
            }

            public int ReadCount()
            {
                var count = ReadI32();
                if (count < 0 || count > MaxCount)
                    throw new UpkFormatException("The package header holds an unreasonable item count.");

                return count;
            }

            public string ReadFString()
            {
                var length = ReadI32();
                if (length == 0)
                    return string.Empty;

                if (length < 0)
                {
                    var chars = -(long)length;
                    if (chars > MaxStringLength)
                        throw new UpkFormatException("The package header holds an unreasonable string length.");

                    Need(chars * 2);
                    var text = Encoding.Unicode.GetString(_data, Position, (int)(chars - 1) * 2);
                    Position += (int)chars * 2;
                    return text;
                }

                if (length > MaxStringLength)
                    throw new UpkFormatException("The package header holds an unreasonable string length.");

                Need(length);
                var ansi = Encoding.Latin1.GetString(_data, Position, length - 1);
                Position += length;
                return ansi;
            }
        }
    }

    // A package that has been opened: header read, key found, header decrypted, chunk table read.
    internal sealed class UpkOpened
    {
        public UpkSummary Summary { get; init; } = null!;
        public byte[] EncryptedRegion { get; init; } = Array.Empty<byte>();
        public byte[] DecryptedRegion { get; init; } = Array.Empty<byte>();
        public int KeyIndex { get; init; }
        public IReadOnlyList<UpkChunk> Chunks { get; init; } = Array.Empty<UpkChunk>();
        public int ChunkEntrySize { get; init; }

        internal byte[] Key { get; init; } = Array.Empty<byte>();
    }

    // Reads and writes Rocket League's package container: an AES-ECB encrypted header region that ends
    // with the table of zlib-compressed chunks, followed by those chunks. "Unpack" turns a package into
    // plain, editable bytes; "Repack" turns edited plain bytes back into a game-ready package.
    internal static class UpkContainer
    {
        public const uint PackageTag = 0x9E2A83C1;

        private const uint CompressZlib = 0x01;
        private const uint PackageCooked = 0x08;
        private const int ChunkEntrySize = 24;                 // int64, int32, int64, int32
        private const int PaddedChunkEntrySize = ChunkEntrySize + 12;
        private const int PaddedTrailerSize = 12;
        private const int MaxChunks = 1_000_000;
        private const int BlockSize = 0x20000;

        // ---- Opening and unpacking ------------------------------------------------------------------

        public static UpkOpened Open(byte[] file, UpkKeyring keys)
        {
            var summary = UpkSummary.Parse(file);
            if ((summary.CompressionFlags & CompressZlib) == 0)
                throw new UpkFormatException("This package isn't zlib-compressed, which isn't supported.");

            var encryptedSize = (long)summary.TotalHeaderSize - summary.GarbageSize - summary.NameOffset;
            if (encryptedSize < 0)
                throw new UpkFormatException("The package header sizes don't add up (damaged or already-edited header).");

            encryptedSize = (encryptedSize + 15) & ~15L;
            if (summary.NameOffset < 0 || summary.NameOffset + encryptedSize > file.Length || encryptedSize > int.MaxValue)
                throw new UpkFormatException("The package is truncated: its encrypted header isn't all there.");

            var region = file.AsSpan(summary.NameOffset, (int)encryptedSize).ToArray();

            var keyIndex = -1;
            for (var i = 0; i < keys.Keys.Count; i++)
            {
                if (VerifyKey(summary, keys.Keys[i], region))
                {
                    keyIndex = i;
                    break;
                }
            }

            if (keyIndex < 0)
                throw new UpkFormatException("None of the keys in the keys file opens this package.");

            var key = keys.Keys[keyIndex];
            var decrypted = AesEcb(key, region, encrypt: false);
            var chunks = ParseChunks(decrypted, summary.CompressedChunksOffset, file.Length,
                summary.DependsOffset, out var entrySize);

            return new UpkOpened
            {
                Summary = summary,
                EncryptedRegion = region,
                DecryptedRegion = decrypted,
                KeyIndex = keyIndex,
                Chunks = chunks,
                ChunkEntrySize = entrySize,
                Key = key
            };
        }

        // Decrypts the header and inflates every chunk into one plain package, with the "cooked" flag
        // cleared and compression switched off, exactly as the editing tools expect.
        public static byte[] Unpack(byte[] file, UpkKeyring keys) => Unpack(file, Open(file, keys));

        public static byte[] Unpack(byte[] file, UpkOpened opened)
        {
            var summary = opened.Summary;
            var last = opened.Chunks[^1];
            var finalSize = last.UncompressedOffset + last.UncompressedSize;
            if (finalSize > int.MaxValue)
                throw new UpkFormatException("The package is too large to handle in memory.");

            var output = new byte[finalSize];
            var written = (int)Math.Min(finalSize, (long)summary.NameOffset + opened.DecryptedRegion.Length);
            file.AsSpan(0, Math.Min(summary.NameOffset, written)).CopyTo(output);
            if (written > summary.NameOffset)
                opened.DecryptedRegion.AsSpan(0, written - summary.NameOffset).CopyTo(output.AsSpan(summary.NameOffset));

            foreach (var chunk in opened.Chunks)
            {
                var payload = file.AsSpan((int)chunk.CompressedOffset, chunk.CompressedSize);
                var inflated = DecompressPayload(payload, chunk.UncompressedSize);
                inflated.CopyTo(output.AsSpan((int)chunk.UncompressedOffset));
            }

            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(summary.PackageFlagsAt, 4), summary.PackageFlags & ~PackageCooked);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(summary.CompressionFlagsAt, 4), 0);
            return output;
        }

        // ---- Repacking ------------------------------------------------------------------------------

        // Builds a new game-ready package from edited plain bytes, reusing the original's key, chunk
        // layout and padding. The header may have grown or shrunk (the edited summary says by how much).
        public static byte[] Repack(byte[] originalFile, byte[] modifiedPlain, UpkKeyring keys)
        {
            var opened = Open(originalFile, keys);
            var original = opened.Summary;
            var modified = UpkSummary.Parse(modifiedPlain);

            if (!original.SameLayoutAs(modified))
                throw new UpkFormatException("The edited package has a different header layout than the original.");

            var originalChunks = opened.Chunks;
            var entrySize = opened.ChunkEntrySize;

            var newTableOffset = modified.DependsOffset - modified.NameOffset;
            if (newTableOffset < 0)
                throw new UpkFormatException("The edited package has an invalid header (depends table before names).");

            if (modified.NameOffset != original.NameOffset)
                throw new UpkFormatException("The edited package moved its name table, which the original layout can't keep.");

            var chunkShift = (long)modified.DependsOffset - originalChunks[0].UncompressedOffset;

            var tableLength = 4 + originalChunks.Count * entrySize;
            var requiredPlainLength = checked((long)newTableOffset + tableLength);
            var headerLength = (requiredPlainLength + 15) & ~15L;
            if (headerLength > int.MaxValue)
                throw new UpkFormatException("The package header is too large.");

            var headerPlain = new byte[headerLength];
            opened.DecryptedRegion.AsSpan(0, (int)Math.Min(opened.DecryptedRegion.Length, headerLength)).CopyTo(headerPlain);

            // The physical gap between the encrypted header and the first chunk is what matters to the
            // loader; garbage_size also counts the AES padding of the encrypted header.
            var gapStart = (long)original.NameOffset + opened.EncryptedRegion.Length;
            var gapEnd = originalChunks[0].CompressedOffset;
            if (gapEnd > originalFile.Length || gapEnd < gapStart)
                throw new UpkFormatException("The original package's chunk layout is inconsistent.");
            var gapLength = checked((int)(gapEnd - gapStart));
            var gap = originalFile.AsSpan((int)gapStart, gapLength).ToArray();
            var newGarbageSize = checked(gapLength + (int)headerLength - (int)requiredPlainLength);
            var newTotalHeaderSize = checked(modified.NameOffset + (int)headerLength + gapLength);

            var rebuilt = new List<UpkChunk>(originalChunks.Count);
            var payloads = new List<byte[]>(originalChunks.Count);
            long compressedOffset = newTotalHeaderSize;
            for (var i = 0; i < originalChunks.Count; i++)
            {
                var start = originalChunks[i].UncompressedOffset + chunkShift;
                long end;
                if (i + 1 < originalChunks.Count)
                {
                    end = originalChunks[i + 1].UncompressedOffset + chunkShift;
                    if (end > modifiedPlain.Length)
                        throw new UpkFormatException("The edited package changed size too early for the original chunk layout.");
                }
                else
                {
                    end = modifiedPlain.Length;
                }

                if (start < 0 || start > modifiedPlain.Length || end < start)
                    throw new UpkFormatException("The rebuilt chunk bounds are invalid.");

                var payload = CompressPayload(modifiedPlain.AsSpan((int)start, (int)(end - start)));
                payloads.Add(payload);
                rebuilt.Add(new UpkChunk(start, (int)(end - start), compressedOffset, payload.Length));
                compressedOffset += payload.Length;
            }

            if (newTableOffset > headerPlain.Length)
                throw new UpkFormatException("The edited header doesn't fit the encrypted header.");

            if (newTableOffset > 0)
            {
                if (original.NameOffset + newTableOffset > modifiedPlain.Length)
                    throw new UpkFormatException("The edited package is shorter than its own header.");

                modifiedPlain.AsSpan(original.NameOffset, newTableOffset).CopyTo(headerPlain);
            }

            var table = SerializeChunkTable(rebuilt, entrySize);
            if (newTableOffset + table.Length > headerPlain.Length)
                throw new UpkFormatException("The rebuilt chunk table doesn't fit the encrypted header.");

            table.CopyTo(headerPlain.AsSpan(newTableOffset));
            var encryptedHeader = AesEcb(opened.Key, headerPlain, encrypt: true);

            var prefix = originalFile.AsSpan(0, original.NameOffset).ToArray();
            PatchI32(prefix, original.TotalHeaderSizeAt, newTotalHeaderSize);
            PatchI32(prefix, original.NameCountAt, modified.NameCount);
            PatchI32(prefix, original.NameOffsetAt, modified.NameOffset);
            PatchI32(prefix, original.ExportCountAt, modified.ExportCount);
            PatchI32(prefix, original.ExportOffsetAt, modified.ExportOffset);
            PatchI32(prefix, original.ImportCountAt, modified.ImportCount);
            PatchI32(prefix, original.ImportOffsetAt, modified.ImportOffset);
            PatchI32(prefix, original.DependsOffsetAt, modified.DependsOffset);
            PatchI32(prefix, original.ImportExportGuidsOffsetAt, modified.ImportExportGuidsOffset);
            PatchI32(prefix, original.ThumbnailTableOffsetAt, modified.ThumbnailTableOffset);
            if (modified.GenerationCount > 0)
            {
                var lastGeneration = original.GenerationEntriesAt + (original.GenerationCount - 1) * 12;
                if (lastGeneration + 8 <= prefix.Length)
                {
                    PatchI32(prefix, lastGeneration, modified.ExportCount);
                    PatchI32(prefix, lastGeneration + 4, modified.NameCount);
                }
            }

            PatchI32(prefix, original.GarbageSizeAt, newGarbageSize);
            PatchI32(prefix, original.CompressedChunksOffsetAt, newTableOffset);
            PatchI32(prefix, original.LastBlockSizeAt, gapLength % 16);

            var total = (long)prefix.Length + encryptedHeader.Length + gap.Length + payloads.Sum(p => (long)p.Length);
            if (total > int.MaxValue)
                throw new UpkFormatException("The rebuilt package is too large to handle in memory.");

            var output = new byte[total];
            var position = 0;
            prefix.CopyTo(output, position); position += prefix.Length;
            encryptedHeader.CopyTo(output, position); position += encryptedHeader.Length;
            gap.CopyTo(output, position); position += gap.Length;
            foreach (var payload in payloads)
            {
                payload.CopyTo(output, position);
                position += payload.Length;
            }

            return output;
        }

        // For edits that only change what the exports CONTAIN (same tables, same sizes, same chunk
        // boundaries), as every UI-movie patch does. The rebuilt file keeps the original's layout exactly:
        // the same prefix (including fields only the game reads, such as the "last block size"), the same
        // header size, the same encrypted header bytes except the chunk table, the same gap, and the first
        // chunk at the same place. This enforces the same rule ("the package changed its loader
        // layout") and copies the original prefix back for the same reason; the general Repack, which
        // recalculates those fields, is only for edits that really change the header.
        public static byte[] RepackSameLayout(byte[] originalFile, byte[] modifiedPlain, UpkKeyring keys)
        {
            var opened = Open(originalFile, keys);
            var original = opened.Summary;
            var modified = UpkSummary.Parse(modifiedPlain);
            if (!original.SameLayoutAs(modified) || modified.NameCount != original.NameCount ||
                modified.NameOffset != original.NameOffset || modified.ImportCount != original.ImportCount ||
                modified.ImportOffset != original.ImportOffset || modified.ExportCount != original.ExportCount ||
                modified.ExportOffset != original.ExportOffset || modified.DependsOffset != original.DependsOffset ||
                modified.ImportExportGuidsOffset != original.ImportExportGuidsOffset ||
                modified.ThumbnailTableOffset != original.ThumbnailTableOffset)
                throw new UpkFormatException("The edit changes the package's header layout, so the original layout can't be kept.");

            var chunks = opened.Chunks;
            var plainLength = chunks[^1].UncompressedOffset + chunks[^1].UncompressedSize;
            if (modifiedPlain.Length != plainLength)
                throw new UpkFormatException("The edit changes the package's size, so the original layout can't be kept.");

            var tableBytes = original.DependsOffset - original.NameOffset;
            if (tableBytes < 0 || tableBytes > opened.DecryptedRegion.Length ||
                !modifiedPlain.AsSpan(original.NameOffset, tableBytes).SequenceEqual(opened.DecryptedRegion.AsSpan(0, tableBytes)))
                throw new UpkFormatException("The edit changes the name, import or export tables, so the original layout can't be kept.");

            var firstOffset = chunks[0].CompressedOffset;
            var regionLength = opened.EncryptedRegion.Length;
            if (firstOffset > originalFile.Length || (long)original.NameOffset + regionLength > firstOffset)
                throw new UpkFormatException("The original package's header layout can't be kept.");

            var rebuilt = new List<UpkChunk>(chunks.Count);
            var payloads = new List<byte[]>(chunks.Count);
            var position = firstOffset;
            foreach (var chunk in chunks)
            {
                var payload = CompressPayload(modifiedPlain.AsSpan((int)chunk.UncompressedOffset, chunk.UncompressedSize));
                payloads.Add(payload);
                rebuilt.Add(new UpkChunk(chunk.UncompressedOffset, chunk.UncompressedSize, position, payload.Length));
                position += payload.Length;
            }

            var table = SerializeChunkTable(rebuilt, opened.ChunkEntrySize);
            var region = (byte[])opened.DecryptedRegion.Clone();
            if (original.CompressedChunksOffset < 0 || original.CompressedChunksOffset + table.Length > region.Length)
                throw new UpkFormatException("The chunk table doesn't fit the encrypted header.");
            table.CopyTo(region, original.CompressedChunksOffset);
            var encrypted = AesEcb(opened.Key, region, encrypt: true);
            if (position > int.MaxValue)
                throw new UpkFormatException("The rebuilt package is too large to handle in memory.");

            var output = new byte[position];
            originalFile.AsSpan(0, (int)firstOffset).CopyTo(output);
            encrypted.CopyTo(output, original.NameOffset);
            var at = (int)firstOffset;
            foreach (var payload in payloads)
            {
                payload.CopyTo(output, at);
                at += payload.Length;
            }

            return output;
        }

        // For edits that change what exports contain AND add data at the very end of the plain package
        // (a grown export is copied to the end and its export table entry is pointed at the copy). The
        // general Repack above recalculates header fields the game reads itself (total header size,
        // chunk table position, last block size) and the game refuses packages built that way. This
        // method keeps everything the game cares about exactly as the original has it:
        //   - the whole file prefix, byte for byte (only "last block size" follows the new last chunk),
        //   - the size and position of the encrypted header and the gap after it,
        //   - the number of chunks and every chunk's plain range, except that the LAST chunk grows.
        // Only the export table entries (inside the encrypted header), the chunk table and the chunk
        // data change.
        public static byte[] RepackGrowLast(byte[] originalFile, byte[] modifiedPlain, UpkKeyring keys)
        {
            var opened = Open(originalFile, keys);
            var original = opened.Summary;
            var modified = UpkSummary.Parse(modifiedPlain);
            if (!original.SameLayoutAs(modified) || modified.NameCount != original.NameCount ||
                modified.NameOffset != original.NameOffset || modified.ImportCount != original.ImportCount ||
                modified.ImportOffset != original.ImportOffset || modified.ExportCount != original.ExportCount ||
                modified.ExportOffset != original.ExportOffset || modified.DependsOffset != original.DependsOffset ||
                modified.ImportExportGuidsOffset != original.ImportExportGuidsOffset ||
                modified.ThumbnailTableOffset != original.ThumbnailTableOffset)
                throw new UpkFormatException("The edit changes the package's header layout, so the original layout can't be kept.");

            var chunks = opened.Chunks;
            var last = chunks[^1];
            var oldPlainLength = last.UncompressedOffset + last.UncompressedSize;
            if (modifiedPlain.Length < oldPlainLength)
                throw new UpkFormatException("The edit made the package smaller, which isn't supported.");
            if (modifiedPlain.Length - last.UncompressedOffset > int.MaxValue)
                throw new UpkFormatException("The grown last chunk is too large.");

            // Names, imports and exports sit at the start of the encrypted header; the chunk table
            // comes after them. Only that first part is taken from the edited package.
            var tableBytes = original.DependsOffset - original.NameOffset;
            if (tableBytes < 0 || tableBytes > opened.DecryptedRegion.Length ||
                tableBytes > original.CompressedChunksOffset ||
                original.NameOffset + tableBytes > modifiedPlain.Length)
                throw new UpkFormatException("The package's header tables don't fit the encrypted header.");

            var firstOffset = chunks[0].CompressedOffset;
            var regionLength = opened.EncryptedRegion.Length;
            if (firstOffset > originalFile.Length || (long)original.NameOffset + regionLength > firstOffset)
                throw new UpkFormatException("The original package's header layout can't be kept.");
            var physicalGap = firstOffset - (long)original.NameOffset - regionLength;

            var rebuilt = new List<UpkChunk>(chunks.Count);
            var payloads = new List<byte[]>(chunks.Count);
            var position = firstOffset;
            for (var i = 0; i < chunks.Count; i++)
            {
                var chunk = chunks[i];
                var size = i == chunks.Count - 1
                    ? (int)(modifiedPlain.Length - chunk.UncompressedOffset)
                    : chunk.UncompressedSize;
                var payload = CompressPayload(modifiedPlain.AsSpan((int)chunk.UncompressedOffset, size));
                payloads.Add(payload);
                rebuilt.Add(new UpkChunk(chunk.UncompressedOffset, size, position, payload.Length));
                position += payload.Length;
            }

            var table = SerializeChunkTable(rebuilt, opened.ChunkEntrySize);
            var region = (byte[])opened.DecryptedRegion.Clone();
            if (original.CompressedChunksOffset < 0 || original.CompressedChunksOffset + table.Length > region.Length)
                throw new UpkFormatException("The chunk table doesn't fit the encrypted header.");

            modifiedPlain.AsSpan(original.NameOffset, tableBytes).CopyTo(region);
            table.CopyTo(region, original.CompressedChunksOffset);
            var encrypted = AesEcb(opened.Key, region, encrypt: true);
            if (position > int.MaxValue)
                throw new UpkFormatException("The rebuilt package is too large to handle in memory.");

            var output = new byte[position];
            originalFile.AsSpan(0, (int)firstOffset).CopyTo(output);
            encrypted.CopyTo(output, original.NameOffset);

            // "Last block size" is only touched when it clearly follows the last chunk (or its last
            // 128 KB block) in the original; any other value is left exactly as it was. Stock Season 25
            // packages instead store the physical gap mod 16 there, which must stay untouched.
            var oldLast = last.UncompressedSize;
            var newLast = rebuilt[^1].UncompressedSize;
            int? lastBlock = null;
            if (original.LastBlockSize == (int)(physicalGap % 16))
                lastBlock = null;
            else if (original.LastBlockSize == oldLast)
                lastBlock = newLast;
            else if (original.LastBlockSize == (oldLast % BlockSize == 0 ? BlockSize : oldLast % BlockSize))
                lastBlock = newLast % BlockSize == 0 ? BlockSize : newLast % BlockSize;
            if (lastBlock.HasValue)
                PatchI32(output, original.LastBlockSizeAt, lastBlock.Value);

            var at = (int)firstOffset;
            foreach (var payload in payloads)
            {
                payload.CopyTo(output, at);
                at += payload.Length;
            }

            return output;
        }

        // Checks what RepackGrowLast promises: the file prefix (except "last block size"), the encrypted
        // header's size, the gap after it, the chunk count and every chunk's plain range except the last
        // one's end are as in the original, and the decrypted header differs only in the export table and
        // the chunk table. Returns null when that holds, otherwise what differs.
        public static string? VerifyGrowLayout(byte[] originalFile, byte[] rebuiltFile, UpkKeyring keys)
        {
            UpkOpened a, b;
            try
            {
                a = Open(originalFile, keys);
                b = Open(rebuiltFile, keys);
            }
            catch (UpkFormatException ex)
            {
                return "A package doesn't open: " + ex.Message;
            }

            var nameOffset = a.Summary.NameOffset;
            for (var i = 0; i < nameOffset; i++)
            {
                var inLastBlock = i >= a.Summary.LastBlockSizeAt && i < a.Summary.LastBlockSizeAt + 4;
                if (!inLastBlock && originalFile[i] != rebuiltFile[i])
                    return $"The file prefix changed at offset {i}.";
            }

            if (a.Summary.TotalHeaderSize != b.Summary.TotalHeaderSize)
                return "The total header size changed.";
            if (a.Summary.CompressedChunksOffset != b.Summary.CompressedChunksOffset)
                return "The chunk table moved.";
            if (a.EncryptedRegion.Length != b.EncryptedRegion.Length)
                return "The encrypted header changed size.";
            if (a.Chunks.Count != b.Chunks.Count || a.ChunkEntrySize != b.ChunkEntrySize)
                return "The chunk table's shape changed.";
            for (var i = 0; i < a.Chunks.Count; i++)
            {
                if (a.Chunks[i].UncompressedOffset != b.Chunks[i].UncompressedOffset)
                    return $"Chunk {i} starts somewhere else.";
                if (i < a.Chunks.Count - 1 && a.Chunks[i].UncompressedSize != b.Chunks[i].UncompressedSize)
                    return $"Chunk {i} covers a different plain range.";
            }

            if (b.Chunks[^1].UncompressedSize < a.Chunks[^1].UncompressedSize)
                return "The last chunk got smaller.";

            var firstOffset = a.Chunks[0].CompressedOffset;
            if (b.Chunks[0].CompressedOffset != firstOffset)
                return $"The first chunk moved from {firstOffset} to {b.Chunks[0].CompressedOffset}.";

            var tablesEnd = a.Summary.DependsOffset - nameOffset;
            var tableStart = a.Summary.CompressedChunksOffset;
            var tableEnd = tableStart + 4 + a.Chunks.Count * a.ChunkEntrySize;
            for (var i = 0; i < a.DecryptedRegion.Length; i++)
            {
                var allowed = i < tablesEnd || (i >= tableStart && i < tableEnd);
                if (!allowed && a.DecryptedRegion[i] != b.DecryptedRegion[i])
                    return $"The decrypted header changed outside the export and chunk tables (at {i}).";
            }

            var gapStart = nameOffset + a.EncryptedRegion.Length;
            if (firstOffset < gapStart)
                return "The original layout overlaps the first chunk.";
            if (!originalFile.AsSpan(gapStart, (int)(firstOffset - gapStart)).SequenceEqual(rebuiltFile.AsSpan(gapStart, (int)(firstOffset - gapStart))))
                return "The bytes between the encrypted header and the first chunk changed.";
            return null;
        }

        // Checks the invariant RepackSameLayout promises: everything about the file's structure matches the
        // original except the chunk table and the compressed data. Returns null when it does, otherwise what
        // differs.
        public static string? VerifyLayoutPreserved(byte[] originalFile, byte[] rebuiltFile, UpkKeyring keys)
        {
            UpkOpened a, b;
            try
            {
                a = Open(originalFile, keys);
                b = Open(rebuiltFile, keys);
            }
            catch (UpkFormatException ex)
            {
                return "A package doesn't open: " + ex.Message;
            }

            var nameOffset = a.Summary.NameOffset;
            if (b.Summary.NameOffset != nameOffset)
                return "The name offset changed.";
            var prefix = originalFile.AsSpan(0, nameOffset).CommonPrefixLength(rebuiltFile.AsSpan(0, nameOffset));
            if (prefix != nameOffset)
                return $"The header prefix changed at offset {prefix}.";
            if (a.Chunks.Count != b.Chunks.Count || a.ChunkEntrySize != b.ChunkEntrySize)
                return "The chunk table's shape changed.";
            for (var i = 0; i < a.Chunks.Count; i++)
            {
                if (a.Chunks[i].UncompressedOffset != b.Chunks[i].UncompressedOffset ||
                    a.Chunks[i].UncompressedSize != b.Chunks[i].UncompressedSize)
                    return $"Chunk {i} covers a different plain range.";
            }

            var firstOffset = a.Chunks[0].CompressedOffset;
            if (b.Chunks[0].CompressedOffset != firstOffset)
                return $"The first chunk moved from {firstOffset} to {b.Chunks[0].CompressedOffset}.";
            if (a.EncryptedRegion.Length != b.EncryptedRegion.Length)
                return "The encrypted header changed size.";
            var tableStart = a.Summary.CompressedChunksOffset;
            var tableEnd = tableStart + 4 + a.Chunks.Count * a.ChunkEntrySize;
            for (var i = 0; i < a.DecryptedRegion.Length; i++)
            {
                if ((i < tableStart || i >= tableEnd) && a.DecryptedRegion[i] != b.DecryptedRegion[i])
                    return $"The decrypted header changed outside the chunk table (at {i}).";
            }

            var gapStart = nameOffset + a.EncryptedRegion.Length;
            if (firstOffset < gapStart)
                return "The original layout overlaps the first chunk.";
            if (!originalFile.AsSpan(gapStart, (int)(firstOffset - gapStart)).SequenceEqual(rebuiltFile.AsSpan(gapStart, (int)(firstOffset - gapStart))))
                return "The bytes between the encrypted header and the first chunk changed.";
            return null;
        }

        // Unpacks a freshly repacked package and checks it holds exactly the edited bytes. The few header
        // fields that Repack works out itself (total header size, the compression metadata, the last
        // generation's counts) are ignored. Returns null when it matches, otherwise what differs.
        public static string? VerifyRepack(byte[] repacked, byte[] expectedPlain, UpkKeyring keys, bool exact = false)
        {
            byte[] actual;
            try
            {
                actual = Unpack(repacked, keys);
            }
            catch (UpkFormatException ex)
            {
                return "The rebuilt package doesn't open again: " + ex.Message;
            }

            if (actual.Length != expectedPlain.Length)
                return $"The rebuilt package has {actual.Length} bytes of plain data, expected {expectedPlain.Length}.";

            var summary = UpkSummary.Parse(expectedPlain);
            var a = (byte[])actual.Clone();
            var e = (byte[])expectedPlain.Clone();
            if (!exact)
            {
                foreach (var buffer in new[] { a, e })
                    MaskDerivedFields(buffer, summary);
            }

            var at = a.AsSpan().CommonPrefixLength(e);
            return at == a.Length ? null : $"The rebuilt package differs from the edited bytes at offset {at}.";
        }

        public static void MaskDerivedFields(byte[] plain, UpkSummary layout)
        {
            void Zero(int at, int length) => plain.AsSpan(at, length).Clear();
            Zero(layout.TotalHeaderSizeAt, 4);
            Zero(layout.GarbageSizeAt, 4);
            Zero(layout.CompressedChunksOffsetAt, 4);
            Zero(layout.LastBlockSizeAt, 4);
            if (layout.GenerationCount > 0)
                Zero(layout.GenerationEntriesAt + (layout.GenerationCount - 1) * 12, 8);
        }

        // ---- Chunk table ----------------------------------------------------------------------------

        private static bool VerifyKey(UpkSummary summary, byte[] key, byte[] region)
        {
            var blockOffset = summary.CompressedChunksOffset % 16;
            var blockStart = summary.CompressedChunksOffset - blockOffset;
            if (blockStart < 0 || blockStart + 32 > region.Length)
                return false;

            byte[] decrypted;
            try
            {
                decrypted = AesEcb(key, region.AsSpan(blockStart, 32).ToArray(), encrypt: false);
            }
            catch (UpkFormatException)
            {
                return false;
            }

            var chunkInfoLength = BinaryPrimitives.ReadInt32LittleEndian(decrypted.AsSpan(blockOffset, 4));
            var firstUncompressedOffset = BinaryPrimitives.ReadInt32LittleEndian(decrypted.AsSpan(blockOffset + 4, 4));
            return chunkInfoLength >= 1 && firstUncompressedOffset == summary.DependsOffset;
        }

        // The real table ends closest to the end of the encrypted header, which also tells the 24-byte
        // and 36-byte entry layouts apart.
        private static List<UpkChunk> ParseChunks(byte[] decrypted, int offset, long packageSize,
            long expectedFirstOffset, out int entrySize)
        {
            var best = default((int Trailing, int Size, List<UpkChunk> Chunks)?);
            var problems = new List<string>();

            foreach (var size in new[] { ChunkEntrySize, PaddedChunkEntrySize })
            {
                try
                {
                    var chunks = ParseChunkCandidate(decrypted, offset, size, packageSize, expectedFirstOffset, out var trailing);
                    if (best == null || trailing < best.Value.Trailing ||
                        (trailing == best.Value.Trailing && size > best.Value.Size))
                        best = (trailing, size, chunks);
                }
                catch (UpkFormatException ex)
                {
                    problems.Add($"{size}-byte entries: {ex.Message}");
                }
            }

            if (best == null)
                throw new UpkFormatException("The compressed chunk table couldn't be read (" + string.Join("; ", problems) + ").");

            entrySize = best.Value.Size;
            return best.Value.Chunks;
        }

        private static List<UpkChunk> ParseChunkCandidate(byte[] data, int offset, int entrySize, long packageSize,
            long expectedFirstOffset, out int trailing)
        {
            if (offset < 0 || offset + 4 > data.Length)
                throw new UpkFormatException("The chunk table offset is outside the decrypted header.");

            var count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));
            if (count <= 0 || count > MaxChunks)
                throw new UpkFormatException("Invalid chunk count.");

            var tableEnd = (long)offset + 4 + (long)count * entrySize;
            if (tableEnd > data.Length)
                throw new UpkFormatException("The chunk table doesn't fit the decrypted header.");

            trailing = (int)(data.Length - tableEnd);
            if (trailing >= 16)
                throw new UpkFormatException("The chunk table leaves too many bytes before the end of the header.");

            var chunks = new List<UpkChunk>(count);
            var position = offset + 4;
            for (var i = 0; i < count; i++)
            {
                var span = data.AsSpan(position, ChunkEntrySize);
                chunks.Add(new UpkChunk(
                    BinaryPrimitives.ReadInt64LittleEndian(span[..8]),
                    BinaryPrimitives.ReadInt32LittleEndian(span.Slice(8, 4)),
                    BinaryPrimitives.ReadInt64LittleEndian(span.Slice(12, 8)),
                    BinaryPrimitives.ReadInt32LittleEndian(span.Slice(20, 4))));

                if (entrySize == PaddedChunkEntrySize &&
                    data.AsSpan(position + ChunkEntrySize, PaddedTrailerSize).ContainsAnyExcept((byte)0))
                    throw new UpkFormatException($"Chunk {i} has a non-zero reserved trailer.");

                position += entrySize;
            }

            ValidateChunks(chunks, packageSize, expectedFirstOffset);
            return chunks;
        }

        private static void ValidateChunks(List<UpkChunk> chunks, long packageSize, long expectedFirstOffset)
        {
            if (chunks.Count == 0)
                throw new UpkFormatException("No compressed chunks were found.");

            long previousUncompressedEnd = -1;
            long previousCompressedEnd = -1;
            for (var i = 0; i < chunks.Count; i++)
            {
                var c = chunks[i];
                if (c.UncompressedOffset < 0 || c.CompressedOffset < 0)
                    throw new UpkFormatException($"Chunk {i} has a negative offset.");
                if (c.UncompressedSize <= 0 || c.CompressedSize <= 0)
                    throw new UpkFormatException($"Chunk {i} has a non-positive size.");

                var uncompressedEnd = c.UncompressedOffset + c.UncompressedSize;
                var compressedEnd = c.CompressedOffset + c.CompressedSize;
                if (compressedEnd > packageSize)
                    throw new UpkFormatException($"Chunk {i} ends beyond the end of the package.");
                if (previousUncompressedEnd >= 0 && c.UncompressedOffset < previousUncompressedEnd)
                    throw new UpkFormatException($"Chunk {i} overlaps the previous plain range.");
                if (previousCompressedEnd >= 0 && c.CompressedOffset < previousCompressedEnd)
                    throw new UpkFormatException($"Chunk {i} overlaps the previous compressed range.");

                previousUncompressedEnd = uncompressedEnd;
                previousCompressedEnd = compressedEnd;
            }

            if (chunks[0].UncompressedOffset != expectedFirstOffset)
                throw new UpkFormatException("The first chunk doesn't start where the depends table should.");
        }

        internal static byte[] SerializeChunkTable(List<UpkChunk> chunks, int entrySize)
        {
            var output = new byte[4 + chunks.Count * entrySize];
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(0, 4), chunks.Count);
            var position = 4;
            foreach (var c in chunks)
            {
                BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(position, 8), c.UncompressedOffset);
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(position + 8, 4), c.UncompressedSize);
                BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(position + 12, 8), c.CompressedOffset);
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(position + 20, 4), c.CompressedSize);
                position += entrySize; // a padded entry's 12-byte trailer stays zero
            }

            return output;
        }

        // ---- Compression ----------------------------------------------------------------------------

        // One chunk payload: a 16-byte header, a table of (compressed, plain) block sizes, then the
        // zlib blocks. Anything after the last block must be zero padding.
        private static byte[] DecompressPayload(ReadOnlySpan<byte> payload, int expectedUncompressedSize)
        {
            if (payload.Length < 16)
                throw new UpkFormatException("A compressed chunk is too short.");

            var tag = BinaryPrimitives.ReadUInt32LittleEndian(payload[..4]);
            var blockSize = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(4, 4));
            var totalCompressed = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(8, 4));
            var totalUncompressed = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(12, 4));

            if (tag != PackageTag)
                throw new UpkFormatException("A compressed chunk has the wrong tag.");
            if (blockSize <= 0 || totalCompressed < 0)
                throw new UpkFormatException("A compressed chunk has invalid sizes.");
            if (totalUncompressed != expectedUncompressedSize)
                throw new UpkFormatException("A compressed chunk's size doesn't match the chunk table.");

            var blocks = new List<(int Compressed, int Plain)>();
            long sumCompressed = 0, sumPlain = 0;
            var position = 16;
            while (sumPlain < totalUncompressed)
            {
                if (position + 8 > payload.Length)
                    throw new UpkFormatException("A compressed chunk is truncated (block table).");

                var compressed = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(position, 4));
                var plain = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(position + 4, 4));
                position += 8;
                if (compressed <= 0 || plain <= 0)
                    throw new UpkFormatException("A compressed chunk has a non-positive block size.");

                sumCompressed += compressed;
                sumPlain += plain;
                if (sumPlain > totalUncompressed)
                    throw new UpkFormatException("A compressed chunk's blocks exceed its declared size.");

                blocks.Add((compressed, plain));
            }

            if (sumCompressed != totalCompressed)
                throw new UpkFormatException("A compressed chunk's block sizes don't add up.");

            var expectedPayloadSize = position + sumCompressed;
            if (expectedPayloadSize > payload.Length)
                throw new UpkFormatException("A compressed chunk is truncated (block data).");

            if (payload[(int)expectedPayloadSize..].ContainsAnyExcept((byte)0))
                throw new UpkFormatException("A compressed chunk has non-zero bytes after its last block.");

            var output = new byte[totalUncompressed];
            var outputPosition = 0;
            foreach (var (compressed, plain) in blocks)
            {
                try
                {
                    using var source = new MemoryStream(payload.Slice(position, compressed).ToArray());
                    using var zlib = new ZLibStream(source, CompressionMode.Decompress);
                    zlib.ReadExactly(output, outputPosition, plain);
                    if (zlib.ReadByte() != -1)
                        throw new UpkFormatException("A compressed block inflates to more data than declared.");
                }
                catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
                {
                    throw new UpkFormatException("A compressed block is damaged and can't be inflated.", ex);
                }

                position += compressed;
                outputPosition += plain;
            }

            return output;
        }

        internal static byte[] CompressPayload(ReadOnlySpan<byte> plain)
        {
            var blocks = new List<byte[]>();
            var plainSizes = new List<int>();
            long totalCompressed = 0;
            for (var i = 0; i < plain.Length; i += BlockSize)
            {
                var piece = plain.Slice(i, Math.Min(BlockSize, plain.Length - i));
                using var buffer = new MemoryStream();
                using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
                    zlib.Write(piece);

                var compressed = buffer.ToArray();
                blocks.Add(compressed);
                plainSizes.Add(piece.Length);
                totalCompressed += compressed.Length;
            }

            var output = new byte[16 + blocks.Count * 8 + totalCompressed];
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(0, 4), PackageTag);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4, 4), BlockSize);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(8, 4), (int)totalCompressed);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(12, 4), plain.Length);
            var position = 16;
            for (var i = 0; i < blocks.Count; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(position, 4), blocks[i].Length);
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(position + 4, 4), plainSizes[i]);
                position += 8;
            }

            foreach (var block in blocks)
            {
                block.CopyTo(output, position);
                position += block.Length;
            }

            return output;
        }

        // ---- Small helpers --------------------------------------------------------------------------

        internal static byte[] AesEcb(byte[] key, byte[] data, bool encrypt)
        {
            try
            {
                using var aes = Aes.Create();
                aes.Key = key;
                return encrypt ? aes.EncryptEcb(data, PaddingMode.None) : aes.DecryptEcb(data, PaddingMode.None);
            }
            catch (CryptographicException ex)
            {
                throw new UpkFormatException("The header couldn't be " + (encrypt ? "encrypted" : "decrypted") + ": " + ex.Message, ex);
            }
        }

        private static void PatchI32(byte[] data, int at, int value) =>
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at, 4), value);
    }
}
