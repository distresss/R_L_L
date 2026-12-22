// RL Launcher - NameChangerService.cs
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
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using Titanium.Web.Proxy;
using Titanium.Web.Proxy.EventArguments;
using Titanium.Web.Proxy.Models;

namespace RLLauncher
{
    // Everything the name changer saves lives in %LocalAppData%\RLLauncher\NameChanger
    // (settings, log, the certificate file and the crash-recovery note). It is kept out of the
    // accounts folder on purpose, so none of it can be mistaken for an account file.
    internal sealed class NameChangerSettings
    {
        public bool Enabled { get; set; }

        // The in-game name. It is the same for every launcher account.
        public string Name { get; set; } = string.Empty;

        // Older versions kept one name per account. That list is read once, turned into the single
        // name above, and not written back (a null value is skipped when saving).
        [JsonPropertyName("Names")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? LegacyNames { get; set; }

        public bool NoticeAccepted { get; set; }

        // How long to wait after the proxy is ready before the game is started.
        public int SettleSeconds { get; set; } = 3;

        public static string DataDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RLLauncher", "NameChanger");

        private static string SettingsPath => Path.Combine(DataDirectory, "settings.json");

        public static NameChangerSettings Load()
        {
            var settings = new NameChangerSettings();

            try
            {
                if (File.Exists(SettingsPath))
                    settings = JsonSerializer.Deserialize<NameChangerSettings>(File.ReadAllText(SettingsPath))
                               ?? new NameChangerSettings();
            }
            catch
            {
                // A damaged settings file just means "defaults".
            }

            if (string.IsNullOrWhiteSpace(settings.Name) && settings.LegacyNames != null)
            {
                settings.Name = settings.LegacyNames.Values
                    .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) ?? string.Empty;
            }

            settings.LegacyNames = null;
            return settings;
        }

