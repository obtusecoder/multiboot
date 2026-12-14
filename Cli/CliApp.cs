using MultiBootUSB.Core;

namespace MultiBootUSB.Cli;

/// <summary>
/// Command-line version. Usage:
///   MultiBootUSB --list
///   MultiBootUSB --disk 2 --iso "C:\ISOs\Win11.iso" --iso "C:\ISOs\ubuntu.iso" [--yes]
/// </summary>
public static class CliApp
{
    const string Help = @"MultiBoot USB Builder - command line

  MultiBootUSB --list
      Show USB drives that can be used.

  MultiBootUSB --disk <number> --iso <file.iso> [--iso <file.iso> ...] [--yes]
      Wipe the USB drive and build the multi-boot stick.
      ISOs appear in the boot menu in the order given.
      --yes skips the ""type YES to continue"" question.

  MultiBootUSB --help
      Show this help.

  Running MultiBootUSB with no options opens the window instead.
";

    public static int Run(string[] args)
    {
        try
        {
            if (Has(args, "--help") || Has(args, "-h") || Has(args, "/?") || Has(args, "--cli") && args.Length == 1)
            {
                Console.WriteLine(Help);
                return 0;
            }
            if (Has(args, "--list"))
                return ListDisks();

            int? diskNo = null;
            var isoPaths = new List<string>();
            bool yes = false;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i].ToLowerInvariant())
                {
                    case "--disk":
                        if (i + 1 >= args.Length || !int.TryParse(args[++i], out int n))
                            return Fail("--disk needs a disk number (see --list).");
                        diskNo = n;
                        break;
                    case "--iso":
                        if (i + 1 >= args.Length) return Fail("--iso needs a file path.");
                        isoPaths.Add(Path.GetFullPath(args[++i]));
                        break;
                    case "--yes":
                        yes = true;
                        break;
                    case "--cli":
                        break;
                    default:
                        return Fail($"Unknown option: {args[i]}\n\n{Help}");
                }
            }

            if (diskNo == null) return Fail("Choose a USB drive with --disk (see --list).");
            if (isoPaths.Count == 0) return Fail("Add at least one ISO with --iso.");

            var disk = DiskService.ListUsbDisks().FirstOrDefault(d => d.Number == diskNo);
            if (disk == null) return Fail($"Disk {diskNo} is not a USB drive that can be used (see --list).");

            var isos = new List<IsoImage>();
            foreach (var path in isoPaths)
            {
                if (!File.Exists(path)) return Fail($"File not found: {path}");
                Console.WriteLine($"Checking {Path.GetFileName(path)}...");
                var iso = IsoService.Analyse(path);
                Console.WriteLine($"    {iso.TypeText}, {Format.Size(iso.ContentBytes)}" +
                                  (iso.NeedsWimSplit ? ", install.wim will be split" : ""));
                isos.Add(iso);
            }

            var problems = Builder.Validate(disk, isos);
            if (problems.Count > 0) return Fail(string.Join("\n", problems));

            Console.WriteLine();
            Console.WriteLine($"Target: {disk}");
            Console.WriteLine($"Space needed: {Format.Size(Builder.RequiredBytes(isos))}");
            Console.WriteLine("Boot menu:");
            for (int i = 0; i < isos.Count; i++) Console.WriteLine($"  {i + 1}. {isos[i].MenuName}");
            Console.WriteLine();

            if (!yes)
            {
                Console.Write($"EVERYTHING on {disk} will be erased. Type YES to continue: ");
                if (Console.ReadLine()?.Trim() != "YES")
                {
                    Console.WriteLine("Cancelled. Nothing was changed.");
                    return 1;
                }
            }

            var builder = new Builder();
            builder.Log += Console.WriteLine;
            int last = -1;
            builder.Progress += p =>
            {
                if (p / 10 != last / 10) Console.WriteLine($"    {p}%");
                last = p;
            };
            builder.Build(disk, isos);
            return 0;
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    static int ListDisks()
    {
        var disks = DiskService.ListUsbDisks();
        if (disks.Count == 0)
        {
            Console.WriteLine("No USB drives found.");
            return 1;
        }
        foreach (var d in disks) Console.WriteLine(d);
        return 0;
    }

    static bool Has(string[] args, string flag) =>
        args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

    static int Fail(string msg)
    {
        Console.Error.WriteLine("Error: " + msg);
        return 1;
    }
}
