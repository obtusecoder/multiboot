using MultiBootUSB.Core;

namespace MultiBootUSB.Cli;

/// <summary>Command-line version. Run with --help for the options.</summary>
public static class CliApp
{
    const string Help = @"MultiBoot USB Builder - command line

  MultiBootUSB --list
      Show USB drives that can be used.

  MultiBootUSB --disk <n> --show
      Show what's on a MultiBoot stick, with each entry's number.

  MultiBootUSB --disk <n> --check
      Read everything on the stick back and compare it with what was written.

  MultiBootUSB --disk <n> --update-boot
      Rewrite only the stick's boot menu and boot files with this version's.
      No ISO is touched.

  New stick (erases the whole drive):
  MultiBootUSB --disk <n> --new --add <file.iso> [--add <file.iso> ...] [options]

  Change an existing stick (only what you change is touched):
  MultiBootUSB --disk <n> [changes] [options]

  Changes (entry numbers are the ones --show lists):
      --add <file.iso>            add an ISO (uses free space on the stick)
      --remove <entry>            remove an entry and its partition
      --replace <entry> <file.iso>   swap in another ISO (e.g. a newer version)
      --rename <entry> ""<name>""   change an entry's menu name

  After --add or --replace:
      --sha256 <hash>             the ISO's expected SHA-256
      --name ""<name>""             menu name (default: the ISO's file name)
      --auto-setup                Windows: automatic setup (local account, skip hardware checks,
                                  UK region, skip privacy questions, no automatic BitLocker)
      --account <name>            Windows: create this local account (password set at first sign-in)
      --computer-name <name>      Windows: computer name
      --edition <home|pro>        Windows: install this edition without asking
      --drivers <folder>          Windows: add the drivers in this folder to Setup (repeatable)
      --folder ""<name>""           boot menu folder for it (e.g. ""Windows"", ""Client tools"")
      --persist <GB|none>         Ubuntu-type ISOs: keep files between starts, in a partition of this
                                  size (1 GB or more). The menu then has ""keeps your files"" and
                                  ""fresh (to install)"" lines. Only one entry can keep files.
      --editions <list>           Windows ISOs with a large install.esd: editions to keep,
                                  e.g. ""Home,Pro"" or ""all"" (default: Home and Pro)

  Menu options (positions count the menu AFTER the changes above):
      --move <entry> <position>   move an existing entry
      --default <position>        entry that starts by default
      --timeout <seconds|off>     countdown before the default starts (off = wait)
      --title ""<text>""            title at the top of the boot menu
      --set-folder <entry> ""<name>""  put an entry in a boot menu folder ("""" = none)
      --persist-entry <entry> <GB|none>   Ubuntu-type entry: saved files (see --persist)
      --remove-other              remove partitions this app didn't make (Ubuntu makes one by itself
                                  when started from a stick written by 0.4.2 or earlier)
      --tools <GB|none|max>       tools partition (exFAT, at the end of the stick, keeps its drive
                                  letter): its size in GB, none to remove it, or max for all the
                                  space the ISOs leave. Files on an existing one are moved via
                                  this PC and checked when it's resized.

  Other jobs:
  MultiBootUSB --disk <n> --clone-to <m> [--leave-out 2,5]
      Copy the whole stick (ISOs, menu, tools files, saved files) to disk m, erasing it.
  MultiBootUSB --disk <n> --test-capacity
      Check the drive really holds its size (fake drives don't). ERASES the drive.
  MultiBootUSB --disk <n> --report [file.html]
      Save a printable page of what's on the stick.
  MultiBootUSB --disk <n> --check-newer
      List newer releases of the Ubuntu, Mint, Fedora and Debian ISOs on the stick.

  --yes        don't ask ""type YES to continue""
  Ctrl+C       while building: stop at the next safe point (finished ISOs stay on the stick)
  --help       show this help

  An ISO's SHA-256 is also read from a checksum file next to it (.sha256, SHA256SUMS,
  *CHECKSUM). Running MultiBootUSB with no options opens the window instead.
";

    record AddOp(string Path)
    {
        public string? Hash; public string? Name; public string? Editions;
        public bool AutoSetup; public string? Account; public string? ComputerName; public string? Edition;
        public List<string> Drivers = new();
        public string? Persist;
        public string? Folder;
    }

    public static int Run(string[] args)
    {
        try
        {
            if (args.Length == 0 || Has(args, "--help") || Has(args, "-h") || Has(args, "/?")
                || (Has(args, "--cli") && args.Length == 1))
            {
                Console.WriteLine(Help);
                return 0;
            }
            if (Has(args, "--list")) return ListDisks();

            int? diskNo = null;
            bool fresh = false, show = false, yes = false, updateBoot = false, check = false;
            string? title = null, tools = null;
            bool removeOther = false, testCapacity = false, checkNewer = false;
            int? cloneTo = null;
            string? reportFile = null;
            var leaveOut = new List<int>();
            var setFolders = new List<(int Entry, string Name)>();
            var persistEntries = new List<(int Entry, string Size)>();
            var adds = new List<AddOp>();
            var removes = new List<int>();
            var replaces = new List<(int Entry, AddOp Op)>();
            var renames = new List<(int Entry, string Name)>();
            var moves = new List<(int Entry, int Pos)>();
            int? defaultPos = null;
            string? timeout = null;
            AddOp? lastIso = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                string Next(string what) => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs {what}.");
                int NextInt(string what) => int.TryParse(Next(what), out int n) ? n : throw new ArgumentException($"{a} needs {what}.");

                switch (a)
                {
                    case "--disk": diskNo = NextInt("a disk number (see --list)"); break;
                    case "--new": fresh = true; break;
                    case "--show": show = true; break;
                    case "--update-boot": updateBoot = true; break;
                    case "--check": check = true; break;
                    case "--title": title = Next("a title"); break;
                    case "--tools": tools = Next("a size in GB, none or max"); break;
                    case "--yes": yes = true; break;
                    case "--cli": break;
                    case "--add":
                    case "--iso":
                        adds.Add(lastIso = new AddOp(Path.GetFullPath(Next("an ISO file"))));
                        break;
                    case "--remove": removes.Add(NextInt("an entry number")); break;
                    case "--replace":
                    {
                        int n = NextInt("an entry number and an ISO file");
                        replaces.Add((n, lastIso = new AddOp(Path.GetFullPath(Next("an ISO file")))));
                        break;
                    }
                    case "--rename": { int n = NextInt("an entry number"); renames.Add((n, Next("a name"))); break; }
                    case "--sha256":
                        if (lastIso == null) throw new ArgumentException("--sha256 must come after --add or --replace.");
                        lastIso.Hash = HashService.Normalise(Next("a hash"))
                                       ?? throw new ArgumentException("That doesn't look like a SHA-256 (64 hex characters).");
                        break;
                    case "--name":
                        if (lastIso == null) throw new ArgumentException("--name must come after --add or --replace.");
                        lastIso.Name = Next("a name");
                        break;
                    case "--auto-setup":
                        (lastIso ?? throw new ArgumentException("--auto-setup must come after --add or --replace.")).AutoSetup = true;
                        break;
                    case "--account":
                        (lastIso ?? throw new ArgumentException("--account must come after --add or --replace.")).Account = Next("an account name");
                        break;
                    case "--computer-name":
                        (lastIso ?? throw new ArgumentException("--computer-name must come after --add or --replace.")).ComputerName = Next("a computer name");
                        break;
                    case "--edition":
                        (lastIso ?? throw new ArgumentException("--edition must come after --add or --replace.")).Edition = Next("home or pro");
                        break;
                    case "--drivers":
                        (lastIso ?? throw new ArgumentException("--drivers must come after --add or --replace.")).Drivers.Add(Path.GetFullPath(Next("a folder")));
                        break;
                    case "--editions":
                        if (lastIso == null) throw new ArgumentException("--editions must come after --add or --replace.");
                        lastIso.Editions = Next("a list of editions, e.g. \"Home,Pro\"");
                        break;
                    case "--persist":
                        (lastIso ?? throw new ArgumentException("--persist must come after --add or --replace (or use --persist-entry).")).Persist = Next("a size in GB or none");
                        break;
                    case "--persist-entry": { int n = NextInt("an entry number"); persistEntries.Add((n, Next("a size in GB or none"))); break; }
                    case "--remove-other": removeOther = true; break;
                    case "--folder":
                        (lastIso ?? throw new ArgumentException("--folder must come after --add or --replace (or use --set-folder).")).Folder = Next("a folder name");
                        break;
                    case "--set-folder": { int n = NextInt("an entry number"); setFolders.Add((n, Next("a folder name (\"\" for none)"))); break; }
                    case "--clone-to": cloneTo = NextInt("the disk number to copy to"); break;
                    case "--leave-out":
                        foreach (var part in Next("entry numbers, e.g. 2,5").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                            leaveOut.Add(int.TryParse(part, out int lo) ? lo : throw new ArgumentException("--leave-out needs entry numbers, e.g. 2,5"));
                        break;
                    case "--test-capacity": testCapacity = true; break;
                    case "--report": reportFile = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : ""; break;
                    case "--check-newer": checkNewer = true; break;
                    case "--move": { int n = NextInt("an entry number"); moves.Add((n, NextInt("a position"))); break; }
                    case "--default": defaultPos = NextInt("a menu position"); break;
                    case "--timeout": timeout = Next("seconds or off"); break;
                    default: throw new ArgumentException($"Unknown option: {args[i]}\n\n{Help}");
                }
            }

            if (diskNo == null) return Fail("Choose a USB drive with --disk (see --list).");
            var disk = DiskService.ListUsbDisks().FirstOrDefault(d => d.Number == diskNo)
                       ?? throw new ArgumentException($"Disk {diskNo} is not a USB drive that can be used (see --list).");

            if (testCapacity)
            {
                if (!yes)
                {
                    Console.Write($"The capacity test ERASES EVERYTHING on {disk} and takes a while. Type YES to continue: ");
                    if (Console.ReadLine()?.Trim() != "YES") { Console.WriteLine("Nothing was changed."); return 1; }
                }
                var test = new CapacityTest();
                test.Log += Console.WriteLine;
                int lastPct = -1;
                test.Progress += (phase, done, total) =>
                {
                    int pct = (int)(100 * done / Math.Max(1, total));
                    if (pct != lastPct && pct % 5 == 0) Console.WriteLine($"    {phase}: {pct}%");
                    lastPct = pct;
                };
                using var testCts = new CancellationTokenSource();
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; testCts.Cancel(); };
                return test.Run(disk, testCts.Token).Ok ? 0 : 4;
            }

            var opened = fresh ? null : StickStore.TryOpen(disk.Number);
            if (reportFile != null)
            {
                if (opened == null) return Fail($"{disk} is not a MultiBoot stick.");
                string file = reportFile.Length > 0 ? Path.GetFullPath(reportFile)
                    : Path.Combine(LogFiles.ExeFolder, $"MultiBootUSB_Report_{DateTime.Now:yyyy-MM-dd_HH-mm}.html");
                File.WriteAllText(file, StickReport.Html(disk, opened));
                Console.WriteLine($"Report saved: {file}");
                return 0;
            }
            if (checkNewer)
            {
                if (opened == null) return Fail($"{disk} is not a MultiBoot stick.");
                int found = 0;
                foreach (var e in opened.Manifest.Entries)
                {
                    var newer = OnlineService.FindNewer(e.Id, e.MenuName, e.IsoFileName).GetAwaiter().GetResult();
                    if (newer == null) continue;
                    found++;
                    Console.WriteLine($"{e.MenuName}: {newer.NewVersion} is out (on the stick: {newer.CurrentVersion}). Download: {newer.DownloadUrl}");
                }
                Console.WriteLine(found == 0 ? "No newer versions found (only Ubuntu, Linux Mint, Fedora and Debian can be checked)." : "Replace with --replace <entry> <file.iso>.");
                return 0;
            }
            if (cloneTo is int target)
            {
                if (opened == null) return Fail($"{disk} is not a MultiBoot stick.");
                var to = DiskService.ListUsbDisks().FirstOrDefault(d => d.Number == target)
                         ?? throw new ArgumentException($"Disk {target} is not a USB drive that can be used (see --list).");
                var skip = leaveOut.Select(n => n >= 1 && n <= opened.Manifest.Entries.Count ? opened.Manifest.Entries[n - 1].Id
                    : throw new ArgumentException($"There's no entry {n} on the stick (see --show).")).ToHashSet();
                long need = Applier.CloneNeededBytes(opened, skip);
                Console.WriteLine($"Copy needs {Format.Size(need)}; {to} holds {Format.Size(to.SizeBytes)}.");
                if (need > to.SizeBytes) return Fail("It doesn't fit. Leave some ISOs out with --leave-out 2,5 (entry numbers from --show).");
                if (!yes)
                {
                    Console.Write($"EVERYTHING on {to} will be erased. Type YES to continue: ");
                    if (Console.ReadLine()?.Trim() != "YES") { Console.WriteLine("Nothing was changed."); return 1; }
                }
                var cloner = new Applier();
                cloner.Log += Console.WriteLine;
                using var cloneCts = new CancellationTokenSource();
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; cloneCts.Cancel(); };
                cloner.CloneStick(disk, opened, to, skip, cloneCts.Token);
                return 0;
            }
            if (show)
            {
                if (opened == null) return Fail($"{disk} is not a MultiBoot stick.");
                PrintStick(opened.Manifest);
                return 0;
            }
            if (!fresh && opened == null)
                return Fail($"{disk} is not a MultiBoot stick. Use --new to erase it and build one.");
            if (check)
            {
                var checker = new Applier();
                checker.Log += Console.WriteLine;
                var results = checker.CheckStick(disk, opened!);
                Console.WriteLine();
                foreach (var r in results) Console.WriteLine($"{(r.Ok ? "OK     " : "PROBLEM")} {r.MenuName}: {r.Result}");
                return results.All(r => r.Ok) ? 0 : 3;
            }
            if (updateBoot)
            {
                if (fresh || adds.Count > 0 || removes.Count > 0 || replaces.Count > 0 || renames.Count > 0 || moves.Count > 0)
                    return Fail("--update-boot can't be combined with other changes (making changes updates the boot menu anyway).");
                var bootApplier = new Applier();
                bootApplier.Log += Console.WriteLine;
                bootApplier.UpdateBootMenu(disk, opened!);
                return 0;
            }
            if (fresh && (removes.Count > 0 || replaces.Count > 0 || renames.Count > 0))
                return Fail("--remove, --replace and --rename change an existing stick; they can't be used with --new.");

            var plan = fresh ? StickPlan.NewStick(disk) : StickPlan.FromStick(disk, opened!);
            var original = plan.Entries.ToList();
            PlanEntry Entry(int n) => n >= 1 && n <= original.Count
                ? original[n - 1]
                : throw new ArgumentException($"There's no entry {n} on the stick (see --show).");

            // Changes, using the numbers --show lists
            foreach (var (n, name) in renames) Entry(n).MenuName = name;
            foreach (var (n, op) in replaces)
            {
                var e = Entry(n);
                plan.Replace(e, LoadIso(op));
                if (op.Name != null) e.MenuName = op.Name;
                if (op.Persist != null) e.PersistBytes = ParsePersist(e, op.Persist);
                if (op.Folder != null) e.Folder = op.Folder;
            }
            foreach (int n in removes) plan.Remove(Entry(n));
            foreach (var op in adds)
            {
                var e = plan.Add(LoadIso(op));
                if (op.Name != null) e.MenuName = op.Name;
                if (op.Persist != null) e.PersistBytes = ParsePersist(e, op.Persist);
                if (op.Folder != null) e.Folder = op.Folder;
            }
            foreach (var (n, size) in persistEntries) Entry(n).PersistBytes = ParsePersist(Entry(n), size);
            foreach (var (n, name) in setFolders) Entry(n).Folder = name;
            if (plan.ForeignPartitions.Count > 0)
            {
                plan.RemoveForeign = removeOther;
                if (!removeOther)
                    Console.WriteLine($"Note: the stick has {plan.ForeignPartitions.Count} partition(s) this app didn't make " +
                                      $"({Format.Size(plan.ForeignPartitions.Sum(f => f.Size))}; Ubuntu makes one by itself). Add --remove-other to remove them.");
            }

            // Menu options, using positions in the menu after the changes
            foreach (var (n, pos) in moves)
            {
                var e = Entry(n);
                if (!plan.Entries.Contains(e)) throw new ArgumentException($"Entry {n} is being removed, so it can't be moved.");
                plan.Move(e, Math.Clamp(pos, 1, plan.Entries.Count) - 1 - plan.Entries.IndexOf(e));
            }
            if (defaultPos is int d)
            {
                if (d < 1 || d > plan.Entries.Count) throw new ArgumentException($"--default must be between 1 and {plan.Entries.Count}.");
                plan.DefaultEntryId = plan.Entries[d - 1].Id;
            }
            if (title != null) plan.MenuTitle = title;
            if (tools != null) plan.ToolsBytes = ParseTools(plan, tools);
            if (timeout != null)
            {
                if (timeout.Equals("off", StringComparison.OrdinalIgnoreCase)) plan.TimeoutSeconds = null;
                else if (int.TryParse(timeout, out int t) && t >= 0 && t <= 600) plan.TimeoutSeconds = t;
                else throw new ArgumentException("--timeout must be a number of seconds (0-600) or off.");
            }

            var problems = plan.Validate(full: true);
            if (problems.Count > 0) return Fail(string.Join("\n", problems));
            if (!plan.Fresh && !plan.HasChanges)
            {
                Console.WriteLine("Nothing to change.");
                return 0;
            }

            PrintPlan(plan);
            if (!yes)
            {
                Console.Write(plan.Fresh
                    ? $"EVERYTHING on {disk} will be erased. Type YES to continue: "
                    : "Type YES to make these changes: ");
                if (Console.ReadLine()?.Trim() != "YES")
                {
                    Console.WriteLine("Cancelled. Nothing was changed.");
                    return 1;
                }
            }

            var applier = new Applier();
            applier.Log += Console.WriteLine;
            var meter = new SpeedMeter();
            string lastActivity = "";
            int lastTen = -1;
            applier.Status += s =>
            {
                if (s.Activity != lastActivity) { meter.Reset(); lastActivity = s.Activity; }
                if (!s.Measured) return;
                meter.Add(s.WorkDone);
                if (s.Percent / 10 == lastTen) return;
                lastTen = s.Percent / 10;
                double bps = meter.BytesPerSecond;
                string extra = bps > 512 * 1024
                    ? $", {SpeedMeter.Speed(bps)}, about {SpeedMeter.Remaining(TimeSpan.FromSeconds((s.WorkTotal - s.WorkDone) / bps))} left"
                    : "";
                Console.WriteLine($"    {s.Percent}%{extra}");
            };
            // Ctrl+C stops at the next safe point instead of killing the program mid-write
            using var cts = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, ev) =>
            {
                ev.Cancel = true;
                if (!cts.IsCancellationRequested)
                {
                    Console.WriteLine("Cancelling: stopping at the next safe point...");
                    cts.Cancel();
                }
            };
            Console.CancelKeyPress += onCancel;
            try
            {
                applier.Apply(plan, cts.Token);
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("Cancelled. ISOs that had finished are on the stick; the one in progress was removed.");
                if (applier.LogFilePath != null) Console.WriteLine($"Log: {applier.LogFilePath}");
                return 2;
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
            return 0;
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    static IsoImage LoadIso(AddOp op)
    {
        if (!File.Exists(op.Path)) throw new ArgumentException($"File not found: {op.Path}");
        Console.WriteLine($"Checking {Path.GetFileName(op.Path)}...");
        var iso = IsoService.Analyse(op.Path, Console.WriteLine);
        if (op.Hash != null)
        {
            iso.ExpectedSha256 = op.Hash;
            iso.ExpectedSource = "--sha256";
        }
        else if (iso.ExpectedSha256 == null && OnlineService.LookupChecksum(iso.FileName).GetAwaiter().GetResult() is { } found)
        {
            iso.ExpectedSha256 = found.Hash;
            iso.ExpectedSource = found.Source;
        }
        Console.WriteLine($"    {iso.TypeText}, {Format.Size(iso.ContentBytes)}" +
                          (iso.NeedsWimSplit ? ", install.wim will be split" : "") +
                          (iso.NeedsEsdConvert ? ", install.esd will be converted to .wim and split (adds 10-30 minutes)" : ""));
        if (iso.IsWindows)
        {
            if (op.AutoSetup || op.Account != null || op.ComputerName != null || op.Edition != null)
            {
                iso.Setup.Enabled = true;
                iso.Setup.AccountName = op.Account ?? "";
                iso.Setup.ComputerName = op.ComputerName ?? "";
                iso.Setup.Edition = op.Edition?.ToLowerInvariant() switch
                {
                    null => SetupEdition.Ask,
                    "home" => SetupEdition.Home,
                    "pro" => SetupEdition.Pro,
                    _ => throw new ArgumentException("--edition must be home or pro."),
                };
            }
            iso.Setup.DriverFolders = op.Drivers;
            if (iso.Setup.Summary.Length > 0) Console.WriteLine($"    Windows Setup: {iso.Setup.Summary}");
        }
        else if (op.AutoSetup || op.Account != null || op.ComputerName != null || op.Edition != null || op.Drivers.Count > 0)
            throw new ArgumentException($"{iso.FileName} isn't a Windows installer, so --auto-setup, --account, --computer-name, --edition and --drivers don't apply.");
        if (iso.NeedsEsdConvert && iso.Editions.Count > 0)
        {
            if (op.Editions != null) iso.KeepEditions = PickEditions(iso.Editions, op.Editions);
            Console.WriteLine($"    Windows editions kept ({iso.KeepEditions.Count} of {iso.Editions.Count}): " +
                              string.Join(", ", iso.KeptEditions.Select(k => k.Name)));
        }
        Console.WriteLine(iso.HashStatus switch
        {
            HashStatus.Verified => $"    SHA-256 matches {iso.ExpectedSource}",
            HashStatus.Mismatch => $"    SHA-256 DOES NOT MATCH {iso.ExpectedSource}",
            _ => "    SHA-256 not checked: no expected hash (use --sha256, or put a checksum file next to the ISO)",
        });
        return iso;
    }

    /// <summary>"Home,Pro" (names, matched as whole words), "6,8" (image indexes) or "all".</summary>
    static HashSet<int> PickEditions(List<WindowsEdition> editions, string spec)
    {
        if (spec.Trim().Equals("all", StringComparison.OrdinalIgnoreCase)) return editions.Select(e => e.Index).ToHashSet();
        var keep = new HashSet<int>();
        foreach (var raw in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(raw, out int idx) && editions.Any(e => e.Index == idx)) { keep.Add(idx); continue; }
            // "Pro" means the edition called exactly "Windows NN Pro", not "Pro N" or "Pro Education"
            var match = editions.Where(e => System.Text.RegularExpressions.Regex.IsMatch(e.Name,
                $@"^Windows \d+ {System.Text.RegularExpressions.Regex.Escape(raw)}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                || e.Name.Equals(raw, StringComparison.OrdinalIgnoreCase)).ToList();
            if (match.Count == 0)
                throw new ArgumentException($"No edition called \"{raw}\". This ISO has: {string.Join(", ", editions.Select(e => e.Name))}");
            foreach (var m in match) keep.Add(m.Index);
        }
        if (keep.Count == 0) throw new ArgumentException("--editions must name at least one edition.");
        return keep;
    }

    static void PrintStick(StickManifest m)
    {
        Console.WriteLine("Boot menu:");
        for (int i = 0; i < m.Entries.Count; i++)
        {
            var e = m.Entries[i];
            string def = e.Id == (m.DefaultEntryId ?? m.Entries[0].Id) ? " (default)" : "";
            Console.WriteLine($"  {i + 1}. {e.MenuName}{def}{(string.IsNullOrWhiteSpace(e.Folder) ? "" : $"  [folder: {e.Folder}]")}");
            Console.WriteLine($"       {e.IsoFileName}, {Format.Size(e.ContentBytes)}, SHA-256 {Format.Hash(e.HashStatus).ToLowerInvariant()}");
            if (e.Editions.Count > 0) Console.WriteLine($"       Windows editions: {string.Join(", ", e.Editions)}");
            if (e.PersistPartitionGuid != null) Console.WriteLine($"       Keeps files: {Format.Size(e.PersistBytes)} (menu: \"{e.MenuName}{GrubConfig.KeepFilesSuffix}\")");
            else if (e.Casper != null) Console.WriteLine("       Ubuntu-type: can keep files (--persist-entry)");
        }
        Console.WriteLine(m.TimeoutSeconds is int t ? $"Countdown: {t} seconds" : "Countdown: off (waits for a choice)");
        Console.WriteLine($"Menu title: {m.MenuTitle}");
        Console.WriteLine(m.ToolsPartitionGuid != null ? $"Tools partition: {Format.Size(m.ToolsBytes)}" : "Tools partition: none");
    }

    static void PrintPlan(StickPlan plan)
    {
        Console.WriteLine();
        Console.WriteLine($"Target: {plan.Disk}");
        foreach (var r in plan.Removed) Console.WriteLine($"  Remove: {r.MenuName}");
        if (plan.RemoveForeign && plan.ForeignPartitions.Count > 0)
            Console.WriteLine($"  Remove partition(s) Ubuntu made by itself ({Format.Size(plan.ForeignPartitions.Sum(f => f.Size))})");
        Console.WriteLine("Boot menu after this:");
        for (int i = 0; i < plan.Entries.Count; i++)
        {
            var e = plan.Entries[i];
            string what = e.IsNew ? "new" : e.IsReplace ? $"replaced with {e.NewIso!.FileName}" : "unchanged";
            string def = e.Id == plan.EffectiveDefault ? ", default" : "";
            Console.WriteLine($"  {i + 1}. {GrubConfig.CleanName(e.MenuName)} ({what}{def})");
            if (e.PersistChanged)
                Console.WriteLine(e.MakesPersist
                    ? $"       saved files: {Format.Size(Layout.RoundUp(e.PersistBytes))}, new and empty" + (e.DropsPersist ? " (the files saved now are DELETED)" : "")
                    : "       saved files turned off (the files saved now are DELETED)");
        }
        Console.WriteLine(plan.TimeoutSeconds is int t ? $"Countdown: {t} seconds" : "Countdown: off");
        var cur = plan.ExistingTools;
        if (plan.ToolsChanged)
            Console.WriteLine(plan.ToolsBytes == 0 ? $"Tools partition: REMOVED with its files ({Format.Size(plan.ToolsUsedBytes)})"
                : cur != null ? $"Tools partition: {Format.Size(cur.Size)} -> {Format.Size(Layout.RoundUp(plan.ToolsBytes))} (files moved via this PC)"
                : $"Tools partition: {Format.Size(Layout.RoundUp(plan.ToolsBytes))} (new, exFAT)");
        else if (cur != null) Console.WriteLine($"Tools partition: {Format.Size(cur.Size)}, unchanged");
        var sp = plan.PlanSpace();
        Console.WriteLine($"Free space after: {Format.Size(sp.FreeAfter.Sum(f => f.Length))}");
        Console.WriteLine();
    }

    /// <summary>--persist value: a size in GB, or none/0.</summary>
    public static long ParsePersist(PlanEntry e, string value)
    {
        string v = value.Trim().ToLowerInvariant();
        if (v is "none" or "off" or "0") return 0;
        if (!e.CanPersist) throw new ArgumentException($"\"{e.MenuName}\" can't keep files: only Ubuntu-type ISOs can (for one written by an older version, run --update-boot first).");
        if (v.EndsWith("gb")) v = v[..^2].Trim();
        if (!double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double gb) || gb < 0)
            throw new ArgumentException("--persist needs a size in GB (e.g. 8) or none.");
        long bytes = (long)(gb * 1024 * Format.MiB) / Format.MiB * Format.MiB;
        if (e.ExistingPersistBytes > 0 && Math.Abs(bytes - e.ExistingPersistBytes) < 64 * Format.MiB) return e.ExistingPersistBytes;
        return bytes;
    }

    /// <summary>--tools value: a size in GB (decimals allowed), none/0, or max.</summary>
    public static long ParseTools(StickPlan plan, string value)
    {
        string v = value.Trim().ToLowerInvariant();
        if (v is "none" or "off" or "0") return 0;
        if (v == "max")
        {
            long max = plan.MaxToolsBytes();
            if (max < StickPlan.MinToolsBytes) throw new ArgumentException("--tools max: there's no room left at the end of the stick.");
            return max;
        }
        if (v.EndsWith("gb")) v = v[..^2].Trim();
        if (!double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double gb) || gb < 0)
            throw new ArgumentException("--tools needs a size in GB (e.g. 16 or 0.5), none or max.");
        long bytes = (long)(gb * 1024 * Format.MiB) / Format.MiB * Format.MiB;
        // Asking for the size it already is (as shown, rounded) keeps it exactly as it is
        if (plan.ExistingTools is PartInfo cur && Math.Abs(bytes - cur.Size) < 64 * Format.MiB) return cur.Size;
        return bytes;
    }

    static int ListDisks()
    {
        var disks = DiskService.ListUsbDisks();
        if (disks.Count == 0)
        {
            Console.WriteLine("No USB drives found.");
            return 1;
        }
        foreach (var d in disks)
        {
            bool isStick = false;
            try { isStick = StickStore.TryOpen(d.Number) != null; } catch { /* not readable */ }
            Console.WriteLine(d + (isStick ? "  [MultiBoot stick]" : ""));
        }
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
