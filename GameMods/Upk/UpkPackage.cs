// RL Launcher - UpkPackage.cs
// Copyright (C) 2026 distresss
// UPK package/property parsing and export handling ported from rl_upk_editor.py by
// Crunchy (CrunchyRL) and JFXJ (https://github.com/CrunchyRL/RLUPKTools).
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
using System.Text;

namespace RLLauncher.GameMods
{
    // A name as stored in the tables: an index into the name table plus an instance number
    // (-1 = no suffix, otherwise the "_N" suffix, matching how the editing tools read it).
    internal readonly record struct UpkNameRef(int Index, int Instance);

    internal sealed record UpkNameEntry(int Index, string Name, ulong Flags);

    internal sealed record UpkImport(int TableIndex, UpkNameRef ClassPackage, UpkNameRef ClassName, int OuterIndex, UpkNameRef ObjectName);

    internal sealed record UpkExport(
        int TableIndex, int ClassIndex, int SuperIndex, int OuterIndex, UpkNameRef ObjectName, int ArchetypeIndex,
        ulong ObjectFlags, int SerialSize, long SerialOffset, int ExportFlags,
        IReadOnlyList<int> NetObjects, byte[] PackageGuid, int PackageFlags);

    // One property tag found in an export's data. Offsets are relative to the start of the export's data.
    internal sealed record UpkProperty(
        string Name, string Type, int Size, int ArrayIndex, int TagOffset, int ValueOffset,
        string? StructName, string? EnumName, bool? BoolValue);

    // A UI movie: an export of class SwfMovie whose RawData property holds the movie bytes.
    internal sealed record UpkMovie(UpkExport Export, string Path, int BlobOffset, int BlobLength, string Magic);

    // A plain (unpacked) package with its name, import and export tables read.
    internal sealed class UpkPackage
    {
        // The property tag types that can appear in a tag stream.
        private static readonly HashSet<string> ValidPropertyTypes = new(StringComparer.Ordinal)
        {
            "ByteProperty", "IntProperty", "BoolProperty", "FloatProperty", "ObjectProperty",
            "NameProperty", "DelegateProperty", "ClassProperty", "ArrayProperty", "StructProperty",
            "VectorProperty", "RotatorProperty", "StrProperty", "MapProperty", "FixedArrayProperty",
            "InterfaceProperty", "ComponentProperty", "QWordProperty", "PointerProperty",
            "StringRefProperty", "BioMask4Property", "GuidProperty"
        };

        private const int NameInstanceVersion = 343;   // names carry an instance number from this version
        private const int EnumNameInByteTagVersion = 633;
        private const int BoolByteInTagVersion = 673;  // also the oldest version this reader accepts
        private const int MaxTags = 4096;

        private UpkPackage(UpkSummary summary, byte[] data, List<UpkNameEntry> names, List<UpkImport> imports,
            List<UpkExport> exports, List<int> exportEntryOffsets)
        {
            Summary = summary;
            Data = data;
            Names = names;
            Imports = imports;
            Exports = exports;
            ExportEntryOffsets = exportEntryOffsets;
        }

        public UpkSummary Summary { get; }
        public byte[] Data { get; }
        public IReadOnlyList<UpkNameEntry> Names { get; }
        public IReadOnlyList<UpkImport> Imports { get; }
        public IReadOnlyList<UpkExport> Exports { get; }

        // Where each export's table entry starts in the plain package. Needed when an edit has to
        // update the entry's serial size or offset (see UpkExportGrow).
        public IReadOnlyList<int> ExportEntryOffsets { get; }

        public int ExportEntryOffset(UpkExport export) => ExportEntryOffsets[export.TableIndex];

        // ---- Parsing --------------------------------------------------------------------------------

