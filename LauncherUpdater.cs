// RL Launcher - LauncherUpdater.cs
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

using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace RLLauncher
{
    // Self-update from the GitHub Releases of one repository.
    //
    // To switch it on, set Repository below to "owner/repository". While it is empty the launcher
    // shows no update item and never contacts GitHub.
    //
    // How a release has to look:
    //   - the tag is the version, for example v1.1.0 (it is compared with <Version> in the .csproj)
    //   - one of the release's files is the launcher .exe (the first .exe file is used)
    //   - a file ending in .sha256 holding the exe's SHA-256; the download must match it, or it is
    //     thrown away (a release without one is never installed). release.ps1 makes both files.
    internal static class LauncherUpdater
    {
        public const string Repository = "distresss/R_L_L";

        internal sealed record UpdateInfo(Version Version, string DownloadUrl, string? Sha256Url);

        public static bool IsConfigured => !string.IsNullOrWhiteSpace(Repository);

        public static Version CurrentVersion => Normalize(
            Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0, 0));

        // 1.2 and 1.2.0.0 are the same version.
        private static Version Normalize(Version v) =>
            new(Math.Max(v.Major, 0), Math.Max(v.Minor, 0), Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

        private static HttpClient CreateClient(TimeSpan timeout)
        {
            var client = new HttpClient { Timeout = timeout };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("RLLauncher");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }

        // Returns the newer release, or null when this version is already the latest.
        public static async Task<UpdateInfo?> CheckAsync()
        {
            if (!IsConfigured)
                return null;

            using var http = CreateClient(TimeSpan.FromSeconds(20));
            var json = await http.GetStringAsync($"https://api.github.com/repos/{Repository}/releases/latest");

            if (JsonNode.Parse(json) is not JsonObject release)
                return null;

            var tag = release["tag_name"]?.GetValue<string>()?.Trim().TrimStart('v', 'V');
            if (tag == null || !Version.TryParse(tag, out var parsed))
                return null;

            var latest = Normalize(parsed);
            if (latest <= CurrentVersion)
                return null;

            string? exeUrl = null;
            string? shaUrl = null;

            if (release["assets"] is JsonArray assets)
            {
                foreach (var asset in assets.OfType<JsonObject>())
                {
                    var name = asset["name"]?.GetValue<string>() ?? string.Empty;
                    var url = asset["browser_download_url"]?.GetValue<string>();
                    if (url == null)
                        continue;

                    if (exeUrl == null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        exeUrl = url;
                    else if (shaUrl == null && name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                        shaUrl = url;
                }
            }

            return exeUrl == null ? null : new UpdateInfo(latest, exeUrl, shaUrl);
        }

        // Downloads the new exe, checks it, swaps it in and starts it. Returns null on success
        // (the caller then closes this instance) or a short reason it didn't work. The running
        // exe can't be overwritten but it can be renamed, so: current -> .old, new -> current.
        public static async Task<string?> DownloadAndInstallAsync(UpdateInfo info)
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath))
                return "Couldn't find the launcher's own file.";

            var downloadPath = exePath + ".new";
            var oldPath = exePath + ".old";

            try
            {
                using (var http = CreateClient(TimeSpan.FromMinutes(10)))
                {
                    await using (var source = await http.GetStreamAsync(info.DownloadUrl))
                    await using (var target = File.Create(downloadPath))
                    {
                        await source.CopyToAsync(target);
                    }

                    // A Windows program starts with "MZ" and is not tiny.
                    var downloaded = new FileInfo(downloadPath);
                    var header = new byte[2];
                    await using (var check = File.OpenRead(downloadPath))
                        _ = await check.ReadAsync(header.AsMemory(0, 2));

                    if (downloaded.Length < 1_000_000 || header[0] != (byte)'M' || header[1] != (byte)'Z')
                        return "The downloaded file doesn't look like a valid program.";

                    // Every release must come with its checksum file; without one the download can't be
                    // verified, so it is not installed.
                    if (info.Sha256Url == null)
                        return "This release has no .sha256 checksum file, so it wasn't installed.";

                    {
                        var expectedText = await http.GetStringAsync(info.Sha256Url);
                        var expected = expectedText.Trim().Split(' ', '\t', '\r', '\n')[0];

                        string actual;
                        await using (var stream = File.OpenRead(downloadPath))
                            actual = Convert.ToHexString(await SHA256.HashDataAsync(stream));

                        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                            return "The downloaded file doesn't match its checksum, so it wasn't installed.";
                    }
                }

                if (File.Exists(oldPath))
                    File.Delete(oldPath);

                File.Move(exePath, oldPath);
                try
                {
                    File.Move(downloadPath, exePath);
                }
                catch
                {
                    File.Move(oldPath, exePath); // put the working version back
                    throw;
                }

                Process.Start(new ProcessStartInfo(exePath)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(exePath)!
                });

                return null;
            }
            catch (Exception ex)
            {
                AppLog.Write("DownloadAndInstallAsync", ex);
                return ex.Message;
            }
            finally
            {
                try
                {
                    if (File.Exists(downloadPath))
                        File.Delete(downloadPath);
                }
                catch
                {
                    // Best effort.
                }
            }
        }

        // After an update the previous version stays next to the launcher as "<exe>.old", so it is
        // possible to go back if the new one misbehaves. Only the temporary download is cleaned up.
        public static void CleanUpTemporaryFiles()
        {
            try
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exePath))
                    return;

                var downloadPath = exePath + ".new";
                if (File.Exists(downloadPath))
                    File.Delete(downloadPath);
            }
            catch
            {
                // Still in use or not allowed: try again next time.
            }
        }

        private static string? PreviousVersionPath =>
            Environment.ProcessPath is { Length: > 0 } exe ? exe + ".old" : null;

        public static bool HasPreviousVersion =>
            PreviousVersionPath is { } path && File.Exists(path);

        // "1.0.0" for the kept copy, or empty when it can't be read.
        public static string PreviousVersionText
        {
            get
            {
                try
                {
                    var path = PreviousVersionPath;
                    if (path == null || !File.Exists(path))
                        return string.Empty;

                    var version = FileVersionInfo.GetVersionInfo(path).FileVersion;
                    return Version.TryParse(version, out var parsed) ? parsed.ToString(3) : string.Empty;
                }
                catch
                {
                    return string.Empty;
                }
            }
        }

        // Swaps the running version with the kept previous one and starts it. The version being left
        // becomes the new "previous" copy, so going back and forth works. Returns null on success
        // (the caller then closes this instance) or a short reason it didn't work.
        public static string? RevertToPreviousVersion()
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath))
                return "Couldn't find the launcher's own file.";

            var oldPath = exePath + ".old";
            var swapPath = exePath + ".swap";

            try
            {
                if (!File.Exists(oldPath))
                    return "There is no previous version to go back to.";

                if (File.Exists(swapPath))
                    File.Delete(swapPath);

                File.Move(exePath, swapPath);
                try
                {
                    File.Move(oldPath, exePath);
                }
                catch
                {
                    File.Move(swapPath, exePath); // put the running version back
                    throw;
                }

                try
                {
                    File.Move(swapPath, oldPath);
                }
                catch (Exception ex)
                {
                    AppLog.Write("Couldn't keep the newer version as a copy", ex);
                }

                Process.Start(new ProcessStartInfo(exePath)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(exePath)!
                });

                return null;
            }
            catch (Exception ex)
            {
                AppLog.Write("Going back to the previous version failed", ex);
                return ex.Message;
            }
        }
    }
}
