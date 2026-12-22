// RL Launcher - OfficialStock.cs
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
using System.Security.Cryptography;
using System.Text;

namespace RLLauncher.GameMods
{
    // Reads the official file manifests kept by Legendary and the Epic Games Launcher. Every manifest
    // lists the SHA-256 of each file in a shipped game build, so a matching hash proves a game file is
    // an untouched stock file even after a game update changed it and R_L_L's built-in list is stale.
    //
    // Only manifests whose app is Rocket League (Sugar) are trusted. Anything malformed or unreadable is
    // ignored, so a bad manifest can never make a modified file look like a stock one.
    internal static class OfficialStock
    {
        private const uint ManifestMagic = 0x44BEC00C;
        private const int HeaderSize = 41;
        private const int Sha256Size = 32;

        private static readonly object CacheGate = new();
        private static readonly Dictionary<string, CachedManifest> Cache =
            new(StringComparer.OrdinalIgnoreCase);

        private sealed record ManifestContents(string AppName, string BuildVersion,
            Dictionary<string, string> Files);

        private sealed record CachedManifest(long Length, long LastWriteUtcTicks,
            ManifestContents? Contents);

        // True when any official Rocket League manifest on this machine lists this exact SHA-256 for
        // this game file path.
        public static bool Matches(string installRoot, string relativePath, string? sha256)
        {
            if (string.IsNullOrWhiteSpace(installRoot) ||
                string.IsNullOrWhiteSpace(relativePath) ||
                string.IsNullOrWhiteSpace(sha256))
                return false;

            var target = NormalizeName(relativePath);
            if (target.Length == 0)
                return false;

            foreach (var manifestPath in EnumerateManifests(installRoot))
            {
                var files = TryLoad(manifestPath)?.Files;
                if (files != null &&
                    files.TryGetValue(target, out var officialHash) &&
                    string.Equals(officialHash, sha256, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        // For tests and for checking a single known manifest path.
        internal static bool MatchesManifest(string manifestPath, string relativePath, string? sha256)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || string.IsNullOrWhiteSpace(sha256))
                return false;
            var files = TryLoad(manifestPath)?.Files;
            return files != null &&
                   files.TryGetValue(NormalizeName(relativePath), out var officialHash) &&
                   string.Equals(officialHash, sha256, StringComparison.OrdinalIgnoreCase);
        }

        // The app name and build version a manifest belongs to. Used before copying an Epic manifest
        // into Legendary's folder, so Legendary never receives a file for the wrong build.
        internal static bool TryReadBuildInfo(string manifestPath, out string appName, out string buildVersion)
        {
            appName = string.Empty;
            buildVersion = string.Empty;
            var contents = TryLoad(manifestPath);
            if (contents == null)
                return false;

            appName = contents.AppName;
            buildVersion = contents.BuildVersion;
            return true;
        }

        private static IEnumerable<string> EnumerateManifests(string installRoot)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();

            void AddFolder(string? folder)
            {
                if (string.IsNullOrWhiteSpace(folder))
                    return;
                try
                {
                    if (!Directory.Exists(folder))
                        return;
                    foreach (var file in Directory.EnumerateFiles(folder, "*.manifest"))
                    {
                        var full = Path.GetFullPath(file);
                        if (seen.Add(full))
                            result.Add(full);
                    }
                }
                catch
                {
                    // A missing or unreadable folder just means no extra manifests from there.
                }
            }

            try
            {
                AddFolder(Path.Combine(Path.GetFullPath(installRoot), ".egstore"));
            }
            catch
            {
                // The install root itself can't be resolved; no manifest from there.
            }

            try
            {
                var legendaryConfig = Environment.GetEnvironmentVariable("LEGENDARY_CONFIG_PATH");
                if (!string.IsNullOrWhiteSpace(legendaryConfig))
                    AddFolder(Path.Combine(legendaryConfig.Trim().Trim('"'), "manifests"));
            }
            catch
            {
                // Ignore a bad environment variable.
            }

            try
            {
                var launcherDirectory = Path.GetDirectoryName(Environment.ProcessPath)
                                        ?? AppContext.BaseDirectory;
                AddFolder(Path.Combine(launcherDirectory, "legendary-config", "manifests"));
            }
            catch
            {
                // No launcher-relative manifests.
            }

            try
            {
                var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(userProfile))
                    AddFolder(Path.Combine(userProfile, ".config", "legendary", "manifests"));
            }
            catch
            {
                // No per-user Legendary config.
            }

            return result;
        }