        public static UpkPackage Parse(byte[] plain)
        {
            var summary = UpkSummary.Parse(plain);
            if (summary.CompressionFlags != 0)
                throw new UpkFormatException("The package is still marked as compressed; unpack it first.");
            if (summary.FileVersion < BoolByteInTagVersion)
                throw new UpkFormatException($"Package version {summary.FileVersion} isn't supported.");

            CheckTable(plain, summary.NameOffset, summary.NameCount, 12, "name");
            CheckTable(plain, summary.ImportOffset, summary.ImportCount, 28, "import");
            CheckTable(plain, summary.ExportOffset, summary.ExportCount, 72, "export");

            var r = new TableReader(plain, summary.FileVersion);

            r.Seek(summary.NameOffset);
            var names = new List<UpkNameEntry>(summary.NameCount);
            for (var i = 0; i < summary.NameCount; i++)
                names.Add(new UpkNameEntry(i, r.ReadFString(), r.ReadU64()));

            r.Seek(summary.ImportOffset);
            var imports = new List<UpkImport>(summary.ImportCount);
            for (var i = 0; i < summary.ImportCount; i++)
                imports.Add(new UpkImport(i, r.ReadName(), r.ReadName(), r.ReadI32(), r.ReadName()));

            r.Seek(summary.ExportOffset);
            var exports = new List<UpkExport>(summary.ExportCount);
            var exportEntryOffsets = new List<int>(summary.ExportCount);
            for (var i = 0; i < summary.ExportCount; i++)
            {
                exportEntryOffsets.Add(r.Position);
                var classIndex = r.ReadI32();
                var superIndex = r.ReadI32();
                var outerIndex = r.ReadI32();
                var objectName = r.ReadName();
                var archetype = r.ReadI32();
                var flags = r.ReadU64();
                var serialSize = r.ReadI32();
                var serialOffset = r.ReadI64();
                var exportFlags = r.ReadI32();
                var netObjectCount = r.ReadCount();
                var netObjects = new int[netObjectCount];
                for (var n = 0; n < netObjectCount; n++)
                    netObjects[n] = r.ReadI32();
                var packageGuid = r.ReadBytes(16);
                var packageFlags = r.ReadI32();
                exports.Add(new UpkExport(i, classIndex, superIndex, outerIndex, objectName, archetype, flags,
                    serialSize, serialOffset, exportFlags, netObjects, packageGuid, packageFlags));
            }

            return new UpkPackage(summary, plain, names, imports, exports, exportEntryOffsets);
        }

        private static void CheckTable(byte[] data, int offset, int count, int minEntrySize, string what)
        {
            if (count < 0 || offset < 0 || (long)offset + (long)count * minEntrySize > data.Length)
                throw new UpkFormatException($"The package's {what} table doesn't fit inside the package.");
        }

        // ---- Names and objects ----------------------------------------------------------------------

        public string ResolveName(UpkNameRef name)
        {
            var baseName = name.Index >= 0 && name.Index < Names.Count ? Names[name.Index].Name : $"<Name#{name.Index}>";
            return name.Instance > 0 ? $"{baseName}_{name.Instance}" : baseName;
        }

        // The class of an export: the object its class index points at (import, export, or the meta "Class").
        public string ExportClassName(UpkExport export)
        {
            if (export.ClassIndex == 0)
                return "Class";

            if (export.ClassIndex > 0)
                return export.ClassIndex - 1 < Exports.Count ? ResolveName(Exports[export.ClassIndex - 1].ObjectName) : "<invalid>";

            var import = -export.ClassIndex - 1;
            return import < Imports.Count ? ResolveName(Imports[import].ObjectName) : "<invalid>";
        }

        // "Outer.Outer.Name" for an object reference (positive = export, negative = import, 0 = none).
        public string ObjectPath(int reference)
        {
            var seen = new HashSet<int>();
            var parts = new List<string>();
            var current = reference;
            while (current != 0)
            {
                if (!seen.Add(current))
                {
                    parts.Add("<cycle>");
                    break;
                }

                if (current > 0)
                {
                    if (current - 1 >= Exports.Count) { parts.Add("<invalid>"); break; }
                    var export = Exports[current - 1];
                    parts.Add(ResolveName(export.ObjectName));
                    current = export.OuterIndex;
                }
                else
                {
                    if (-current - 1 >= Imports.Count) { parts.Add("<invalid>"); break; }
                    var import = Imports[-current - 1];
                    parts.Add(ResolveName(import.ObjectName));
                    current = import.OuterIndex;
                }
            }

            parts.Reverse();
            return parts.Count == 0 ? "None" : string.Join('.', parts);
        }

        public string ExportPath(UpkExport export) => ObjectPath(export.TableIndex + 1);

        // The name table index for an exact name, or null when the package doesn't have it.
        public int? NameIndex(string name)
        {
            for (var i = 0; i < Names.Count; i++)
            {
                if (string.Equals(Names[i].Name, name, StringComparison.Ordinal))
                    return i;
            }

            return null;
        }

        // Every export whose full path is exactly this one. A path can occur more than once (a stat
        // event archetype and a texture, for example), so callers that care also pass the class.
        public IReadOnlyList<UpkExport> FindExports(string path, string? className = null)
        {
            var matches = new List<UpkExport>();
            foreach (var export in Exports)
            {
                if (!string.Equals(ExportPath(export), path, StringComparison.Ordinal))
                    continue;
                if (className != null && !string.Equals(ExportClassName(export), className, StringComparison.Ordinal))
                    continue;
                matches.Add(export);
            }

            return matches;
        }

        public UpkExport? FindExport(string path, string? className = null) =>
            FindExports(path, className).FirstOrDefault();

        // The bytes the export serializes. Empty when its range falls outside the package.
        public ReadOnlySpan<byte> ObjectData(UpkExport export)
        {
            var start = export.SerialOffset;
            var end = start + export.SerialSize;
            if (start < 0 || end < start || end > Data.Length)
                return ReadOnlySpan<byte>.Empty;

            return Data.AsSpan((int)start, export.SerialSize);
        }

