// RL Launcher - UpkAbc.cs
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

using System.Text;

namespace RLLauncher.GameMods
{
    internal sealed record AbcTrait(string Name, int Kind, int Method);

    // Where a method body sits: the offset of its length field, its length, and the offset of its code.
    internal readonly record struct AbcBody(int LengthAt, int Length, int At);

    internal sealed class AbcInfo
    {
        public List<string> Strings { get; init; } = new();
        public List<(string Name, List<AbcTrait> Traits)> Instances { get; init; } = new();
        public Dictionary<int, AbcBody> Bodies { get; init; } = new();
        public Dictionary<int, int> BodyHeaders { get; init; } = new();   // method -> offset of its max_stack field
        public int End { get; init; }
    }

    // Offsets of the constant pools that a hook has to extend.
    internal sealed class AbcPools
    {
        public List<string> Strings { get; init; } = new();
        public int StringCountAt { get; init; }
        public int StringsEnd { get; init; }
        public List<(int Kind, int Name)> Namespaces { get; init; } = new();
        public int NamespaceCountAt { get; init; }
        public int NamespacesEnd { get; init; }
        public int MultinameCountAt { get; init; }
        public int MultinamesStart { get; init; }
        public int MultinamesEnd { get; init; }
        public int MultinameCount { get; init; }
    }

    // Reads AVM2 bytecode (ABC) just far enough to find where things are, so edits can splice bytes in
    // without re-serializing anything.
    internal static class UpkAbc
    {
        // ---- Reading --------------------------------------------------------------------------------

        internal sealed class AbcReader
        {
            private readonly byte[] _data;

            public AbcReader(byte[] data, int position = 0)
            {
                _data = data;
                Position = position;
            }

            public int Position { get; set; }

            public int Remaining => _data.Length - Position;

            public int U8()
            {
                if (Position >= _data.Length)
                    throw new UpkFormatException("The bytecode ends too early (truncated or damaged).");

                return _data[Position++];
            }

            public int U30()
            {
                ulong result = 0;
                var shift = 0;
                while (true)
                {
                    var b = U8();
                    result |= (ulong)(b & 0x7F) << shift;
                    shift += 7;
                    if ((b & 0x80) == 0 || shift >= 35)
                        break;
                }

                return unchecked((int)(uint)(result & 0xFFFFFFFF));
            }

            // A count that has to be backed by at least one byte per item, which keeps damaged data
            // from asking for an absurd number of items.
            public int Count()
            {
                var count = U30();
                if (count < 0 || count > Remaining)
                    throw new UpkFormatException("The bytecode holds an unreasonable item count.");

                return count;
            }

            public void Skip(int count)
            {
                if (count < 0 || count > Remaining)
                    throw new UpkFormatException("The bytecode ends too early (truncated or damaged).");

                Position += count;
            }

            public string String()
            {
                var length = U30();
                if (length < 0 || length > Remaining)
                    throw new UpkFormatException("The bytecode ends too early (truncated or damaged).");

                var text = Encoding.UTF8.GetString(_data, Position, length);
                Position += length;
                return text;
            }
        }

        public static byte[] U30Bytes(int value)
        {
            var v = unchecked((uint)value);
            var output = new List<byte>(5);
            while (true)
            {
                var b = (byte)(v & 0x7F);
                v >>= 7;
                if (v != 0)
                {
                    output.Add((byte)(b | 0x80));
                }
                else
                {
                    output.Add(b);
                    break;
                }
            }

            return output.ToArray();
        }

        // ---- Locating -------------------------------------------------------------------------------

