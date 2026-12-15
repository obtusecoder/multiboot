using System.Runtime.InteropServices;
using MultiBootUSB.Cli;
using MultiBootUSB.Gui;

namespace MultiBootUSB;

static class Program
{
    [DllImport("kernel32.dll")] static extern bool FreeConsole();
    [DllImport("kernel32.dll")] static extern uint GetConsoleProcessList(uint[] list, uint count);

    [STAThread]
    static int Main(string[] args)
    {
        // Checks of the Windows-only parts (used by the build)
        if (args.Length == 1 && args[0] == "--drivertest") return MultiBootUSB.Cli.DriverTest.Run();
        if (args.Length == 1 && args[0] == "--selftest")
            return MultiBootUSB.Cli.SelfTest.Run();

        // Renamed from MultiBoot USB Builder in 0.9.0: bring the saved settings across once
        MultiBootUSB.Core.RegistryStore.MoveFromOldName();

        // Pictures of the window with sample data (used by the build to check the layout)
        if (args.Length == 2 && args[0] == "--ui-screenshot")
            return MainForm.Screenshots(args[1]);

        // Any arguments = command-line mode (run from a command prompt or the GUI's button)
        if (args.Length > 0)
            return CliApp.Run(args);

        // No arguments = GUI. If the console window was opened just for us (the .exe was
        // double-clicked), let it go so only the main window shows.
        if (GetConsoleProcessList(new uint[2], 2) <= 1)
            FreeConsole();

        // Safety net: an unexpected error shows a message instead of closing the app
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ShowError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) ShowError(ex);
        };

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
        return 0;
    }

    static void ShowError(Exception ex)
    {
        string? log = null;
        try
        {
            string text = $"BootHop {MultiBootUSB.Updates.UpdateService.CurrentVersion}\r\n" +
                          $"Windows: {Environment.OSVersion.VersionString}\r\n" +
                          $"Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n\r\nUnexpected error:\r\n{ex}\r\n" +
                          (ex is MultiBootUSB.Core.StepFailedException sf ? "\r\nWhat Windows reported:\r\n" + sf.Details + "\r\n" : "");
            log = MultiBootUSB.Core.LogFiles.Save($"BootHop_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_ERROR.log", text);
        }
        catch { /* still show the message */ }
        try
        {
            MessageBox.Show($"Something went wrong:\n\n{ex.Message}" +
                            (log != null ? $"\n\nDetails are saved here:\n{log}" : ""),
                "BootHop", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { /* nothing more we can do */ }
    }
}