        // ---- Properties -----------------------------------------------------------------------------

        // Finds the property tag stream inside an export's data. Where it starts depends on the object,
        // so every offset is tried and the stream that parses best wins (the editing tools do the same).
        public IReadOnlyList<UpkProperty> ReadProperties(UpkExport export) =>
            FindBestStream(export, out _, out _, out _);

        // The position just past the "None" tag that ends the export's property stream, or -1 when the
        // stream doesn't end with one (nothing is appended in that case).
        public bool TryGetPropertyStreamEnd(UpkExport export, out int endOffset)
        {
            var props = FindBestStream(export, out _, out endOffset, out var ended);
            if (props.Count == 0 || !ended)
            {
                endOffset = -1;
                return false;
            }

            return true;
        }

        // Parses a property stream that starts inside an export's data, for example the fields of a
        // SerializedStruct such as RawDistribution. Offsets stay relative to the export's data.
        public IReadOnlyList<UpkProperty> ReadNestedProperties(UpkExport export, int startOffset)
        {
            return ReadNestedProperties(export, startOffset, out _);
        }

        // The same, also reporting where the stream (including its "None" tag) ends, so callers can
        // walk a list of nested streams one after another.
        public IReadOnlyList<UpkProperty> ReadNestedProperties(UpkExport export, int startOffset, out int endOffset)
        {
            var raw = ObjectData(export);
            endOffset = startOffset;
            if (startOffset < 0 || startOffset + 8 > raw.Length)
                return Array.Empty<UpkProperty>();

            return TryParseStream(raw, startOffset, out endOffset, out _);
        }

        // Reads a property stream starting inside an export and says whether it really ended with a
        // "None" tag. Match-map detection uses this to tell a real NetIndex field from random bytes.
        public bool TryParsePropertyStream(UpkExport export, int startOffset, out int endOffset, out bool ended)
        {
            endOffset = startOffset;
            var raw = ObjectData(export);
            if (startOffset < 0 || startOffset + 8 > raw.Length)
            {
                ended = false;
                return false;
            }

            var properties = TryParseStream(raw, startOffset, out endOffset, out ended);
            return ended && (properties.Count > 0 || endOffset == startOffset + 8);
        }

        private List<UpkProperty> FindBestStream(UpkExport export, out int streamStart, out int streamEnd, out bool endedStream)
        {
            streamStart = 0;
            streamEnd = 0;
            endedStream = false;

            var raw = ObjectData(export);
            if (raw.Length < 24)
                return new List<UpkProperty>();

            List<UpkProperty> bestProps = new();
            var bestScore = -1;
            var maxScan = Math.Max(0, raw.Length - 24);
            for (var start = 0; start <= maxScan; start++)
            {
                var nameIndex = BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(start, 4));
                if (nameIndex < 0 || nameIndex >= Names.Count)
                    continue;

                var props = TryParseStream(raw, start, out var endOffset, out var ended);
                if (props.Count == 0)
                    continue;

                var score = props.Count * 1000;
                if (ended)
                    score += 250;
                score += Math.Min(endOffset - start, 512);
                score -= start;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestProps = props;
                    streamStart = start;
                    streamEnd = endOffset;
                    endedStream = ended;
                }
            }