        public static AbcInfo Locate(byte[] abc)
        {
            var r = new AbcReader(abc, 4); // skip the minor and major version

            var intCount = r.Count();
            for (var i = 0; i < Math.Max(0, intCount - 1); i++) r.U30();
            var uintCount = r.Count();
            for (var i = 0; i < Math.Max(0, uintCount - 1); i++) r.U30();
            var doubleCount = r.Count();
            for (var i = 0; i < Math.Max(0, doubleCount - 1); i++) r.Skip(8);

            var stringCount = r.Count();
            var strings = new List<string> { string.Empty };
            for (var i = 0; i < Math.Max(0, stringCount - 1); i++) strings.Add(r.String());

            var namespaceCount = r.Count();
            for (var i = 0; i < Math.Max(0, namespaceCount - 1); i++) { r.U8(); r.U30(); }

            var nsSetCount = r.Count();
            for (var i = 0; i < Math.Max(0, nsSetCount - 1); i++)
            {
                var c = r.Count();
                for (var j = 0; j < c; j++) r.U30();
            }

            var multinameCount = r.Count();
            var multinames = new List<string?> { null };
            string NameOf(int index) => index < strings.Count ? strings[index] : "?";
            for (var i = 0; i < Math.Max(0, multinameCount - 1); i++)
            {
                var kind = r.U8();
                switch (kind)
                {
                    case 0x07: case 0x0D: r.U30(); multinames.Add(NameOf(r.U30())); break;
                    case 0x0F: case 0x10: multinames.Add(NameOf(r.U30())); break;
                    case 0x11: case 0x12: multinames.Add("?"); break;
                    case 0x09: case 0x0E: { var name = r.U30(); r.U30(); multinames.Add(NameOf(name)); break; }
                    case 0x1B: case 0x1C: r.U30(); multinames.Add("?"); break;
                    case 0x1D:
                    {
                        r.U30();
                        var c = r.Count();
                        for (var j = 0; j < c; j++) r.U30();
                        multinames.Add("?");
                        break;
                    }
                    default: multinames.Add("?"); break;
                }
            }

            string Mn(int index) => index > 0 && index < multinames.Count ? multinames[index] ?? "?" : "?";

            var methodCount = r.Count();
            for (var i = 0; i < methodCount; i++)
            {
                var paramCount = r.Count();
                r.U30();
                for (var j = 0; j < paramCount; j++) r.U30();
                r.U30();
                var flags = r.U8();
                if ((flags & 0x08) != 0)
                {
                    var optionCount = r.Count();
                    for (var j = 0; j < optionCount; j++) { r.U30(); r.U8(); }
                }

                if ((flags & 0x80) != 0)
                    for (var j = 0; j < paramCount; j++) r.U30();
            }

            var metadataCount = r.Count();
            for (var i = 0; i < metadataCount; i++)
            {
                r.U30();
                var c = r.Count();
                for (var j = 0; j < c; j++) { r.U30(); r.U30(); }
            }

            List<AbcTrait> Traits()
            {
                var traitCount = r.Count();
                var found = new List<AbcTrait>();
                for (var i = 0; i < traitCount; i++)
                {
                    var name = r.U30();
                    var kindByte = r.U8();
                    var kind = kindByte & 0x0F;
                    switch (kind)
                    {
                        case 0: case 6:
                            r.U30(); r.U30();
                            if (r.U30() != 0) r.U8();
                            break;
                        case 1: case 2: case 3:
                            r.U30();
                            found.Add(new AbcTrait(Mn(name), kind, r.U30()));
                            break;
                        case 4: case 5:
                            r.U30(); r.U30();
                            break;
                    }

                    if ((kindByte & 0x40) != 0)
                    {
                        var c = r.Count();
                        for (var j = 0; j < c; j++) r.U30();
                    }
                }

                return found;
            }

            var classCount = r.Count();
            var instances = new List<(string, List<AbcTrait>)>();
            for (var i = 0; i < classCount; i++)
            {
                var nameIndex = r.U30();
                r.U30();
                var flags = r.U8();
                if ((flags & 0x08) != 0) r.U30();
                var interfaces = r.Count();
                for (var j = 0; j < interfaces; j++) r.U30();
                r.U30();
                instances.Add((Mn(nameIndex), Traits()));
            }

            for (var i = 0; i < classCount; i++)
            {
                r.U30();
                Traits();
            }

            var scriptCount = r.Count();
            for (var i = 0; i < scriptCount; i++)
            {
                r.U30();
                Traits();
            }

            var bodyCount = r.Count();
            var bodies = new Dictionary<int, AbcBody>();
            var headers = new Dictionary<int, int>();
            for (var i = 0; i < bodyCount; i++)
            {
                var method = r.U30();
                headers[method] = r.Position;
                r.U30(); r.U30(); r.U30(); r.U30();
                var lengthAt = r.Position;
                var length = r.U30();
                var at = r.Position;
                r.Skip(length);
                var exceptionCount = r.Count();
                for (var j = 0; j < exceptionCount; j++) { r.U30(); r.U30(); r.U30(); r.U30(); r.U30(); }
                Traits();
                bodies[method] = new AbcBody(lengthAt, length, at);
            }

            return new AbcInfo { Strings = strings, Instances = instances, Bodies = bodies, BodyHeaders = headers, End = r.Position };
        }

        public static AbcPools Pools(byte[] abc)
        {
            var r = new AbcReader(abc, 4);
            for (var round = 0; round < 2; round++)
            {
                var count = r.Count();
                for (var i = 0; i < Math.Max(0, count - 1); i++) r.U30();
            }

            var doubles = r.Count();
            for (var i = 0; i < Math.Max(0, doubles - 1); i++) r.Skip(8);

            var stringCountAt = r.Position;
            var stringCount = r.Count();
            var strings = new List<string> { string.Empty };
            for (var i = 0; i < Math.Max(0, stringCount - 1); i++) strings.Add(r.String());
            var stringsEnd = r.Position;

            var namespaceCountAt = r.Position;
            var namespaceCount = r.Count();
            var namespaces = new List<(int, int)> { (0, 0) };
            for (var i = 0; i < Math.Max(0, namespaceCount - 1); i++) namespaces.Add((r.U8(), r.U30()));
            var namespacesEnd = r.Position;

            var nsSets = r.Count();
            for (var i = 0; i < Math.Max(0, nsSets - 1); i++)
            {
                var length = r.Count();
                for (var j = 0; j < length; j++) r.U30();
            }

            var multinameCountAt = r.Position;
            var multinameCount = r.Count();
            var multinamesStart = r.Position;
            for (var i = 0; i < Math.Max(0, multinameCount - 1); i++)
            {
                var kind = r.U8();
                switch (kind)
                {
                    case 7: case 13: case 9: case 14: r.U30(); r.U30(); break;
                    case 15: case 16: case 27: case 28: r.U30(); break;
                    case 17: case 18: break;
                    case 29:
                    {
                        r.U30();
                        var length = r.Count();
                        for (var j = 0; j < length; j++) r.U30();
                        break;
                    }
                    default: throw new UpkFormatException("Unsupported multiname kind in the bytecode.");
                }
            }

            return new AbcPools
            {
                Strings = strings, StringCountAt = stringCountAt, StringsEnd = stringsEnd,
                Namespaces = namespaces, NamespaceCountAt = namespaceCountAt, NamespacesEnd = namespacesEnd,
                MultinameCountAt = multinameCountAt, MultinamesStart = multinamesStart,
                MultinamesEnd = r.Position, MultinameCount = multinameCount
            };
        }
    }
}
