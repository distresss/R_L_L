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