            return bestProps;
        }

        public UpkProperty? FindProperty(UpkExport export, string name) =>
            ReadProperties(export).FirstOrDefault(p => p.ArrayIndex == 0 && p.Name == name);

        private List<UpkProperty> TryParseStream(ReadOnlySpan<byte> raw, int start, out int endOffset, out bool ended)
        {
            var props = new List<UpkProperty>();
            var offset = start;
            ended = false;
            for (var i = 0; i < MaxTags; i++)
            {
                var status = TryParseTag(raw, offset, out var prop, out var next);
                if (status == TagStatus.End)
                {
                    ended = true;
                    offset = next;
                    break;
                }

                if (status == TagStatus.Invalid)
                    break;

                props.Add(prop!);
                offset = next;
            }

            endOffset = offset;
            return props;
        }

        private enum TagStatus { Property, End, Invalid }

        private TagStatus TryParseTag(ReadOnlySpan<byte> raw, int offset, out UpkProperty? property, out int next)
        {
            property = null;
            next = offset;
            if (offset < 0 || offset + 8 > raw.Length)
                return TagStatus.Invalid;

            var position = offset;
            if (!TryReadName(raw, ref position, out var nameRef))
                return TagStatus.Invalid;

            var name = ResolveName(nameRef);
            if (name == "None")
            {
                next = position;
                return TagStatus.End;
            }

            if (!TryReadName(raw, ref position, out var typeRef))
                return TagStatus.Invalid;

            var type = ResolveName(typeRef);
            if (!ValidPropertyTypes.Contains(type))
                return TagStatus.Invalid;

            if (position + 8 > raw.Length)
                return TagStatus.Invalid;

            var size = BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(position, 4));
            var arrayIndex = BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(position + 4, 4));
            position += 8;
            if (size < 0 || arrayIndex < 0)
                return TagStatus.Invalid;

            string? structName = null;
            string? enumName = null;
            bool? boolValue = null;

            if (type == "StructProperty")
            {
                if (!TryReadName(raw, ref position, out var structRef))
                    return TagStatus.Invalid;

                structName = ResolveName(structRef);
            }
            else if (type == "ByteProperty")
            {
                if (Summary.FileVersion >= EnumNameInByteTagVersion)
                {
                    if (!TryReadName(raw, ref position, out var enumRef))
                        return TagStatus.Invalid;

                    enumName = ResolveName(enumRef);
                }
            }
            else if (type == "BoolProperty")
            {
                if (Summary.FileVersion >= BoolByteInTagVersion)
                {
                    if (position + 1 > raw.Length)
                        return TagStatus.Invalid;

                    boolValue = raw[position] != 0;
                    position += 1;
                }
            }

            if ((long)position + size > raw.Length)
                return TagStatus.Invalid;

            property = new UpkProperty(name, type, size, arrayIndex, offset, position, structName, enumName, boolValue);
            next = position + size;
            return TagStatus.Property;
        }

        private bool TryReadName(ReadOnlySpan<byte> raw, ref int position, out UpkNameRef name)
        {
            name = default;
            if (position + 8 > raw.Length)
                return false;

            var index = BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(position, 4));
            var instance = BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(position + 4, 4)) - 1;
            position += 8;
            if (index < 0 || index >= Names.Count || instance < -1)
                return false;

            name = new UpkNameRef(index, instance);
            return true;
        }

        // ---- UI movies ------------------------------------------------------------------------------

        // Every export of class SwfMovie that has a RawData property laid out as "count + bytes".
        public IReadOnlyList<UpkMovie> FindMovies()
        {
            var movies = new List<UpkMovie>();
            foreach (var export in Exports)
            {
                if (ExportClassName(export) != "SwfMovie")
                    continue;

                var raw = FindProperty(export, "RawData");
                if (raw == null || raw.Size < 4)
                    continue;

                var data = ObjectData(export);
                var count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(raw.ValueOffset, 4));
                if (count != raw.Size - 4)
                    continue;

                var blobOffset = checked((int)export.SerialOffset + raw.ValueOffset + 4);
                var magic = count >= 3 ? Encoding.ASCII.GetString(Data, blobOffset, 3) : string.Empty;
                movies.Add(new UpkMovie(export, ExportPath(export), blobOffset, count, magic));
            }

            return movies;
        }

        // ---- Reader for the tables ------------------------------------------------------------------

        private sealed class TableReader
        {
            private const int MaxCount = 10_000_000;
            private const int MaxStringLength = 100_000;
            private readonly byte[] _data;
            private readonly int _version;

            public TableReader(byte[] data, int version)
            {
                _data = data;
                _version = version;
            }

            public int Position { get; private set; }

            public void Seek(int position) => Position = position;

            private void Need(long count)
            {
                if (count < 0 || Position + count > _data.Length)
                    throw new UpkFormatException("A package table ends too early (truncated or damaged).");
            }

            public void Skip(long count)
            {
                Need(count);
                Position += (int)count;
            }

            public int ReadI32()
            {
                Need(4);
                var value = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(Position, 4));
                Position += 4;
                return value;
            }

            public long ReadI64()
            {
                Need(8);
                var value = BinaryPrimitives.ReadInt64LittleEndian(_data.AsSpan(Position, 8));
                Position += 8;
                return value;
            }

            public ulong ReadU64()
            {
                Need(8);
                var value = BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(Position, 8));
                Position += 8;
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
                    throw new UpkFormatException("A package table holds an unreasonable item count.");

                return count;
            }

            public UpkNameRef ReadName()
            {
                var index = ReadI32();
                var raw = ReadI32();
                return new UpkNameRef(index, _version >= NameInstanceVersion ? raw - 1 : -1);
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
                        throw new UpkFormatException("A package name is unreasonably long.");

                    Need(chars * 2);
                    var text = Encoding.Unicode.GetString(_data, Position, (int)(chars - 1) * 2);
                    Position += (int)chars * 2;
                    return text;
                }

                if (length > MaxStringLength)
                    throw new UpkFormatException("A package name is unreasonably long.");

                Need(length);
                var ansi = Encoding.Latin1.GetString(_data, Position, length - 1);
                Position += length;
                return ansi;
            }
        }
    }
}
