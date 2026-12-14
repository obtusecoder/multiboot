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
        // Any arguments = command-line mode (run from a command prompt or the GUI's button)
        if (args.Length > 0)
            return CliApp.Run(args);

        // No arguments = GUI. If the console window was opened just for us (the .exe was
        // double-clicked), let it go so only the main window shows.
        if (GetConsoleProcessList(new uint[2], 2) <= 1)
            FreeConsole();

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
        return 0;
    }
}
