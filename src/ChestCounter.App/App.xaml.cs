using System.Runtime.InteropServices;
using System.Windows;

namespace ChestCounter.App;

public partial class App : Application
{
    /// <summary>
    /// Our own taskbar identity. Without it, Windows groups the window by exe path and shows the exe's
    /// cached icon, which can be stale (e.g. the plain icon from a build before the logo was added).
    /// </summary>
    private const string AppUserModelId = "ChestCounter.App";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    /// <summary>
    /// Optional overrides, mainly for testing: --db &lt;file&gt; and --demos &lt;folder&gt;.
    /// </summary>
    public static string? DbPathOverride { get; private set; }
    public static string? DemosOverride { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        // Must happen before the first window is shown.
        SetCurrentProcessExplicitAppUserModelID(AppUserModelId);

        for (var i = 0; i < e.Args.Length - 1; i++)
        {
            if (e.Args[i] == "--db") DbPathOverride = e.Args[i + 1];
            if (e.Args[i] == "--demos") DemosOverride = e.Args[i + 1];
        }

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "Chest Counter — unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        base.OnStartup(e);
    }
}
