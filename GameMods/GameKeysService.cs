// RL Launcher - GameKeysService.cs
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
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace RLLauncher.GameMods
{
    internal sealed class GameKeysResult
    {
        public bool Ok { get; init; }
        public bool Downloaded { get; init; }
        public string Message { get; init; } = string.Empty;
    }

    // Rocket League's package keys are not part of R_L_L. RocketSwap publishes them, signed, at
    // data.rocketswap.dev. This class fetches that signed copy, checks it with the public key
    // compiled into RocketSwap, and keeps it with R_L_L's own Mod manager data. A keys.txt left by
    // RocketSwap in its old folder is imported once, so an existing install keeps working.
    //
    // The keys file is only ever used when it is readable; a failed download never removes a copy
    // the user already has. Messages here never repeat key text.
    internal static class GameKeysService
    {
        private const string KeysHost = "https://data.rocketswap.dev/keys/v1/";
        private const string SignatureHeader = "RocketSwap keys signature v1";
        private const string SignedFileName = "keys.txt";
        private const string SignatureFileName = "keys.txt.sig";
        private const int MaxKeysBytes = 1024 * 1024;
        private const int MaxSignatureBytes = 4096;

        // P-256 public key (X||Y as 128 hex digits) from RocketSwap's UpdateSigningKey.h.
        // A signature from any listed key is accepted, so a rotated key can be added here.
        private static readonly string[] PublicKeys =
        {
            "bee4987087aaa9b254c117b4615334a483f6c28dd872ddd45f20466d6fbbeed0a5" +
            "689f2e052615f9c0590d2b7be85171ce545248de9083c46057a4736e6ab491"
        };

        private static readonly HttpClient Http = CreateClient();
        private static readonly SemaphoreSlim Gate = new(1, 1);
        private static readonly TimeSpan RemoteCheckInterval = TimeSpan.FromMinutes(30);
        private static DateTime _lastRemoteCheckUtc = DateTime.MinValue;

        private static string LocalAppData =>
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        public static string KeysFolder => Path.Combine(LocalAppData, "RLLauncher", "GameMods", "Keys");

        private static string LegacyKeysFolder => Path.Combine(LocalAppData, "RocketSwapRS", "Keys");

        public static string KeysFile => Path.Combine(KeysFolder, SignedFileName);

        public static string SignatureFile => Path.Combine(KeysFolder, SignatureFileName);

        public static bool HaveKeys => File.Exists(KeysFile);

        // Makes sure a usable keys.txt is in place. Network trouble is only an error when there is no
        // usable local copy; otherwise the local copy is used and the message says so.
        public static async Task<GameKeysResult> EnsureAsync(bool forceRemoteCheck = false)
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                TryImportLegacyKeys();
                var local = ReadLocal();
                var remoteDue = forceRemoteCheck || !local.Usable ||
                                DateTime.UtcNow - _lastRemoteCheckUtc >= RemoteCheckInterval;
                if (!remoteDue)
                    return local.Usable
                        ? Success(false, "Package keys are ready.")
                        : Failure(local.Problem);

                var signatureBytes = await TryDownloadAsync(KeysHost + SignatureFileName, MaxSignatureBytes)
                    .ConfigureAwait(false);
                if (signatureBytes == null)
                    return local.Usable
                        ? Success(false, "Using the package keys already on this PC.")
                        : Failure("The package keys couldn't be downloaded. Check your internet connection and try again.");

                if (!TryParseSignature(Encoding.UTF8.GetString(signatureBytes), out var remoteVersion,
                        out var remoteSha256, out var remoteSignature, out _))
                    return local.Usable
                        ? Success(false, "Using the package keys already on this PC.")
                        : Failure("The downloaded package-keys signature is damaged. Try again in a moment.");

                // Trust nothing in the signature file until it is proven to come from RocketSwap.
                if (!VerifySignature(remoteVersion, remoteSha256, remoteSignature))
                    return local.Usable
                        ? Success(false, "Using the package keys already on this PC.")
                        : Failure("The downloaded package-keys signature wasn't signed by RocketSwap, so it was not used.");

                _lastRemoteCheckUtc = DateTime.UtcNow;

                // A local file with the signed hash is already current; keep the signature with it so
                // the next start can check it without the network.
                if (local.Usable && string.Equals(local.Sha256, remoteSha256, StringComparison.Ordinal))
                {
                    if (local.SignatureMissing)
                        TryWrite(SignatureFile, signatureBytes);
                    return Success(false, "Package keys are up to date.");
                }

                // Never replace a newer local copy with an older signed one.
                if (local.Usable && local.Version.Length > 0 &&
                    CompareVersions(remoteVersion, local.Version) < 0)
                    return Success(false, "Package keys are up to date.");

                var keysBytes = await TryDownloadAsync(KeysHost + SignedFileName, MaxKeysBytes)
                    .ConfigureAwait(false);
                if (keysBytes == null)
                    return local.Usable
                        ? Success(false, "Using the package keys already on this PC.")
                        : Failure("The package keys couldn't be downloaded. Check your internet connection and try again.");

                var actualSha256 = Sha256Hex(keysBytes);
                if (!string.Equals(actualSha256, remoteSha256, StringComparison.OrdinalIgnoreCase))
                    return local.Usable
                        ? Success(false, "Using the package keys already on this PC.")
                        : Failure("The downloaded package keys didn't match their signature, so they were not used.");

                try
                {
                    WriteAtomically(KeysFile, keysBytes);
                }
                catch (Exception ex)
                {
                    return Failure("The package keys were downloaded but couldn't be saved: " + ex.Message);
                }

                // The keys are usable without the signature; it is only kept to verify them next time.
                TryWrite(SignatureFile, signatureBytes);
                return Success(true, "Package keys downloaded.");
            }
            catch (Exception ex)
            {
                return Failure("The package keys couldn't be prepared: " + ex.Message);
            }
            finally
            {
                Gate.Release();
            }
        }

        // Copies the keys RocketSwap already downloaded, once. The old folder is left alone so
        // RocketSwap keeps working, and R_L_L never writes there again.
        private static void TryImportLegacyKeys()
        {
            try
            {
                var legacyKeysFile = Path.Combine(LegacyKeysFolder, SignedFileName);
                var legacySignatureFile = Path.Combine(LegacyKeysFolder, SignatureFileName);

                if (File.Exists(KeysFile))
                {
                    if (!File.Exists(SignatureFile) && File.Exists(legacySignatureFile))
                    {
                        Directory.CreateDirectory(KeysFolder);
                        File.Copy(legacySignatureFile, SignatureFile, overwrite: false);
                    }
                    return;
                }

                if (!File.Exists(legacyKeysFile))
                    return;

                Directory.CreateDirectory(KeysFolder);
                File.Copy(legacyKeysFile, KeysFile, overwrite: false);
                if (File.Exists(legacySignatureFile))
                    File.Copy(legacySignatureFile, SignatureFile, overwrite: false);
            }
            catch
            {
                // The keys can always be downloaded again.
            }
        }

        // ---- Local copy -----------------------------------------------------------------------------

        private readonly struct LocalKeys
        {
            public LocalKeys(bool usable, string sha256, string version, bool signatureMissing, string problem)
            {
                Usable = usable;
                Sha256 = sha256;
                Version = version;
                SignatureMissing = signatureMissing;
                Problem = problem;
            }

            public bool Usable { get; }
            public string Sha256 { get; }
            public string Version { get; }
            public bool SignatureMissing { get; }
            public string Problem { get; }
        }

        private static LocalKeys ReadLocal()
        {
            if (!File.Exists(KeysFile))
                return new LocalKeys(false, string.Empty, string.Empty, false,
                    "The package keys aren't on this PC yet.");

            byte[] bytes;
            try
            {
                bytes = ReadAllBytesShared(KeysFile);
            }
            catch (Exception ex)
            {
                return new LocalKeys(false, string.Empty, string.Empty, false,
                    "The package keys couldn't be read: " + ex.Message);
            }

            if (bytes.Length == 0)
                return new LocalKeys(false, string.Empty, string.Empty, false,
                    "The package keys file is empty.");

            var sha256 = Sha256Hex(bytes);
            var signatureMissing = true;
            var version = string.Empty;

            try
            {
                if (File.Exists(SignatureFile))
                {
                    var text = Encoding.UTF8.GetString(ReadAllBytesShared(SignatureFile));
                    if (TryParseSignature(text, out var signedVersion, out var signedSha256,
                            out var signature, out _) &&
                        string.Equals(signedSha256, sha256, StringComparison.Ordinal) &&
                        VerifySignature(signedVersion, signedSha256, signature))
                    {
                        signatureMissing = false;
                        version = signedVersion;
                    }
                }
            }
            catch
            {
                // A damaged .sig only means the copy can't be checked locally; the keys may be fine.
            }

            // keys.txt without a valid signature can still be a hand-placed or older RocketSwap copy.
            // It is used as-is, and the next successful download replaces it with a signed copy.
            return new LocalKeys(true, sha256, version, signatureMissing, string.Empty);
        }

        private static byte[] ReadAllBytesShared(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        // ---- Signature ------------------------------------------------------------------------------

        // The signature layout RocketSwap writes: five lines, the file name, a dotted version, the
        // SHA-256 of keys.txt, and a 128-hex-digit ECDSA P-256 signature over the canonical text.
        private static bool TryParseSignature(string text, out string version, out string sha256,
            out byte[] signature, out string problem)
        {
            version = string.Empty;
            sha256 = string.Empty;
            signature = Array.Empty<byte>();
            problem = string.Empty;

            if (text.Length > MaxSignatureBytes)
            {
                problem = "the signature is too long";
                return false;
            }

            var lines = new List<string>();
            var start = 0;
            while (start <= text.Length)
            {
                var end = text.IndexOf('\n', start);
                var line = end < 0 ? text[start..] : text[start..end];
                if (line.EndsWith('\r'))
                    line = line[..^1];
                lines.Add(line);
                if (end < 0)
                    break;
                start = end + 1;
            }

            while (lines.Count > 0 && lines[^1].Length == 0)
                lines.RemoveAt(lines.Count - 1);

            if (lines.Count != 5 || lines[0] != SignatureHeader)
            {
                problem = "unknown signature header";
                return false;
            }

            if (!TryValue(lines[1], "file", out var file) || file != SignedFileName)
            {
                problem = "the signature names a different file";
                return false;
            }

            if (!TryValue(lines[2], "version", out version) || !IsVersion(version))
            {
                problem = "the signed version isn't valid";
                return false;
            }

            if (!TryValue(lines[3], "sha256", out sha256) || sha256.Length != 64 || !IsHex(sha256))
            {
                problem = "the signed hash isn't valid";
                return false;
            }

            if (!TryValue(lines[4], "signature", out var signatureHex) ||
                signatureHex.Length != 128 || !IsHex(signatureHex))
            {
                problem = "the signature isn't valid";
                return false;
            }

            sha256 = sha256.ToLowerInvariant();
            signature = Convert.FromHexString(signatureHex);
            return true;
        }

        private static bool TryValue(string line, string name, out string value)
        {
            value = string.Empty;
            var prefix = name + ": ";
            if (!line.StartsWith(prefix, StringComparison.Ordinal) || line.Length <= prefix.Length)
                return false;

            value = line[prefix.Length..];
            return true;
        }

        private static bool IsVersion(string text)
        {
            if (text.Length is 0 or > 64 || text[0] == '.' || text[^1] == '.')
                return false;

            var previousWasDot = false;
            foreach (var c in text)
            {
                if (c == '.')
                {
                    if (previousWasDot)
                        return false;
                    previousWasDot = true;
                }
                else
                {
                    if (c is < '0' or > '9')
                        return false;
                    previousWasDot = false;
                }
            }

            return true;
        }

        private static bool IsHex(string text)
        {
            foreach (var c in text)
            {
                if (!Uri.IsHexDigit(c))
                    return false;
            }

            return true;
        }

        private static bool VerifySignature(string version, string sha256, byte[] signature)
        {
            var signedText = Encoding.UTF8.GetBytes(
                SignatureHeader + "\nfile: " + SignedFileName + "\nversion: " + version +
                "\nsha256: " + sha256 + "\n");

            foreach (var keyHex in PublicKeys)
            {
                if (keyHex.Length != 128)
                    continue;

                try
                {
                    var point = Convert.FromHexString(keyHex);
                    var parameters = new ECParameters
                    {
                        Curve = ECCurve.NamedCurves.nistP256,
                        Q = new ECPoint { X = point[..32], Y = point[32..] }
                    };

                    using var ecdsa = ECDsa.Create(parameters);
                    if (ecdsa.VerifyData(signedText, signature, HashAlgorithmName.SHA256,
                            DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                        return true;
                }
                catch
                {
                    // Try the next key.
                }
            }

            return false;
        }

        // Dotted numeric versions: "2026.11.30" < "2026.12.1".
        private static int CompareVersions(string left, string right)
        {
            while (left.Length > 0 || right.Length > 0)
            {
                var (leftPart, leftRest) = TakeVersionPart(left);
                var (rightPart, rightRest) = TakeVersionPart(right);
                left = leftRest;
                right = rightRest;

                leftPart = leftPart.TrimStart('0');
                rightPart = rightPart.TrimStart('0');
                if (leftPart.Length == 0)
                    leftPart = "0";
                if (rightPart.Length == 0)
                    rightPart = "0";

                if (leftPart.Length != rightPart.Length)
                    return leftPart.Length < rightPart.Length ? -1 : 1;

                var order = string.CompareOrdinal(leftPart, rightPart);
                if (order != 0)
                    return order < 0 ? -1 : 1;
            }

            return 0;
        }

        private static (string Part, string Remainder) TakeVersionPart(string text)
        {
            var dot = text.IndexOf('.');
            return dot < 0
                ? (text, string.Empty)
                : (text[..dot], text[(dot + 1)..]);
        }

        // ---- Files ----------------------------------------------------------------------------------

        private static async Task<byte[]?> TryDownloadAsync(string url, int limit)
        {
            try
            {
                using var response = await Http
                    .GetAsync(url, HttpCompletionOption.ResponseHeadersRead)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    return null;

                var contentLength = response.Content.Headers.ContentLength;
                if (contentLength.HasValue && contentLength.Value > limit)
                    return null;

                await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var memory = new MemoryStream();
                var buffer = new byte[16384];
                int read;
                while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    if (memory.Length + read > limit)
                        return null;
                    memory.Write(buffer, 0, read);
                }

                return memory.ToArray();
            }
            catch
            {
                return null;
            }
        }

        private static void TryWrite(string path, byte[] bytes)
        {
            try
            {
                WriteAtomically(path, bytes);
            }
            catch
            {
                // The keys themselves are still usable.
            }
        }

        private static void WriteAtomically(string path, byte[] bytes)
        {
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder))
                Directory.CreateDirectory(folder);

            var tempPath = path + ".rll-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write,
                           FileShare.None))
                {
                    stream.Write(bytes);
                    stream.Flush(true);
                }

                File.Move(tempPath, path, overwrite: true);
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch
                {
                    // Best effort; a leftover temp file is harmless.
                }
            }
        }

        private static string Sha256Hex(byte[] data) =>
            Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("RL-Launcher/1.0");
            return client;
        }

        private static GameKeysResult Success(bool downloaded, string message) =>
            new() { Ok = true, Downloaded = downloaded, Message = message };

        private static GameKeysResult Failure(string message) =>
            new() { Ok = false, Message = message };
    }
}
