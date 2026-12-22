// RL Launcher - LauncherBackup.cs
// Copyright (C) 2026 distresss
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
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RLLauncher
{
    internal sealed record BackupSummary(int Accounts, int CustomFiles, int NameChangerNames);

    internal sealed record RestoreSummary(int Accounts, int CustomFiles, bool NameChangerRestored, string SafetyFolder);

    // One file (.rlbackup) holding everything worth keeping (password-protected when a password is given):
    //   launcher/        the account files and the launcher's settings (the .json files next to the exe)
    //   custom-files/    your custom files (for example the alpha boost .upk files)
    //   name-changer/    the in-game names and options (never the certificate or its key)
    // Not included on purpose: the Epic login Legendary keeps, and the name changer's certificate.
    // With a password the file is encrypted with AES-256-GCM (key from PBKDF2-SHA256); without one it is a
    // plain zip, so anyone holding it can read the saved logins.
    internal static class LauncherBackup
    {
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("RLBK");
        private const byte FormatVersion = 1;
        private const int SaltSize = 16;
        private const int NonceSize = 12;
        private const int TagSize = 16;
        private const int KeySize = 32;
        private const int Iterations = 200_000;

        // ---- What counts as launcher data ---------------------------------------------------------
        private static bool IsLauncherJson(string fileName) =>
            fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
            !fileName.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) &&
            !fileName.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase);

        // Same rule the launcher uses to tell account files from its own files.
        private static bool IsAccountJson(string fileName) =>
            IsLauncherJson(fileName) &&
            !string.Equals(fileName, "config.json", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(fileName, "launcher-settings.json", StringComparison.OrdinalIgnoreCase);

        // ---- Create -------------------------------------------------------------------------------
        public static BackupSummary Create(string appDirectory, string outputPath, string password)
        {
            var accounts = 0;
            var customFiles = 0;
            int nameCount;

            using var zipStream = new MemoryStream();
            using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var file in Directory.EnumerateFiles(appDirectory, "*.json"))
                {
                    var name = Path.GetFileName(file);
                    if (!IsLauncherJson(name))
                        continue;

                    AddFile(zip, "launcher/" + name, file);
                    if (IsAccountJson(name))
                        accounts++;
                }

                var customDirectory = Path.Combine(appDirectory, "custom-files");
                if (Directory.Exists(customDirectory))
                {
                    foreach (var file in Directory.EnumerateFiles(customDirectory, "*", SearchOption.AllDirectories))
                    {
                        var relative = Path.GetRelativePath(customDirectory, file).Replace('\\', '/');
                        AddFile(zip, "custom-files/" + relative, file);
                        if (!relative.Equals("custom-targets.json", StringComparison.OrdinalIgnoreCase))
                            customFiles++;
                    }
                }

                // Only the parts that make sense on another PC: not the "notice accepted" flag.
                var nameChanger = NameChangerSettings.Load();
                nameCount = string.IsNullOrWhiteSpace(nameChanger.Name) ? 0 : 1;
                var nameChangerJson = JsonSerializer.Serialize(new
                {
                    nameChanger.Enabled,
                    nameChanger.Name,
                    nameChanger.SettleSeconds
                }, new JsonSerializerOptions { WriteIndented = true });
                AddBytes(zip, "name-changer/settings.json", Encoding.UTF8.GetBytes(nameChangerJson));
            }

            var zipBytes = zipStream.ToArray();
            File.WriteAllBytes(outputPath, password.Length == 0 ? zipBytes : Encrypt(zipBytes, password));
            return new BackupSummary(accounts, customFiles, nameCount);
        }

        private static void AddFile(ZipArchive zip, string entryName, string path)
        {
            var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using var target = entry.Open();
            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            source.CopyTo(target);
        }

        private static void AddBytes(ZipArchive zip, string entryName, byte[] data)
        {
            var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using var target = entry.Open();
            target.Write(data, 0, data.Length);
        }

        public static bool IsEncrypted(string path)
        {
            using var stream = File.OpenRead(path);
            var header = new byte[Magic.Length];
            return stream.Read(header, 0, header.Length) == header.Length && header.AsSpan().SequenceEqual(Magic);
        }

        private static ZipArchive OpenBackupZip(byte[] plain)
        {
            try
            {
                return new ZipArchive(new MemoryStream(plain), ZipArchiveMode.Read);
            }
            catch (InvalidDataException)
            {
                throw new InvalidDataException("This file isn't an RL Launcher backup.");
            }
        }

        // ---- Restore ------------------------------------------------------------------------------
        // Adds and overwrites; it never deletes anything. Everything that is about to be replaced is
        // copied to a safety folder first. Throws InvalidDataException for a wrong password or a
        // file that isn't a backup.
        public static RestoreSummary Restore(string backupPath, string appDirectory, string password)
        {
            var data = File.ReadAllBytes(backupPath);
            var plain = data.AsSpan(0, Math.Min(Magic.Length, data.Length)).SequenceEqual(Magic)
                ? Decrypt(data, password)
                : data;

            using var zip = OpenBackupZip(plain);

            if (!zip.Entries.Any(e => e.FullName.StartsWith("launcher/", StringComparison.Ordinal) ||
                                      e.FullName.StartsWith("custom-files/", StringComparison.Ordinal) ||
                                      e.FullName.StartsWith("name-changer/", StringComparison.Ordinal)))
                throw new InvalidDataException("This file isn't an RL Launcher backup.");

            var safetyFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RLLauncher", "restore-safety", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            MakeSafetyCopy(appDirectory, safetyFolder);

            var customDirectory = Path.Combine(appDirectory, "custom-files");
            var customRoot = Path.GetFullPath(customDirectory) + Path.DirectorySeparatorChar;

            var accounts = 0;
            var customFiles = 0;
            var nameChangerRestored = false;

            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                if (name.EndsWith('/') || entry.Name.Length == 0)
                    continue;

                if (name.StartsWith("launcher/", StringComparison.Ordinal))
                {
                    var fileName = name["launcher/".Length..];
                    if (fileName.Contains('/') || !IsLauncherJson(fileName))
                        continue;

                    entry.ExtractToFile(Path.Combine(appDirectory, fileName), overwrite: true);
                    if (IsAccountJson(fileName))
                        accounts++;
                }
                else if (name.StartsWith("custom-files/", StringComparison.Ordinal))
                {
                    var relative = name["custom-files/".Length..];
                    var target = Path.GetFullPath(Path.Combine(customDirectory, relative));

                    // Never write outside the custom-files folder.
                    if (!target.StartsWith(customRoot, StringComparison.OrdinalIgnoreCase))
                        continue;

                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    entry.ExtractToFile(target, overwrite: true);
                    if (!relative.Equals("custom-targets.json", StringComparison.OrdinalIgnoreCase))
                        customFiles++;
                }
                else if (name == "name-changer/settings.json")
                {
                    using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                    nameChangerRestored = MergeNameChangerSettings(reader.ReadToEnd());
                }
            }

            return new RestoreSummary(accounts, customFiles, nameChangerRestored, safetyFolder);
        }

        // The names and options come from the backup; whether the notice was accepted (and the
        // certificate installed) stays a per-PC fact and is left alone.
        private static bool MergeNameChangerSettings(string json)
        {
            try
            {
                if (JsonNode.Parse(json) is not JsonObject backup)
                    return false;

                var settings = NameChangerSettings.Load();

                if (backup["Enabled"] is JsonValue enabled && enabled.TryGetValue<bool>(out var enabledValue))
                    settings.Enabled = enabledValue;

                if (backup["SettleSeconds"] is JsonValue settle && settle.TryGetValue<int>(out var seconds))
                    settings.SettleSeconds = Math.Clamp(seconds, 0, 15);

                if (backup["Name"] is JsonValue nameValue && nameValue.TryGetValue<string>(out var inGameName))
                {
                    settings.Name = inGameName;
                }
                else if (backup["Names"] is JsonObject oldNames)
                {
                    // A backup from the version that kept one name per account: use the first one.
                    foreach (var pair in oldNames)
                    {
                        if (pair.Value is JsonValue value && value.TryGetValue<string>(out var oldName) &&
                            !string.IsNullOrWhiteSpace(oldName))
                        {
                            settings.Name = oldName;
                            break;
                        }
                    }
                }

                settings.Save();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void MakeSafetyCopy(string appDirectory, string safetyFolder)
        {
            Directory.CreateDirectory(safetyFolder);

            foreach (var file in Directory.EnumerateFiles(appDirectory, "*.json"))
            {
                var name = Path.GetFileName(file);
                if (IsLauncherJson(name))
                    File.Copy(file, Path.Combine(safetyFolder, name), overwrite: true);
            }

            var customDirectory = Path.Combine(appDirectory, "custom-files");
            if (Directory.Exists(customDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(customDirectory, "*", SearchOption.AllDirectories))
                {
                    var target = Path.Combine(safetyFolder, "custom-files",
                        Path.GetRelativePath(customDirectory, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target, overwrite: true);
                }
            }

            var nameChangerSettings = Path.Combine(NameChangerSettings.DataDirectory, "settings.json");
            if (File.Exists(nameChangerSettings))
            {
                Directory.CreateDirectory(Path.Combine(safetyFolder, "name-changer"));
                File.Copy(nameChangerSettings, Path.Combine(safetyFolder, "name-changer", "settings.json"), overwrite: true);
            }
        }

        // ---- Encryption ---------------------------------------------------------------------------
        // File layout: "RLBK" | version (1 byte) | salt (16) | nonce (12) | tag (16) | ciphertext
        private static byte[] Encrypt(byte[] plain, string password)
        {
            var salt = RandomNumberGenerator.GetBytes(SaltSize);
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);

            var cipher = new byte[plain.Length];
            var tag = new byte[TagSize];
            using (var aes = new AesGcm(key, TagSize))
                aes.Encrypt(nonce, plain, cipher, tag);

            using var output = new MemoryStream();
            output.Write(Magic);
            output.WriteByte(FormatVersion);
            output.Write(salt);
            output.Write(nonce);
            output.Write(tag);
            output.Write(cipher);
            return output.ToArray();
        }

        private static byte[] Decrypt(byte[] data, string password)
        {
            var headerSize = Magic.Length + 1 + SaltSize + NonceSize + TagSize;

            if (data.Length < headerSize ||
                !data.AsSpan(0, Magic.Length).SequenceEqual(Magic) ||
                data[Magic.Length] != FormatVersion)
                throw new InvalidDataException("This file isn't an RL Launcher backup.");

            var offset = Magic.Length + 1;
            var salt = data.AsSpan(offset, SaltSize).ToArray();
            offset += SaltSize;
            var nonce = data.AsSpan(offset, NonceSize).ToArray();
            offset += NonceSize;
            var tag = data.AsSpan(offset, TagSize).ToArray();
            offset += TagSize;
            var cipher = data.AsSpan(offset).ToArray();

            var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);
            var plain = new byte[cipher.Length];

            try
            {
                using var aes = new AesGcm(key, TagSize);
                aes.Decrypt(nonce, cipher, tag, plain);
            }
            catch (CryptographicException)
            {
                throw new InvalidDataException("Wrong password, or the backup file is damaged.");
            }

            return plain;
        }
    }
}
