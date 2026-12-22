// RL Launcher - UpkInstantSuite.cs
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
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace RLLauncher.GameMods
{
    // Adds the "Instant Suite" UI module (which holds the Auto GG logic) to a Rocket League UI
    // movie. The movie gets the module as an extra ABC block, plus one guarded call to the module's
    // start() at the end of three stock UI methods; the result is compressed back into the SAME number
    // of bytes as the stock movie, so nothing else in the package has to move.
    internal static class UpkInstantSuite
    {
        private const string Namespace = "rocketswap.instant";
        private const string ClassName = "InstantSuite";
        private const string StartName = "start";
        private const string ModuleTagName = "RLLauncher_InstantSuite";

        // The stock methods whose last instruction gets the guarded call.
        private static readonly HashSet<(string Class, string Method)> Callbacks = new()
        {
            ("PlayerAvatar", "updateAvatar"),
            ("ScoreboardRenderer", "setPlayerTitle"),
            ("ShellTaskBar", "handleAddedToStage")
        };

        // The settings string the module reads when it starts: enabled|queue|action|delay|map|casual|
        // privateMatches|autoGG. Auto GG alone is enabled=false, autoGG=true (nothing else acts).
        public static string Wire(bool enabled = false, bool queue = true, string action = "freeplay",
            double delay = 1, bool casual = false, bool privateMatches = false, bool autoGg = false)
        {
            if (action is not ("stay" or "freeplay" or "menu"))
                throw new ArgumentException("Choose a supported post-match action.");
            if (double.IsNaN(delay) || double.IsInfinity(delay))
                throw new ArgumentException("Choose a finite post-match delay.");

            var clamped = Math.Min(30, Math.Max(0, delay));
            return string.Join('|',
                enabled ? "1" : "0", queue ? "1" : "0", action,
                clamped.ToString("0.000", CultureInfo.InvariantCulture), "current",
                casual ? "1" : "0", privateMatches ? "1" : "0", autoGg ? "1" : "0");
        }

        public static string AutoGgOnlyWire => Wire(enabled: false, queue: false, action: "stay", delay: 0, autoGg: true);

        // Returns the patched movie (the same length as "original"), or null when the movie has none of
        // the stock methods to hook. Throws UpkFormatException when it can't be done safely.
        public static byte[]? PatchMovie(byte[] original, byte[] module, string wire) =>
            PatchMovie(original, module, wire, out _);

        // Same, and also reports how many bytes of the slot the patched movie actually uses.
        public static byte[]? PatchMovie(byte[] original, byte[] module, string wire, out int usedBytes)
        {
            usedBytes = 0;
            var movie = UpkSwf.Plain(original);
            var changes = new List<(int Start, int End, byte[] Value)>();

            foreach (var tag in UpkSwf.Tags(movie))
            {
                if (tag.Kind != UpkSwf.DoAbc2Kind)
                    continue;

                var nameEnd = Array.IndexOf(movie, (byte)0, tag.DataStart + 4, tag.End - (tag.DataStart + 4));
                if (nameEnd < 0)
                    continue;

                var abcAt = nameEnd + 1;
                var abc = movie.AsSpan(abcAt, tag.End - abcAt).ToArray();
                var hooked = Hook(abc, wire);
                if (hooked == null)
                    continue;

                var head = movie.AsSpan(tag.DataStart, abcAt - tag.DataStart);
                changes.Add((tag.Start, tag.End, LongTag(UpkSwf.DoAbc2Kind, head.ToArray().Concat(hooked).ToArray())));
            }

            if (changes.Count == 0)
                return null;

            if (UpkAbc.Locate(module).End != module.Length)
                throw new UpkFormatException("The Instant Suite module isn't valid bytecode.");

            var first = UpkSwf.Tags(movie).First(t => t.Kind == UpkSwf.DoAbc2Kind).Start;
            var moduleTag = new byte[4 + Encoding.ASCII.GetByteCount(ModuleTagName) + 1 + module.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(moduleTag.AsSpan(0, 4), 1);
            Encoding.ASCII.GetBytes(ModuleTagName).CopyTo(moduleTag, 4);
            module.CopyTo(moduleTag, 4 + ModuleTagName.Length + 1);
            changes.Add((first, first, LongTag(UpkSwf.DoAbc2Kind, moduleTag)));

            var result = new List<byte>(movie);
            foreach (var (start, end, value) in changes.OrderByDescending(c => c.Start).ThenByDescending(c => c.End))
            {
                result.RemoveRange(start, end - start);
                result.InsertRange(start, value);
            }

            var resultBytes = result.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(resultBytes.AsSpan(4, 4), (uint)resultBytes.Length);

            var packed = SmallestZlib(resultBytes.AsSpan(8));
            if (packed.Length + 8 > original.Length)
                throw new UpkFormatException(
                    $"The patched movie needs {packed.Length + 8:N0} bytes but its slot is {original.Length:N0} bytes.");

            usedBytes = packed.Length + 8;
            var output = new byte[original.Length];
            "CFX"u8.CopyTo(output);
            resultBytes.AsSpan(3, 5).CopyTo(output.AsSpan(3));
            packed.CopyTo(output, 8);

            if (!UpkSwf.Plain(output).AsSpan().SequenceEqual(resultBytes))
                throw new UpkFormatException("The patched movie didn't read back correctly.");

            return output;
        }

        // Appends the guarded start() call to the stock methods in one ABC block. Returns null when the
        // block has none of them. The call sits inside a catch-all handler, so a failure inside the module
        // can never break the game's own UI method.
        private static byte[]? Hook(byte[] original, string wire)
        {
            var info = UpkAbc.Locate(original);
            var targets = info.Instances
                .SelectMany(i => i.Traits.Where(t => t.Kind == 1 && Callbacks.Contains((i.Name, t.Name))).Select(t => t.Method))
                .ToList();
            if (targets.Count == 0)
                return null;

            if (targets.Distinct().Count() != targets.Count || info.Strings.Contains(Namespace))
                throw new UpkFormatException("Ambiguous or already installed Instant Suite callback.");

            var pools = UpkAbc.Pools(original);
            var u = (Func<int, byte[]>)UpkAbc.U30Bytes;

            var strings = new[] { Namespace, ClassName, StartName, wire };
            var ids = Enumerable.Range(0, strings.Length).Select(i => pools.Strings.Count + i).ToArray();
            var ns = pools.Namespaces.Count;
            var publicNs = pools.Namespaces.FindIndex(n => n.Kind == 22 && n.Name < pools.Strings.Count && pools.Strings[n.Name] == string.Empty);
            if (publicNs < 0)
                throw new UpkFormatException("The bytecode has no public namespace.");

            var classRef = pools.MultinameCount;
            var startRef = classRef + 1;

            var edits = new List<(int A, int B, byte[] V)>
            {
                (pools.MultinamesEnd, pools.MultinamesEnd,
                    Concat(new byte[] { 0x07 }, u(ns), u(ids[1]), new byte[] { 0x07 }, u(publicNs), u(ids[2]))),
                (pools.MultinameCountAt, pools.MultinamesStart, u(pools.MultinameCount + 2)),
                (pools.NamespacesEnd, pools.NamespacesEnd, Concat(new byte[] { 0x16 }, u(ids[0]))),
                (pools.NamespaceCountAt, pools.NamespaceCountAt + u(ns).Length, u(ns + 1)),
                (pools.StringsEnd, pools.StringsEnd,
                    strings.SelectMany(s => u(Encoding.UTF8.GetByteCount(s)).Concat(Encoding.UTF8.GetBytes(s))).ToArray()),
                (pools.StringCountAt, pools.StringCountAt + u(pools.Strings.Count).Length, u(pools.Strings.Count + 4))
            };

            var data = new List<byte>(original);
            foreach (var (a, b, v) in edits.OrderByDescending(e => e.A).ThenByDescending(e => e.B))
            {
                data.RemoveRange(a, b - a);
                data.InsertRange(a, v);
            }

            var current = data.ToArray();
            var mapped = UpkAbc.Locate(current);
            var changes = new List<(int A, int B, byte[] V)>();
            var expected = new Dictionary<int, byte[]>();

            foreach (var method in targets)
            {
                var body = mapped.Bodies[method];
                var old = current.AsSpan(body.At, body.Length).ToArray();
                if (old.Length == 0 || old[^1] != 0x47)
                    throw new UpkFormatException("Unsupported Instant Suite callback return.");

                // getlex InstantSuite; pushstring wire; callpropvoid start(1); returnvoid. A second
                // "pop; returnvoid" is the handler's landing spot.
                var call = Concat(new byte[] { 0x60 }, u(classRef), new byte[] { 0x2c }, u(ids[3]),
                    new byte[] { 0x4f }, u(startRef), new byte[] { 0x01, 0x47 });
                var replacement = old.AsSpan(0, old.Length - 1).ToArray().Concat(call).Concat(new byte[] { 0x29, 0x47 }).ToArray();
                expected[method] = replacement;

                var reader = new UpkAbc.AbcReader(current, body.At + body.Length);
                if (reader.U30() != 0)
                    throw new UpkFormatException("Unsupported Instant Suite callback exception layout.");

                var afterExceptionCount = reader.Position;
                var handler = Concat(u(body.Length - 1), u(body.Length - 1 + call.Length - 1), u(body.Length - 1 + call.Length), u(0), u(0));
                changes.Add((body.LengthAt, afterExceptionCount,
                    Concat(u(replacement.Length), replacement, u(1), handler)));

                var headerAt = mapped.BodyHeaders[method];
                var stackReader = new UpkAbc.AbcReader(current, headerAt);
                var stack = stackReader.U30();
                changes.Add((headerAt, stackReader.Position, u(Math.Max(stack, 2))));
            }

            foreach (var (a, b, v) in changes.OrderByDescending(c => c.A).ThenByDescending(c => c.B))
            {
                data.RemoveRange(a, b - a);
                data.InsertRange(a, v);
            }

            var result = data.ToArray();
            var checkedInfo = UpkAbc.Locate(result);
            if (checkedInfo.End != result.Length)
                throw new UpkFormatException("The patched bytecode failed its structure check.");

            foreach (var (method, body) in info.Bodies)
            {
                var now = checkedInfo.Bodies[method];
                var want = expected.TryGetValue(method, out var changed) ? changed : original.AsSpan(body.At, body.Length).ToArray();
                if (!result.AsSpan(now.At, now.Length).SequenceEqual(want))
                    throw new UpkFormatException("An unrelated game UI method changed; refusing to patch.");
            }

            return result;
        }

        // A tag in the long form (6-byte head).
        private static byte[] LongTag(int kind, byte[] payload)
        {
            var output = new byte[6 + payload.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(0, 2), (ushort)((kind << 6) | 63));
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(2, 4), (uint)payload.Length);
            payload.CopyTo(output, 6);
            return output;
        }

        private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

        // The smallest zlib stream among the compression levels this runtime offers.
        private static byte[] SmallestZlib(ReadOnlySpan<byte> data)
        {
            byte[]? best = null;
            foreach (var level in new[] { CompressionLevel.Optimal, CompressionLevel.SmallestSize, CompressionLevel.Fastest })
            {
                using var buffer = new MemoryStream();
                using (var zlib = new ZLibStream(buffer, level, leaveOpen: true))
                    zlib.Write(data);

                var candidate = buffer.ToArray();
                if (best == null || candidate.Length < best.Length)
                    best = candidate;
            }

            return best!;
        }
    }
}