        public void Save()
        {
            Directory.CreateDirectory(DataDirectory);
            File.WriteAllText(SettingsPath,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    // A small local HTTPS proxy (Titanium.Web.Proxy) that changes the display name in the account
    // lookup answer the game receives from Epic. The matching rules are ported unchanged from the
    // original RL Name Spoofer: same hosts, same JSON shape check, same Windows proxy bypass list.
    // Unlike the original it only runs while it is needed, restores the user's previous Windows
    // proxy settings afterwards, and cleans up after a crash.
    internal sealed class NameChangerService : IDisposable
    {
        public const string CertificateName = "RL Launcher Name Changer";
        private const string CertificateIssuer = "RL Launcher";
        private const string CertificatePassword = "rl-launcher-name-changer";

        private static readonly string[] TargetDomains =
        {
            "epicgames.dev", "epicgames.com", "psyonix.com", "live.psynet.gg"
        };

        // Same bypass list as the original: these hosts skip the proxy, everything else
        // (including the epicgames.dev account lookups) goes through it.
        private const string ProxyOverrideValue = "<local>;*.epicgames.com;*.psyonix.com;*.live.psynet.gg";
        private const string InternetSettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

        private static string DataDir => NameChangerSettings.DataDirectory;
        private static string PfxPath => Path.Combine(DataDir, "rootCert.pfx");
        private static string StatePath => Path.Combine(DataDir, "proxy-state.json");
        private static string LogPath => Path.Combine(DataDir, "name-changer.log");
        public static string LogFilePath => LogPath;

        private ProxyServer? _proxy;
        private string _name = string.Empty;

        // What this instance changed in Windows, kept in memory as well as on disk, so the user's
        // settings can still be put back if the note on disk is missing or unreadable.
        private ProxyState? _applied;

        public bool IsRunning => _proxy != null;

        // True when the last attempt to put the Windows proxy settings back failed, i.e. the
        // internet may be blocked until the user (or "Try again") fixes it.
        public static bool RestoreFailed { get; private set; }

        // ---- Logging ---------------------------------------------------------------------------
        public static void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                File.AppendAllText(LogPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
            }
            catch
            {
                // Logging must never get in the way.
            }
        }

        private static void TrimLog()
        {
            try
            {
                var info = new FileInfo(LogPath);
                if (info.Exists && info.Length > 512 * 1024)
                    info.Delete();
            }
            catch
            {
                // Ignore.
            }
        }

        // ---- Certificate -----------------------------------------------------------------------
        private static ProxyServer CreateProxyServer()
        {
            // Trusting is done explicitly by InstallCertificate (after the user agreed), never
            // implicitly by starting the proxy.
            var proxy = new ProxyServer(CertificateName, CertificateIssuer,
                userTrustRootCertificate: false, machineTrustRootCertificate: false,
                trustRootCertificateAsAdmin: false);
            proxy.CertificateManager.PfxFilePath = PfxPath;
            proxy.CertificateManager.PfxPassword = CertificatePassword;
            proxy.ExceptionFunc = ex => Log("proxy: " + ex.Message);
            return proxy;
        }

        public static bool IsCertificateInstalled()
        {
            try
            {
                using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
                store.Open(OpenFlags.ReadOnly);
                return store.Certificates.Cast<X509Certificate2>().Any(c =>
                    c.Subject.Contains(CertificateName, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }

        // Creates the certificate (once) and asks Windows to trust it for this user.
        // Returns null on success, otherwise a short reason.
        public static string? InstallCertificate()
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                using var proxy = CreateProxyServer();
                var manager = proxy.CertificateManager;

                if (!manager.CreateRootCertificate(true))
                    return "Couldn't create the certificate.";

                manager.TrustRootCertificate(false);

                return IsCertificateInstalled()
                    ? null
                    : "Windows didn't install the certificate (it may have been declined).";
            }
            catch (Exception ex)
            {
                Log("InstallCertificate failed: " + ex.Message);
                return ex.Message;
            }
        }

        // Removes the certificate from the user's stores and deletes its file.
        public static string? RemoveCertificate()
        {
            try
            {
                foreach (var storeName in new[] { StoreName.Root, StoreName.My })
                {
                    using var store = new X509Store(storeName, StoreLocation.CurrentUser);
                    store.Open(OpenFlags.ReadWrite);

                    var matches = store.Certificates.Cast<X509Certificate2>()
                        .Where(c => c.Subject.Contains(CertificateName, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    foreach (var certificate in matches)
                        store.Remove(certificate);
                }

                try { File.Delete(PfxPath); } catch { /* best effort */ }
                return null;
            }
            catch (Exception ex)
            {
                Log("RemoveCertificate failed: " + ex.Message);
                return ex.Message;
            }
        }

        // ---- Start / stop ----------------------------------------------------------------------
        // Returns null when everything is ready, otherwise a short reason it couldn't start.
        public async Task<string?> StartAsync(string name, int settleSeconds)
        {
            if (_proxy != null)
                return null;

            try
            {
                TrimLog();
                if (!RecoverIfNeeded())
                    return "Windows is still set to use an old name changer proxy, and it couldn't be switched off.";

                // Another running launcher still has the Windows proxy switched on. Starting a
                // second one would record ITS proxy as "the user's normal settings" and leave a
                // dead proxy behind afterwards (no internet), so don't.
                var existing = LoadState();
                if (existing is { Active: true } && existing.Pid != Environment.ProcessId)
                    return "Another RL Launcher window is already using the name changer. Close it first.";

                Log($"Starting name changer (name '{name}').");

                if (!IsCertificateInstalled())
                    return "The name changer certificate isn't installed. Open Name changer, turn it off and on again to reinstall it.";

                Directory.CreateDirectory(DataDir);
                _name = name;

                var proxy = CreateProxyServer();
                if (!proxy.CertificateManager.CreateRootCertificate(true))
                {
                    proxy.Dispose();
                    return "Couldn't load the certificate.";
                }

                var port = FindFreePort(8080, 8099);
                if (port == 0)
                {
                    proxy.Dispose();
                    return "No free local port was available (8080-8099).";
                }

                var endPoint = new ExplicitProxyEndPoint(IPAddress.Loopback, port, decryptSsl: true);
                endPoint.BeforeTunnelConnectRequest += OnBeforeTunnelConnectRequest;
                proxy.AddEndPoint(endPoint);
                proxy.BeforeResponse += OnBeforeResponse;

                // false: this class manages the Windows proxy settings itself.
                proxy.Start(changeSystemProxySettings: false);
                _proxy = proxy;

                if (!await WaitUntilListeningAsync(port, TimeSpan.FromSeconds(8)))
                {
                    Stop();
                    return "The local proxy didn't start in time.";
                }

                _applied = SetSystemProxy(port);

                // The launcher was closed while the proxy was still starting up.
                if (_proxy == null)
                {
                    RestoreWithRetry(_applied);
                    _applied = null;
                    return "The name changer was stopped while it was starting.";
                }

                Log($"Windows proxy set to 127.0.0.1:{port}. Waiting {settleSeconds}s before the game starts.");

                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(settleSeconds, 0, 15)));
                return null;
            }
            catch (Exception ex)
            {
                Log("StartAsync failed: " + ex);
                Stop();
                return ex.Message;
            }
        }

        // Returns false when the Windows proxy settings could not be put back.
        public bool Stop()
        {
            var proxy = _proxy;
            _proxy = null;
            var applied = _applied;
            _applied = null;

            // Nothing to undo if this instance never changed the Windows settings. (Another running
            // launcher may own them, and must not be disturbed.) The check also looks at the note on
            // disk, so a half-finished start is still cleaned up.
            var state = LoadState();
            var ownsNote = state is { Active: true } && state.Pid == Environment.ProcessId;
            if (proxy == null && applied == null && !ownsNote)
                return true;

            // Put the Windows settings back FIRST and make sure it worked; the rest can fail quietly.
            var restored = RestoreWithRetry(applied);

            if (proxy != null)
            {
                try
                {
                    proxy.BeforeResponse -= OnBeforeResponse;
                    if (proxy.ProxyRunning)
                        proxy.Stop();
                }
                catch (Exception ex)
                {
                    Log("Stopping the proxy failed: " + ex.Message);
                }

                try
                {
                    proxy.Dispose();
                }
                catch
                {
                    // Ignore.
                }
            }

            Log("Name changer stopped.");
            return restored;
        }

        // "Try again" in the warning card: puts the Windows settings back using the saved note and,
        // if that note is gone, switches off a proxy that still points at the name changer.
        public static bool ForceRestore()
        {
            if (!RestoreWithRetry(null))
                return false;

            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: true);
                if (key != null &&
                    IsOwnProxyAddress(key.GetValue("ProxyServer") as string) &&
                    (key.GetValue("ProxyEnable") as int? ?? 0) != 0)
                {
                    key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                    key.DeleteValue("ProxyServer", throwOnMissingValue: false);
                    NotifyWindowsProxyChanged();
                    Log("Switched off a leftover name changer proxy.");
                }

                RestoreFailed = false;
                return true;
            }
            catch (Exception ex)
            {
                Log("ForceRestore failed: " + ex.Message);
                RestoreFailed = true;
                return false;
            }
        }

        // Last-resort cleanup for the end of the process (normal exit, Windows log-off/shutdown,
        // an unhandled error). Does nothing unless THIS process switched the proxy on.
        public static void EmergencyRestore()
        {
            try
            {
                var state = LoadState();
                if (state is { Active: true } && state.Pid == Environment.ProcessId)
                {
                    Log("Process is ending with the proxy still on. Restoring the Windows proxy settings.");
                    RestoreWithRetry(null);
                }
            }
            catch (Exception ex)
            {
                Log("EmergencyRestore failed: " + ex.Message);
            }
        }

        public void Dispose() => Stop();

        private static int FindFreePort(int first, int last)
        {
            for (var port = first; port <= last; port++)
            {
                try
                {
                    var listener = new TcpListener(IPAddress.Loopback, port);
                    listener.Start();
                    listener.Stop();
                    return port;
                }
                catch (SocketException)
                {
                    // In use, try the next one.
                }
            }

            return 0;
        }

        private static async Task<bool> WaitUntilListeningAsync(int port, TimeSpan timeout)
        {
            var until = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < until)
            {
                try
                {
                    using var client = new TcpClient();
                    await client.ConnectAsync(IPAddress.Loopback, port);
                    return true;
                }
                catch (SocketException)
                {
                    await Task.Delay(150);
                }
            }

            return false;
        }

