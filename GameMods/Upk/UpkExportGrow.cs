// RL Launcher - UpkExportGrow.cs
// Copyright (C) 2026 distresss
// Portions derived from RocketSwap (https://github.com/RocketSwapDev/RocketSwap),
// Copyright (C) RocketSwap contributors. Licensed under GPL-3.0.
// Works with UPK parsing helpers ported from rl_upk_editor.py by Crunchy (CrunchyRL)
// and JFXJ (https://github.com/CrunchyRL/RLUPKTools).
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
    // Adds data to exports whose serialized data has to grow. The existing data stays where it is and
    // the replacement is copied to the end of the plain package, with the export's table entry pointed
    // at that copy. Appending (instead of inserting) keeps every other export's offset valid and lets
    // UpkContainer.Repack grow only the last chunk, which is exactly what its chunk walk expects.
    internal static class UpkExportGrow
    {
        private const int BoolTagLength = 25; // name(8) + type(8) + size(4) + array index(4) + value(1)
        private const int EntrySerialSizeAt = 32;   // offset inside an export table entry
        private const int EntrySerialOffsetAt = 36;

        // Returns a new plain package with the export grown. The source array is never changed.
        public static byte[] AppendBoolProperty(UpkPackage package, byte[] plain, UpkExport export,
            string propertyName, bool value)
        {
            if (!package.TryGetPropertyStreamEnd(export, out var streamEnd) || streamEnd < 8)
                throw new UpkFormatException(
                    $"The {package.ExportPath(export)} object has no readable property stream, so " +
                    propertyName + " can't be added.");

            var nameIndex = package.NameIndex(propertyName)
                ?? throw new UpkFormatException($"The package has no name '{propertyName}'.");
            var boolTypeIndex = package.NameIndex("BoolProperty")
                ?? throw new UpkFormatException("The package has no BoolProperty name.");

            var original = package.ObjectData(export).ToArray();
            var insertAt = streamEnd - 8; // just before the 8-byte "None" tag that ends the stream
            if (insertAt < 0 || insertAt > original.Length)
                throw new UpkFormatException($"The {propertyName} tag would land outside the object's data.");

            var tag = new byte[BoolTagLength];
            BinaryPrimitives.WriteInt32LittleEndian(tag.AsSpan(0, 4), nameIndex);
            BinaryPrimitives.WriteInt32LittleEndian(tag.AsSpan(4, 4), 0); // instance -1 (no suffix)
            BinaryPrimitives.WriteInt32LittleEndian(tag.AsSpan(8, 4), boolTypeIndex);
            BinaryPrimitives.WriteInt32LittleEndian(tag.AsSpan(12, 4), 0);
            BinaryPrimitives.WriteInt32LittleEndian(tag.AsSpan(16, 4), 0); // size
            BinaryPrimitives.WriteInt32LittleEndian(tag.AsSpan(20, 4), 0); // array index
            tag[24] = value ? (byte)1 : (byte)0;

            var grown = new byte[original.Length + BoolTagLength];
            original.AsSpan(0, insertAt).CopyTo(grown);
            tag.CopyTo(grown, insertAt);
            original.AsSpan(insertAt).CopyTo(grown.AsSpan(insertAt + BoolTagLength));

            return ReplaceExportData(package, plain, export, grown);
        }

        // Returns a new plain package in which the export's data is exactly "replacement". The bytes are
        // appended at the end of the plain package and the export table entry is updated in place.
        public static byte[] ReplaceExportData(UpkPackage package, byte[] plain, UpkExport export,
            byte[] replacement)
        {
            ArgumentNullException.ThrowIfNull(replacement);

            var newOffset = plain.Length;
            var output = new byte[plain.Length + replacement.Length];
            plain.CopyTo(output, 0);
            replacement.CopyTo(output, plain.Length);

            var entryOffset = package.ExportEntryOffset(export);
            if (entryOffset < 0 || entryOffset + EntrySerialOffsetAt + 8 > output.Length)
                throw new UpkFormatException("The export table entry is outside the package.");

            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(entryOffset + EntrySerialSizeAt, 4), replacement.Length);
            BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(entryOffset + EntrySerialOffsetAt, 8), newOffset);
            return output;
        }
    }
}
