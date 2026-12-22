// RL Launcher - AppLog.cs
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
using System.Text;

namespace RLLauncher
{
    // Plain-text error log next to the launcher (launcher.log). It never throws, and it trims
    // itself, so it can be called from anywhere. "Copy log" in the menu puts the end of it (plus the
    // name changer's own log) on the clipboard, ready to paste into a bug report.
    internal static class AppLog
    {
        private static readonly object Gate = new();
        private const long MaxBytes = 512 * 1024;
        private const int KeepChars = 200_000;

        private static string Folder =>
            Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

        public static string FilePath => Path.Combine(Folder, "launcher.log");

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                {
                    Trim();
                    File.AppendAllText(FilePath,
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
                }
            }
            catch
            {
                // Logging must never get in the way.
            }
        }

        public static void Write(string context, Exception ex) =>
            Write($"{context}: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex}");

        private static void Trim()
        {
            var info = new FileInfo(FilePath);
            if (!info.Exists || info.Length <= MaxBytes)
                return;

            var text = File.ReadAllText(FilePath);
            File.WriteAllText(FilePath, text[^Math.Min(text.Length, KeepChars)..]);
        }

        private static string Tail(string path)
        {
            try
            {
                if (!File.Exists(path))
                    return string.Empty;

                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                var text = reader.ReadToEnd();
                return text.Length <= KeepChars ? text : text[^KeepChars..];
            }
            catch (Exception ex)
            {
                return "(couldn't read: " + ex.Message + ")";
            }
        }

        // Everything someone would want to see when you report a problem.
        public static string BuildReport(string? nameChangerLogPath)
        {
            var report = new StringBuilder();
            report.AppendLine($"RL Launcher {LauncherUpdater.CurrentVersion.ToString(3)} - {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            report.AppendLine($"{Environment.OSVersion} / .NET {Environment.Version}");
            report.AppendLine();

            var main = Tail(FilePath);
            report.AppendLine("--- launcher.log ---");
            report.AppendLine(string.IsNullOrWhiteSpace(main) ? "(no errors logged)" : main.TrimEnd());

            if (!string.IsNullOrEmpty(nameChangerLogPath))
            {
                var nameChanger = Tail(nameChangerLogPath);
                if (!string.IsNullOrWhiteSpace(nameChanger))
                {
                    report.AppendLine();
                    report.AppendLine("--- name-changer.log ---");
                    report.AppendLine(nameChanger.TrimEnd());
                }
            }

            return report.ToString();
        }
    }
}
