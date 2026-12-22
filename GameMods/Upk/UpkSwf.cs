// RL Launcher - UpkSwf.cs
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
using System.IO.Compression;
using System.Text;

namespace RLLauncher.GameMods
{
    // One tag of a movie: its kind, where the tag starts, where its payload starts, and where it ends.
    internal readonly record struct SwfTag(int Kind, int Start, int DataStart, int End);

    // A DoABC tag: its name (when it has one) and where the ABC bytecode sits inside the movie bytes.
    internal sealed record SwfAbc(string Name, int AbcStart, int AbcEnd);

    // Reads Scaleform UI movies as stored in Rocket League packages: a signature (CFX = zlib-compressed,
    // GFX = plain), a length, then a standard SWF-style header and tag stream.
    internal static class UpkSwf
    {
        public const int DoAbcKind = 72;
        public const int DoAbc2Kind = 82;

        // The uncompressed movie, with a "GFX" signature and exactly the length the header declares.
        // Zero padding after a compressed stream (as written into a fixed-size slot) is ignored.
        public static byte[] Plain(byte[] movie)
        {
            if (movie.Length < 8)
                throw new UpkFormatException("The movie is too short to have a header.");

            var signature = Encoding.ASCII.GetString(movie, 0, 3);
            byte[] result;
            if (signature is "CFX" or "CWS")
            {
                try
                {
                    using var source = new MemoryStream(movie, 8, movie.Length - 8);
                    using var zlib = new ZLibStream(source, CompressionMode.Decompress);
                    using var inflated = new MemoryStream();
                    zlib.CopyTo(inflated);
                    result = new byte[8 + inflated.Length];
                    "GFX"u8.CopyTo(result);
                    movie.AsSpan(3, 5).CopyTo(result.AsSpan(3));
                    inflated.GetBuffer().AsSpan(0, (int)inflated.Length).CopyTo(result.AsSpan(8));
                }
                catch (InvalidDataException ex)
                {
                    throw new UpkFormatException("The movie's compressed data is damaged.", ex);
                }
            }
            else if (signature is "GFX" or "FWS")
            {
                result = (byte[])movie.Clone();
                "GFX"u8.CopyTo(result);
            }
            else
            {
                throw new UpkFormatException("Unsupported movie header.");
            }

            var size = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(4, 4));
            if (size < 8 || result.Length < size)
                throw new UpkFormatException("The movie is truncated.");

            return result.AsSpan(0, (int)size).ToArray();
        }

        // The tags of an uncompressed movie, up to and including the End tag.
        public static List<SwfTag> Tags(byte[] movie)
        {
            if (movie.Length < 13)
                throw new UpkFormatException("The movie is too short to hold tags.");

            var nbits = movie[8] >> 3;
            var offset = 8 + (5 + nbits * 4 + 7) / 8 + 4;
            var tags = new List<SwfTag>();
            while (offset < movie.Length)
            {
                if (offset + 2 > movie.Length)
                    throw new UpkFormatException("A movie tag header is cut off.");

                var start = offset;
                var head = BinaryPrimitives.ReadUInt16LittleEndian(movie.AsSpan(offset, 2));
                offset += 2;
                long size = head & 63;
                var kind = head >> 6;
                if (size == 63)
                {
                    if (offset + 4 > movie.Length)
                        throw new UpkFormatException("A movie tag header is cut off.");

                    size = BinaryPrimitives.ReadUInt32LittleEndian(movie.AsSpan(offset, 4));
                    offset += 4;
                }

                var end = offset + size;
                if (end > movie.Length)
                    throw new UpkFormatException("A movie tag is larger than the movie.");

                tags.Add(new SwfTag(kind, start, offset, (int)end));
                offset = (int)end;
                if (kind == 0)
                    break;
            }

            return tags;
        }

        // The ABC bytecode blocks in a movie (DoABC and DoABC2 tags).
        public static List<SwfAbc> AbcBlocks(byte[] movie, IEnumerable<SwfTag> tags)
        {
            var blocks = new List<SwfAbc>();
            foreach (var tag in tags)
            {
                if (tag.Kind == DoAbc2Kind)
                {
                    if (tag.DataStart + 4 > tag.End)
                        continue;

                    var nameStart = tag.DataStart + 4; // flags
                    var nameEnd = Array.IndexOf(movie, (byte)0, nameStart, tag.End - nameStart);
                    if (nameEnd < 0)
                        continue;

                    blocks.Add(new SwfAbc(Encoding.UTF8.GetString(movie, nameStart, nameEnd - nameStart), nameEnd + 1, tag.End));
                }
                else if (tag.Kind == DoAbcKind)
                {
                    blocks.Add(new SwfAbc(string.Empty, tag.DataStart, tag.End));
                }
            }

            return blocks;
        }

        // True when the ABC block's bytes contain the given text (strings sit length-prefixed in the
        // constant pool, so a plain byte search finds them).
        public static bool AbcContains(byte[] movie, SwfAbc abc, string text) =>
            movie.AsSpan(abc.AbcStart, abc.AbcEnd - abc.AbcStart).IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;
    }
}
