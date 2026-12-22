// RL Launcher - App.xaml.cs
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

using System.Windows;

namespace RLLauncher;

public partial class App : Application
{
    public App()
    {
        // Safety net: however the launcher ends (normal exit, Windows log-off or shutdown,
        // an unexpected error), make sure the name changer's Windows proxy is switched off.
        // Does nothing unless this process switched it on.
        SessionEnding += (_, _) => NameChangerService.EmergencyRestore();
        DispatcherUnhandledException += (_, e) =>
        {
            AppLog.Write("Unhandled error in the window", e.Exception);
            NameChangerService.EmergencyRestore();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => NameChangerService.EmergencyRestore();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                AppLog.Write("Unhandled error", ex);
            NameChangerService.EmergencyRestore();
        };
    }
}
