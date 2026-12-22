// RL Launcher - GameModFileOps.cs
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
using System.Security.Cryptography;

namespace RLLauncher.GameMods
{
    // Low-level file helpers for changing game files safely: hashing, path checks, and writes that
    // are verified before and after the swap. Nothing here knows about the window or the launcher's
    // settings, so it can be tested on its own.
    internal static class GameModFileOps
    {
        private const int BufferSize = 81920;

        // Windows paths ignore case; keep that rule there, and be exact elsewhere (the tests run on Linux).
        public static StringComparison PathComparison =>
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        // ---- Hashing --------------------------------------------------------------------------------
        public static string Sha256Hex(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                BufferSize, FileOptions.SequentialScan);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }

        public static string Sha256Hex(ReadOnlySpan<byte> data) =>
            Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

        // Null when the file is missing or can't be read.
        public static string? TryHash(string path)
        {
            try
            {
                return File.Exists(path) ? Sha256Hex(path) : null;
            }
            catch
            {
                return null;
            }
        }

        public static bool HashEquals(string? a, string? b) =>
            !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
            string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // ---- Paths ----------------------------------------------------------------------------------
        public static string NormalizeDirectory(string path) =>
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

        // True when "child" is the same folder as "parent" or lies inside it.
        public static bool IsInsideOrSame(string parent, string child)
        {
            var p = NormalizeDirectory(parent);
            var c = NormalizeDirectory(child);
            return string.Equals(p, c, PathComparison) ||
                   c.StartsWith(p + Path.DirectorySeparatorChar, PathComparison);
        }

        // Turns a path relative to the game folder into a checked, full path. It refuses anything that
        // isn't a plain relative path (absolute paths, drive letters, "..", odd names) and anything that
        // reaches the file through a symbolic link, junction or other reparse point, so a link can never
        // point a change at a file outside the game folder. The game folder itself may be a link.
        public static bool TryResolveTarget(string installRoot, string relativePath,
            out string normalizedRelative, out string fullPath, out string error)
        {
            normalizedRelative = string.Empty;
            fullPath = string.Empty;
            error = string.Empty;

            if (string.IsNullOrWhiteSpace(relativePath))
            {
                error = "No file path was given.";
                return false;
            }

            var unified = relativePath.Replace('\\', '/');
            if (unified.StartsWith('/') || (unified.Length >= 2 && unified[1] == ':'))
            {
                error = $"\"{relativePath}\" isn't a path inside the game folder (it must be relative).";
                return false;
            }

            var invalid = Path.GetInvalidFileNameChars();
            var segments = unified.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
            {
                error = "No file path was given.";
                return false;
            }

            foreach (var segment in segments)
            {
                if (segment == "." || segment == ".." ||
                    segment.IndexOfAny(invalid) >= 0 ||
                    segment.EndsWith(' ') || segment.EndsWith('.'))
                {
                    error = $"\"{relativePath}\" isn't an allowed path (\"{segment}\").";
                    return false;
                }
            }

            string root;
            try
            {
                root = NormalizeDirectory(installRoot);
            }
            catch (Exception ex)
            {
                error = "The game folder path isn't valid: " + ex.Message;
                return false;
            }

            if (!Directory.Exists(root))
            {
                error = "The game folder doesn't exist: " + root;
                return false;
            }

            var full = Path.GetFullPath(Path.Combine(root, string.Join(Path.DirectorySeparatorChar, segments)));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, PathComparison))
            {
                error = $"\"{relativePath}\" would leave the game folder.";
                return false;
            }

            // Every part of the path that already exists must be a real folder or file, not a link.
            var current = root;
            foreach (var segment in segments)
            {
                current = Path.Combine(current, segment);
                FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);

                if ((int)info.Attributes == -1)
                    break; // doesn't exist yet, so it can't be a link

                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget != null)
                {
                    error = $"\"{relativePath}\" goes through a link or reparse point ({current}); refusing to touch it.";
                    return false;
                }
            }

            normalizedRelative = string.Join('/', segments);
            fullPath = full;
            return true;
        }

        // ---- Verified write -------------------------------------------------------------------------
        // Copies sourcePath over destinationPath so that the destination is never half-written:
        //   1. copy into a temporary file in the same folder, hashing as it goes
        //   2. check the copy hashes to expectedSha256, and read it back from disk to check again
        //   3. swap it in (File.Replace when the destination exists, otherwise a move)
        //   4. hash the destination and check it once more
        // Returns true only after step 4 passes. On false the destination may still hold its old content,
        // or, only if step 4 fails, something unexpected; the caller must look at the file afterwards.
        public static bool TryWriteVerified(string sourcePath, string destinationPath,
            string expectedSha256, out string error)
        {
            error = string.Empty;
            var tempPath = destinationPath + ".rllmod-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";

            try
            {
                string copiedHash;
                using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                           BufferSize, FileOptions.SequentialScan))
                using (var temp = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                           BufferSize, FileOptions.WriteThrough))
                using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    var buffer = new byte[BufferSize];
                    int read;
                    while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        hasher.AppendData(buffer, 0, read);
                        temp.Write(buffer, 0, read);
                    }

                    temp.Flush(true);
                    copiedHash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
                }

                if (!HashEquals(copiedHash, expectedSha256))
                {
                    error = "The source file changed while it was being copied (or isn't the expected file).";
                    return false;
                }

                if (!HashEquals(Sha256Hex(tempPath), expectedSha256))
                {
                    error = "The temporary copy didn't read back correctly.";
                    return false;
                }

                if (File.Exists(destinationPath))
                    File.Replace(tempPath, destinationPath, null);
                else
                    File.Move(tempPath, destinationPath);

                if (!HashEquals(Sha256Hex(destinationPath), expectedSha256))
                {
                    error = "The file didn't verify after it was written.";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                TryDelete(tempPath);
            }
        }

        public static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Best effort; a leftover temp file is cleaned up by recovery.
            }
        }

        // Removes leftover temporary files from an interrupted write (only our own ".rllmod-*.tmp" names).
        public static void CleanupTempFiles(string directory, string filePrefix)
        {
            try
            {
                if (!Directory.Exists(directory))
                    return;

                foreach (var leftover in Directory.EnumerateFiles(directory, filePrefix + ".rllmod-*.tmp"))
                    TryDelete(leftover);
            }
            catch
            {
                // Best effort.
            }
        }
    }
}