        private static ManifestContents? TryLoad(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                    return null;
                var length = info.Length;
                var ticks = info.LastWriteTimeUtc.Ticks;

                lock (CacheGate)
                {
                    if (Cache.TryGetValue(path, out var cached) &&
                        cached.Length == length &&
                        cached.LastWriteUtcTicks == ticks)
                        return cached.Contents;
                }

                ManifestContents? contents;
                try
                {
                    contents = Parse(File.ReadAllBytes(path));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                               InvalidDataException or ArgumentException or
                                               OverflowException or NotSupportedException)
                {
                    contents = null;
                }

                lock (CacheGate)
                    Cache[path] = new CachedManifest(length, ticks, contents);
                return contents;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                           ArgumentException or NotSupportedException)
            {
                return null;
            }
        }

        private static ManifestContents? Parse(byte[] raw)
        {
            if (raw.Length < HeaderSize)
                return null;

            if (BinaryPrimitives.ReadUInt32LittleEndian(raw) != ManifestMagic)
                return null;

            var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4));
            var uncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(8));
            var compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(12));
            var storedAs = raw[36];
            var version = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(37));

            // Version 22+ adds a secret GUID and tag inside the header; the header still records its
            // own size, so the body always starts there.
            if (version >= 22 && headerSize < HeaderSize + 32)
                return null;
            if (headerSize < HeaderSize || headerSize > raw.Length)
                return null;
            if (compressedSize > raw.Length - headerSize)
                return null;
            if (uncompressedSize > 256u * 1024u * 1024u)
                return null;

            byte[] body;
            if ((storedAs & 1) != 0)
            {
                using var input = new MemoryStream(raw, (int)headerSize, (int)compressedSize, writable: false);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream((int)uncompressedSize);
                zlib.CopyTo(output);
                body = output.ToArray();
            }
            else
            {
                body = new byte[compressedSize];
                Buffer.BlockCopy(raw, (int)headerSize, body, 0, (int)compressedSize);
            }

            if (body.Length != uncompressedSize)
                return null;

            var bodySha1 = SHA1.HashData(body);
            if (!bodySha1.AsSpan().SequenceEqual(raw.AsSpan(16, 20)))
                return null;

            return ParseBody(body);
        }

        private static ManifestContents? ParseBody(byte[] body)
        {
            int pos = 0;

            var metaStart = pos;
            var metaSize = ReadU32(body, ref pos);
            if (metaSize < 9)
                return null;
            var metaEnd = CheckedEnd(body.Length, metaStart, metaSize);
            if (metaEnd < 0)
                return null;

            var dataVersion = ReadByte(body, ref pos);
            ReadU32(body, ref pos); // feature level
            ReadByte(body, ref pos); // is file data
            ReadU32(body, ref pos); // app id
            var appName = ReadFString(body, ref pos);
            var buildVersion = ReadFString(body, ref pos);
            ReadFString(body, ref pos); // launch exe
            ReadFString(body, ref pos); // launch command

            var prereqCount = ReadU32(body, ref pos);
            if (prereqCount > 1_000_000)
                return null;
            for (var i = 0u; i < prereqCount; i++)
                ReadFString(body, ref pos);
            ReadFString(body, ref pos); // prereq name
            ReadFString(body, ref pos); // prereq path
            ReadFString(body, ref pos); // prereq args

            if (dataVersion >= 1)
                ReadFString(body, ref pos); // build id
            if (dataVersion >= 2)
            {
                ReadFString(body, ref pos); // uninstall action path
                ReadFString(body, ref pos); // uninstall action args
            }

            if (pos > metaEnd)
                return null;
            pos = metaEnd;

            // Only Rocket League manifests may vouch for Rocket League files.
            if (!appName.StartsWith("Sugar", StringComparison.OrdinalIgnoreCase))
                return null;

            var cdlStart = pos;
            var cdlSize = ReadU32(body, ref pos);
            if (cdlSize < 9)
                return null;
            var cdlEnd = CheckedEnd(body.Length, cdlStart, cdlSize);
            if (cdlEnd < 0)
                return null;
            pos = cdlEnd;

            var fmlStart = pos;
            var fmlSize = ReadU32(body, ref pos);
            if (fmlSize < 9)
                return null;
            var fmlEnd = CheckedEnd(body.Length, fmlStart, fmlSize);
            if (fmlEnd < 0)
                return null;

            var fmlVersion = ReadByte(body, ref pos);
            var fileCount = ReadU32(body, ref pos);
            if (fileCount > 2_000_000 || (long)fileCount > fmlEnd - pos)
                return null;

            var names = new string[fileCount];
            for (var i = 0u; i < fileCount; i++)
                names[i] = ReadFString(body, ref pos);

            for (var i = 0u; i < fileCount; i++)
                ReadFString(body, ref pos); // symlink target

            Skip(body, ref pos, checked((long)fileCount * 20), fmlEnd); // per-file SHA-1
            Skip(body, ref pos, fileCount, fmlEnd); // flags

            for (var i = 0u; i < fileCount; i++)
            {
                var tagCount = ReadU32(body, ref pos);
                if (tagCount > 1_000_000 || (long)tagCount > fmlEnd - pos)
                    return null;
                for (var j = 0u; j < tagCount; j++)
                    ReadFString(body, ref pos);
            }

            for (var i = 0u; i < fileCount; i++)
            {
                var partCount = ReadU32(body, ref pos);
                if (partCount > 1_000_000 || (long)partCount > fmlEnd - pos)
                    return null;
                for (var j = 0u; j < partCount; j++)
                {
                    var partSize = ReadU32(body, ref pos);
                    if (partSize < 4)
                        return null;
                    Skip(body, ref pos, partSize - 4u, fmlEnd);
                }
            }

            if (fmlVersion >= 1)
            {
                for (var i = 0u; i < fileCount; i++)
                {
                    var hasMd5 = ReadU32(body, ref pos);
                    if (hasMd5 != 0)
                        Skip(body, ref pos, 16, fmlEnd);
                }

                for (var i = 0u; i < fileCount; i++)
                    ReadFString(body, ref pos); // MIME type
            }

            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (fmlVersion >= 2)
            {
                for (var i = 0u; i < fileCount; i++)
                {
                    if (fmlEnd - pos < Sha256Size)
                        return null;
                    var hash = Convert.ToHexString(body, pos, Sha256Size).ToLowerInvariant();
                    pos += Sha256Size;
                    var name = NormalizeName(names[i]);
                    if (name.Length != 0)
                        files[name] = hash;
                }
            }

            if (fmlVersion >= 2 ? pos != fmlEnd : pos > fmlEnd)
                return null;

            return new ManifestContents(appName, buildVersion, files);
        }

        private static string NormalizeName(string path) =>
            path.Replace('\\', '/').TrimStart('/');

        private static int CheckedEnd(int totalLength, int start, long size)
        {
            var end = start + size;
            if (end < start || end > totalLength)
                return -1;
            return (int)end;
        }

        private static byte ReadByte(byte[] data, ref int pos)
        {
            if (pos < 0 || pos >= data.Length)
                throw new InvalidDataException("Manifest ended unexpectedly.");
            return data[pos++];
        }

        private static uint ReadU32(byte[] data, ref int pos)
        {
            if (pos < 0 || data.Length - pos < 4)
                throw new InvalidDataException("Manifest ended unexpectedly.");
            var value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos));
            pos += 4;
            return value;
        }

        private static string ReadFString(byte[] data, ref int pos)
        {
            if (pos < 0 || data.Length - pos < 4)
                throw new InvalidDataException("Manifest ended unexpectedly.");
            var length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos));
            pos += 4;
            if (length == 0)
                return string.Empty;

            if (length > 0)
            {
                if (length > data.Length - pos)
                    throw new InvalidDataException("Manifest string is out of bounds.");
                var value = Encoding.ASCII.GetString(data, pos, length - 1);
                pos += length;
                return value;
            }

            var byteCount = (long)(-(long)length) * 2;
            if (byteCount < 2 || byteCount > data.Length - pos)
                throw new InvalidDataException("Manifest string is out of bounds.");
            var wide = Encoding.Unicode.GetString(data, pos, (int)byteCount - 2);
            pos += (int)byteCount;
            return wide;
        }

        private static void Skip(byte[] data, ref int pos, long count, int limit)
        {
            if (count < 0 || pos > limit || count > limit - pos)
                throw new InvalidDataException("Manifest block is out of bounds.");
            pos += (int)count;
        }
    }
}