        // ---- Windows proxy settings ------------------------------------------------------------
        private sealed class ProxyState
        {
            public bool Active { get; set; }
            public int Pid { get; set; }
            public int Port { get; set; }
            public int? PreviousEnable { get; set; }
            public string? PreviousServer { get; set; }
            public string? PreviousOverride { get; set; }
        }

        private static ProxyState? LoadState()
        {
            try
            {
                return File.Exists(StatePath)
                    ? JsonSerializer.Deserialize<ProxyState>(File.ReadAllText(StatePath))
                    : null;
            }
            catch
            {
                return null;
            }
        }

        private static void SaveState(ProxyState state)
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(state));
        }

        private static void DeleteState()
        {
            try { File.Delete(StatePath); } catch { /* best effort */ }
        }

        private static ProxyState SetSystemProxy(int port)
        {
            using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: true)
                            ?? throw new InvalidOperationException("Couldn't open the Windows proxy settings.");

            // Remember what was there first, and write that down BEFORE changing anything,
            // so a crash can always be undone.
            var state = new ProxyState
            {
                Active = true,
                Pid = Environment.ProcessId,
                Port = port,
                PreviousEnable = key.GetValue("ProxyEnable") as int?,
                PreviousServer = key.GetValue("ProxyServer") as string,
                PreviousOverride = key.GetValue("ProxyOverride") as string
            };
            SanitizePrevious(state);
            SaveState(state);

            key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
            key.SetValue("ProxyServer", $"127.0.0.1:{port}", RegistryValueKind.String);
            key.SetValue("ProxyOverride", ProxyOverrideValue, RegistryValueKind.String);

            NotifyWindowsProxyChanged();
            return state;
        }

        // True for a proxy address that looks like one of ours (127.0.0.1 / localhost, port 8080-8099).
        private static bool IsOwnProxyAddress(string? server)
        {
            if (string.IsNullOrWhiteSpace(server))
                return false;

            var text = server.Trim();
            var separator = text.LastIndexOf(':');
            if (separator < 0 || !int.TryParse(text[(separator + 1)..], out var port) || port < 8080 || port > 8099)
                return false;

            var host = text[..separator];
            return host == "127.0.0.1" || host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
        }

        // If the "previous" settings already point at the name changer (left over from an earlier
        // run that never cleaned up), they are not the user's real settings. Restoring them would
        // keep a dead proxy switched on, so use "no proxy" instead.
        private static void SanitizePrevious(ProxyState state)
        {
            if (!IsOwnProxyAddress(state.PreviousServer))
                return;

            state.PreviousEnable = 0;
            state.PreviousServer = null;
            state.PreviousOverride = null;
        }

        // Puts the settings back and checks that it worked, trying a few times.
        private static bool RestoreWithRetry(ProxyState? fallback)
        {
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    RestoreSystemProxy(fallback);
                    RestoreFailed = false;
                    return true;
                }
                catch (Exception ex)
                {
                    Log($"Restoring the Windows proxy failed (attempt {attempt}): {ex.Message}");
                    if (attempt < 3)
                        Thread.Sleep(300);
                }
            }

            RestoreFailed = true;
            return false;
        }

        private static void RestoreSystemProxy(ProxyState? fallback = null)
        {
            // The note on disk is the main source; the copy kept in memory is the backup.
            var state = LoadState();
            if (state is not { Active: true })
                state = fallback;
            if (state is not { Active: true })
                return;

            SanitizePrevious(state);

            using (var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: true))
            {
                if (key == null)
                    throw new InvalidOperationException("Couldn't open the Windows proxy settings.");

                {
                    key.SetValue("ProxyEnable", state.PreviousEnable ?? 0, RegistryValueKind.DWord);

                    if (state.PreviousServer != null)
                        key.SetValue("ProxyServer", state.PreviousServer, RegistryValueKind.String);
                    else
                        key.DeleteValue("ProxyServer", throwOnMissingValue: false);

                    if (state.PreviousOverride != null)
                        key.SetValue("ProxyOverride", state.PreviousOverride, RegistryValueKind.String);
                    else
                        key.DeleteValue("ProxyOverride", throwOnMissingValue: false);

                    // Make sure our proxy really is gone.
                    if (IsOwnProxyAddress(key.GetValue("ProxyServer") as string) &&
                        (key.GetValue("ProxyEnable") as int? ?? 0) != 0)
                    {
                        throw new InvalidOperationException("The proxy setting is still switched on.");
                    }
                }
            }

            NotifyWindowsProxyChanged();
            DeleteState();
            Log("Windows proxy settings restored.");
        }

        // If the launcher was killed or crashed while the proxy was active, put the user's
        // normal proxy settings back (called at startup and before every start).
        // Returns false when the settings needed fixing and it didn't work.
        public static bool RecoverIfNeeded()
        {
            try
            {
                var state = LoadState();
                if (state is not { Active: true })
                    return true;

                // Another running launcher still owns it: leave it alone.
                if (state.Pid != Environment.ProcessId && IsSameProgramRunning(state.Pid))
                    return true;

                Log("A previous session didn't clean up. Restoring the Windows proxy settings.");
                return RestoreWithRetry(null);
            }
            catch (Exception ex)
            {
                Log("RecoverIfNeeded failed: " + ex.Message);
                RestoreFailed = true;
                return false;
            }
        }

        private static bool IsSameProgramRunning(int pid)
        {
            try
            {
                using var other = Process.GetProcessById(pid);
                using var current = Process.GetCurrentProcess();
                return !other.HasExited &&
                       string.Equals(other.ProcessName, current.ProcessName, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        [DllImport("wininet.dll", SetLastError = true)]
        private static extern bool InternetSetOption(IntPtr hInternet, int option, IntPtr buffer, int bufferLength);

        // Tells running programs that the proxy settings changed, so they re-read them.
        private static void NotifyWindowsProxyChanged()
        {
            const int internetOptionSettingsChanged = 39;
            const int internetOptionRefresh = 37;
            InternetSetOption(IntPtr.Zero, internetOptionSettingsChanged, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, internetOptionRefresh, IntPtr.Zero, 0);
        }

        // ---- Proxy events ----------------------------------------------------------------------
        private static bool IsTargetHost(string host)
        {
            foreach (var domain in TargetDomains)
            {
                if (host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                    host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        // Only connections to Epic/Psyonix hosts are opened up; everything else is passed
        // through untouched.
        private Task OnBeforeTunnelConnectRequest(object sender, TunnelConnectSessionEventArgs e)
        {
            e.DecryptSsl = IsTargetHost(e.HttpClient.Request.RequestUri.Host);
            return Task.CompletedTask;
        }

        private async Task OnBeforeResponse(object sender, SessionEventArgs e)
        {
            try
            {
                var host = e.HttpClient.Request.RequestUri.Host;
                if (!IsTargetHost(host))
                    return;

                var contentType = e.HttpClient.Response.ContentType;
                if (contentType == null ||
                    contentType.IndexOf("application/json", StringComparison.OrdinalIgnoreCase) < 0)
                    return;

                var body = await e.GetResponseBodyAsString();
                if (!TryRewriteAccountResponse(body, out var newBody))
                    return;

                e.SetResponseBodyString(newBody);
                Log($"Changed the display name in a response from {host}.");
            }
            catch (Exception ex)
            {
                Log("OnBeforeResponse failed: " + ex.Message);
            }
        }

        // The account lookup answer is a JSON list with exactly one account object that has these
        // keys. If, and only if, it matches, the displayName is replaced.
        private bool TryRewriteAccountResponse(string body, out string newBody)
        {
            newBody = string.Empty;

            JsonNode? root;
            try
            {
                root = JsonNode.Parse(body);
            }
            catch (JsonException)
            {
                return false;
            }

            if (root is not JsonArray list || list.Count != 1 || list[0] is not JsonObject user)
                return false;

            foreach (var key in new[] { "accountId", "displayName", "preferredLanguage", "linkedAccounts", "cabinedMode" })
            {
                if (!user.ContainsKey(key))
                    return false;
            }

            if (user["linkedAccounts"] is not JsonArray)
                return false;

            if (user["cabinedMode"] is not JsonValue cabined || !cabined.TryGetValue<bool>(out _))
                return false;

            if (user["displayName"] is JsonValue current &&
                current.TryGetValue<string>(out var currentName) &&
                string.Equals(currentName, _name, StringComparison.Ordinal))
                return false; // already the wanted name

            user["displayName"] = _name;

            newBody = root.ToJsonString(new JsonSerializerOptions
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            return true;
        }
    }
}
