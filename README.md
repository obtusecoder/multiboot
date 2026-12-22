# BootHop

(Called MultiBootUSB before 0.9.0.)

Puts several ISOs on one USB stick, each on its own partition, with a boot menu to pick one.
Starts on UEFI PCs, where Secure Boot can stay switched on (every step of the boot is signed), and on old-style
BIOS (legacy, CSM) PCs. The menu says which entries can't start on the PC it's running on.

A stick can be opened again later to add, remove, replace, rename or reorder ISOs. Only the
ISOs you change are written; everything else on the stick is left alone.

## Using it

Run `BootHop.exe` (it asks for admin rights) and pick the USB drive.

- **Blank drive (or not a BootHop stick):** add ISOs and click **Build** (type the drive's size to confirm). The whole drive is erased.
- **Existing BootHop stick:** its ISOs are listed. Change what you need and click **Apply**.
  **Erase and start again** builds a new stick instead.
  **Update boot menu** rewrites only the stick's boot partition (boot files, menu and its look) with
  the current version's, without touching any ISO: the quick way to give an existing stick fixes to
  the boot menu.

While building, **Cancel build** stops at the next safe point: finished ISOs stay on the stick
and in its menu, and the unfinished one is removed so its space is free again.

In the list: **Add Image** (ISOs and disk images), **Replace** (e.g. a newer Ubuntu; **Undo replace** cancels it), **Remove**,
**Rename** (or F2), **Move up / down** (the boot menu order), and **Set SHA-256**.
Below it: the **default entry**, and an optional countdown before it starts.
**F10** reboots, **F11** shuts down and **F12** opens the UEFI firmware settings (shown at the
bottom of the screen, not in the list). The menu is shown
centred in graphics mode, and the screen is cleared to black before an ISO starts. (Secure Boot
doesn't allow GRUB to load extra fonts, so the menu uses GRUB's built-in one.)

### SHA-256 check

When an ISO is added, its SHA-256 is worked out and compared with the published one, taken from:

- a checksum file next to the ISO: `name.iso.sha256`, `name.sha256`, `SHA256SUMS`
  (Ubuntu, Debian), `*CHECKSUM` (Fedora), or
- a hash pasted with **Set SHA-256**.

A mismatch blocks the build. With no expected hash the ISO can still be used and is marked
**Not checked** (in the list, the confirmation and the log).

### Checks while writing

Every file written to the stick is read back (bypassing Windows' memory cache) and compared with
what was written. If anything differs, the ISO isn't added to the menu and the drive is reported as
possibly faulty.

### No Explorer windows

After a build, change or boot menu update:

- The boot menu partition and ISOs that don't boot through Windows (Linux etc.) get the GPT
  "no drive letter" flag, so no PC gives them a drive letter and they never open in Explorer.
- Windows-based ISOs (Windows installers, WinPE tools such as Strelec: anything with Windows' boot
  manager) keep a letter on other PCs, because they need one at boot to find their own files.
- On the PC that did the work, every drive letter is removed too (Windows remembers this).

Nothing on a USB stick can switch AutoPlay off (Windows ignores autorun.inf on USB drives); on
other PCs, set AutoPlay for removable drives to "Take no action".

### Windows setup and drivers

For a Windows installer you're adding or replacing, its **Setup**, **Drivers** and **Run After** tabs (ISOs page) set up:

- **Automatic setup**: local account (no Microsoft account or internet needed), optional account name
  (created as an administrator with no password; Windows asks for a new password at the first sign-in,
  so none is stored on the stick), skip hardware checks (TPM, Secure Boot, RAM, CPU), UK region,
  keyboard and time zone, skip the privacy questions, skip the Wi-Fi screen, no automatic BitLocker,
  computer name, organisation, edition (Home/Pro, via Microsoft's generic install keys) or a product key.
  You still choose the disk, so it's always a clean install where you pick.
- **Drivers**: folders of drivers (.inf) added to Setup, e.g. Intel RST/VMD so Setup can see the disk.

Both go inside that ISO's own Setup image (`sources\boot.wim`, changed with DISM on this PC), not at the
root of the stick: Windows Setup searches every drive's root for an answer file, so a root-level one
would also be used by other Windows installers on the same stick.

### Disk images (.img, .bin, .vhd, .vhdx)

**Add Image** also takes disk images: a whole USB drive in one file, like MemTest86's USB image. BootHop
copies the files of the image's EFI system partition (the one with EFI\BOOT\BOOTX64.EFI) onto the stick,
and the boot menu starts it like any other UEFI tool. A .img or .bin that's really a CD image is treated as
an ISO. Only the EFI partition is used, so images that need their other partitions (most full Linux disk
images) won't start.

DOS images (a BIOS update floppy, or a small bootable DOS disk up to 512 MB) can be added too. The whole
image goes on the stick and starts from memory, as drive A: or C:, in legacy BIOS mode only.

### Legacy BIOS boot

Every stick BootHop writes also starts in legacy BIOS mode; for a stick made before 1.1.0, use
**Update Boot Menu**. Nothing about UEFI boot or the partitions changes: the BIOS loader goes in unused space at
the start of the drive.

| | UEFI | Legacy BIOS |
|---|---|---|
| Ubuntu-type ISOs, and ISOs kept whole (Kali) | Yes | Yes |
| Windows, WinPE, MemTest86 and other EFI tools | Yes | No |
| DOS images | No | Yes |

An entry that can't start is still in the menu, with the reason after its name: "(UEFI only)", "(legacy BIOS only)"
or "(no Secure Boot)". F9 lists the same for every entry.

### Unsigned Linux with Secure Boot on (Kali)

Kali does not support Secure Boot. With it on, Kali's line says "(approve once)" and opens a small menu:

- **Approve Kali on this PC**: shows the steps, then opens the signed boot loader's own approval screen
  (MokManager). You approve that exact kernel in person; Secure Boot stays on and nothing is bypassed.
- **Start Kali**: works once it's approved on that PC.

It's needed once per PC, and again for each new version of the ISO. BootHop puts a copy of the kernel in the
boot partition's `APPROVE` folder for this. Only ISOs kept whole (a file over 4 GB) get it.
Not tested with Kali itself: with Secure Boot on, Linux can refuse drivers that aren't signed, which would stop it while
it starts. Turning Secure Boot off always works.

To remove an approval, start any Linux that has `mokutil` on that PC:

```
sudo mokutil --list-enrolled          (find the sha256 line)
sudo mokutil --delete-hash <sha256>   (choose a one-time password)
```

Restart from the stick, press a key at the blue screen, then Delete MOK > Continue > Yes, type the password and reboot.

### Download ISO

**Download ISO** (ISOs page) lists the current Ubuntu Desktop and Server, Linux Mint (Cinnamon, Xfce), Debian (Live and
Installer), Fedora Workstation and Memtest86+. Pick one and a folder on this PC: it's downloaded from its official
site, checked against its published SHA-256 and added. Memtest86+ does not support Secure Boot.

### Driver packs

The **Drivers** page keeps driver packs on the stick's tools partition, used by every Windows installer on it.
Search the Dell, HP and Lenovo catalogs by model and add packs (downloaded from the maker and checked against
its published checksum), or remove them; then **Apply Driver Changes**. For every PC: Intel storage drivers
(RST/VMD, so Setup can see the disk; the known version, or a newer one if it's signed by Intel) and a Windows Update search for missing drivers after install. During
Setup the PC's model is matched to a pack and it's installed; without a match Windows' own drivers are used.
A Windows installer's **Drivers** tab can turn this step on always, never, or automatically (only when the
stick has packs).

### Check stick

**Check stick** reads every file on the stick back (bypassing Windows' cache) and compares it with the
SHA-256 recorded when it was written (`mbusb\hashes` on the boot partition), so a failing USB drive
shows up before you need it. ISOs written before version 0.4.0 have no record; replace one with the
same ISO to enable checking it.

### The window

A menu down the left and one page at a time on the right. **☰** at the top of the menu shrinks it to icons
(hover an icon for its name); the choice is remembered. Under it, the **drive card** shows the USB drive and
whether it's a BootHop stick: click it to pick another drive.

- **Stick**: space used (ring), the health of each ISO (last check, newer versions), and a clickable map of
  the stick. Check, Update Boot Menu, Newer, Report and Erase.
- **ISOs**: the ISOs in boot menu order, grouped by folder, each with a status (Ready, New, Replace,
  No Secure Boot; hover it for what it means). Drag ISO files onto the window to add them, drag cards to
  reorder. The selected ISO's options are on the right in tabs: General, Saved Files and ISO, or for a
  Windows installer Setup, Drivers, Editions and Run After. A new, empty stick shows a place to drop ISOs.
- **Boot Menu**: a preview of the menu; drag lines to reorder, double-click to rename. Title, default and countdown.
- **Drivers**: the stick's driver packs (see Driver packs above).
- **Tools**: the tools partition's size and what's on it.
- **Check**: the last check of each ISO, and which ISOs don't support Secure Boot.
- **Copy & Test**: copy the stick to another drive, or test a drive's real size.
- **Activity**: what's running, step by step, with speed and time left.
- **Settings**: updates, theme (Windows, light or dark), logs and version.

The **bar along the bottom** of every page lists the changes waiting (**Review** shows them all, each with
its own **Undo**), the free space after them, **Log** and **Apply** (**Build** for a new stick). While
something runs it shows progress and **Stop**. Anything that erases a whole drive (building a new stick,
Copy, Test Drive) asks you to type the drive's size first.

Shortcuts: Ctrl+O add, Delete remove, F2 rename, Ctrl+Up/Down move, F5 look for drives.
Plugging a USB drive in or out is noticed by itself.

### Tools partition

The **Tools** page adds an optional exFAT partition (label **TOOLS**) at the end of the stick for
your own files: portable tools, drivers, documents. It keeps its drive letter, so it shows in Explorer;
the ISOs never use its space. Pick the size with the slider (or none at all); the page shows how much
room is left for ISOs and what's on it now.

The map on the Stick page shows the stick as it will be after your changes (boot menu, ISOs, new ones,
saved files, tools, free space). Hover a block for its name and size; click it to open it.

Resizing it later: the files on it are copied to this PC and checked, the partition is remade at the
new size at the end of the stick, and the files are copied back and checked. Nothing else on the stick
is touched. If a new ISO doesn't fit but a smaller tools partition would make room, the app offers
to walk you through this. If something fails after the old partition was removed, the copy on the PC
is kept and the log says where.

### Ubuntu saved files

**Saved files...** on an Ubuntu-type ISO (Ubuntu, its flavours, Linux Mint) keeps your files,
settings, installed apps and updates between starts. Pick the space with the slider; the map and
guide show what's left for ISOs. The boot menu then has two lines for that ISO:

- **... - keeps your files**: Ubuntu as you left it. The menu starts Ubuntu's own signed kernel
  directly with `persistent`, so Secure Boot still checks it.
- **... - fresh (to install)**: the ISO's own menu, with `nopersistent`, so it ignores the saved
  files. Install Ubuntu from this one and the installed system has nothing of yours in it.

The saved files live in their own partition (ext4, label `writable`, Linux partition type, so
Windows gives it no drive letter). Windows can't make ext4, so the app writes an empty ext4
filesystem itself and reads it back to check it. Only one Ubuntu entry can keep files, because
Ubuntu finds them by that fixed label. Changing the size, turning it off, or replacing the ISO
starts with empty saved files (the old ones are deleted; the app warns first).

Ubuntu, started from a USB partition without `nopersistent`, makes a "writable" partition in the
stick's free space by itself. Every Ubuntu-type ISO's own menu gets `nopersistent` so this can't
happen; ISOs written by 0.4.2 or earlier get it the next time the stick is changed or **Update boot
menu** is clicked. If Ubuntu already made one, the app asks when the stick is opened whether to
remove it.

### The PC's own boot list (F11/F12)

PCs list every partition that has the standard boot file `EFI\BOOT\BOOTX64.EFI`, and name those
lines themselves ("UEFI: USB, Partition 3"), so a stick can't put its title there. To keep that list
to one line, each ISO's boot file is stored as `EFI\BOOT\MBUSBX64.EFI` instead; only the stick's own
menu partition has the standard name, and the menu starts each ISO by the new name. Sticks written
before 0.6.1 get this on **Update boot menu**.

### In the boot menu: Check this PC (F9)

Press **F9** in the stick's menu on the PC you're about to install on. **Check everything** loads
(without starting) each ISO's boot file or kernel the way its menu line would, so that PC's Secure
Boot keys and block list decide, and lists **OK** or **REFUSED** with the PC's reason. It also says
whether Secure Boot is on. GRUB can't reliably load anything after a file is refused, so checking
stops at the first refused one (use **Check only:** for the others), and the PC restarts when you
press Esc so nothing loaded by the check gets started.

### Folders

**New Folder** (ISOs page) puts the selected ISO in a boot menu folder you name (e.g. Windows, Client tools).
Esc goes back to the main menu.

### Test drive

**Test Drive** (Copy & Test page) erases the USB drive you pick, writes test data across all of it and reads it back,
to catch fake-capacity or failing drives before you trust them (like H2testw). It shows write and
read speeds. The drive is left empty.

### Copy to another stick

**Copy Stick** (Copy & Test page) makes another USB drive an exact copy: boot menu, ISOs, tools files and
Ubuntu's saved files, all read back to check them. If it doesn't fit, untick ISOs to leave out.

### Checksums, newer ISOs and unfinished builds

For Ubuntu (and flavours), Linux Mint, Fedora and Debian ISOs with no checksum file next to them,
the published SHA-256 is looked up on the official download site. When a stick is opened, newer
releases of those ISOs are looked for; **Newer** downloads one, checks it and sets it to
replace the old one. (The checksum lists themselves aren't signature-checked.)

If a build fails or is cancelled, opening the stick again offers to continue with the same ISOs and
choices (kept in the registry, not on the stick).

### Windows profiles and post-install files

In a Windows installer's **Setup** tab, **Save** keeps a set of choices by name (e.g. per client) in the
registry on this PC; pick it for the next installer. The **Run After** tab
copies a folder into that installer (`sources\$OEM$\$1`, which Setup copies to
`C:\BootHop\PostInstall`) and runs the chosen file at the first sign-in; output goes to `run.log`.

### Report and diagnostics

**Report** saves a printable page of the stick next to the .exe and opens it. **Help > Copy Diagnostics**
copies versions, the drive's layout, the stick's contents and the last log to the clipboard.

### Logs

Each build or change saves a log in the same folder as `BootHop.exe`
(`BootHop_<date>_<time>.log`, or `..._FAILED.log`), and a copy on the stick in `mbusb\logs`
on the **MBUSB_BOOT** partition. When something fails, the log names the step that failed, the
reason, and exactly what Windows reported (the command that ran, its exit code and full output).

### Command line

**Open command line** in the window, or run from an admin prompt (`BootHop --help` for everything):

```
BootHop --list
BootHop --disk 2 --new --add C:\ISOs\Win11.iso --add C:\ISOs\ubuntu.iso --timeout 10
BootHop --disk 2 --show
BootHop --disk 2 --add C:\ISOs\Fedora.iso --sha256 <hash> --name "Fedora 41"
BootHop --disk 2 --replace 3 C:\ISOs\ubuntu-26.04.iso --remove 2
BootHop --disk 2 --tools 16        (tools partition of 16 GB; also none or max)
BootHop --disk 2 --add C:\ISOs\ubuntu.iso --persist 16   (Ubuntu that keeps 16 GB of files)
BootHop --disk 2 --persist-entry 3 none --remove-other
BootHop --disk 2 --add C:\ISOs\Win11.iso --folder "Windows"
BootHop --disk 2 --clone-to 3 --leave-out 4
BootHop --disk 3 --test-capacity
BootHop --disk 2 --report
BootHop --disk 2 --check-newer
```

### Updates

The app checks this repository's releases (5 seconds after opening, then every 6 hours) and shows
**Version X is available: Update now** at the bottom of the window. Updating downloads the new .exe,
checks its size and SHA-256, swaps it in place of the old one and restarts. **Help** has
"Check for updates now", the automatic check on/off switch, and What's new.
Settings are kept in the registry under `HKEY_CURRENT_USER\Software\BootHop` (copied from `MultiBootUSB` the first time 0.9.0 or later runs), so nothing but
the .exe (and its logs) sits in its folder.

## How the stick is laid out

| Partition | Label | Contents |
|---|---|---|
| 1 | MBUSB_BOOT | Microsoft-signed shim, Canonical-signed GRUB, the menu (`EFI\BOOT\grub.cfg`), the stick's contents (`mbusb\stick.json`), logs |
| 2+ | from each ISO | That ISO's files, plus a marker file `\.mbusb\<entry id>` |
| after an Ubuntu ISO (optional) | writable | Ubuntu's saved files (ext4, no drive letter) |
| last (optional) | TOOLS | Your own files (exFAT, keeps its drive letter) |

All ISO and boot partitions are FAT32 on a GPT disk. Each menu entry finds its partition by its marker file and
starts that ISO's own `EFI\BOOT\BOOTX64.EFI`, so Secure Boot checks the ISO's own signature.
Unsigned boot files are refused.

- New ISOs go in the first free space big enough (space freed by removed ISOs is reused).
- A replacement goes into its current partition if it fits; otherwise that partition is removed and
  the new ISO goes in free space.
- The menu is rewritten after every step, so if a change fails halfway, the stick still boots
  everything that was finished.
- Windows ISOs: an `install.wim` over 4 GB is split into `install.swm` parts with DISM (built into
  Windows). Windows Setup reads split images automatically. Newer ISOs with an `install.esd` over
  4 GB (e.g. Windows 11 26H2) have it converted to `install.wim` first, then split. Only the editions
  you choose are kept (**Editions...**; Home and Pro to start with), which makes this much faster;
  Windows Setup then offers only those editions. Converting needs free space on the PC of about
  4 times the .esd size while it runs.
- FAT32 labels are at most 11 capital letters, so spaces, dots and symbols are left out
  ("Ubuntu 26.04.1 L" becomes UBUNTU26041). Linux ISOs that find their files by label (e.g.
  Fedora) have the label updated in their boot config files on the stick.

## Releasing a new version

Every push to `main` builds the .exe with GitHub Actions. To publish a release (which the app's
updater picks up):

1. Add an entry for the new version at the top of `Changelog.json`.
2. Raise `<Version>` in `BootHop.csproj`.
3. Push to `main`.

The workflow publishes `vX.Y.Z` with `BootHop.exe` and `update.json` (version, size, SHA-256).

## Building it yourself

Needs the .NET 8 SDK on Windows:

```
winget install Microsoft.DotNet.SDK.8
dotnet publish -c Release -o out
```

The result is a single self-contained `out\BootHop.exe`; the target PC needs nothing installed.

## Limits

- Windows and other EFI tools start in UEFI mode only, and DOS images in legacy BIOS mode only.
- Some old BIOSes won't start a drive with a GPT partition table, which BootHop sticks have.
- Each ISO must have `EFI\BOOT\BOOTX64.EFI`, and no file over 4 GB apart from Windows' `install.wim`.
- Each ISO partition must be under 32 GB (Windows can't format larger FAT32 volumes).
- Up to 20 ISOs.
- ISOs must be stored on the PC, not on the USB drive being written to.
- The boot menu (shim) is signed with the Microsoft UEFI CA 2011, the same as Ubuntu's own USB
  sticks. PCs where the "third-party UEFI CA" is turned off in the firmware, or that only trust Microsoft's 2023
  certificate, won't start the menu with Secure Boot on. (Ubuntu hasn't published a 2023-signed loader yet.)

## Bundled boot files

From Ubuntu 26.04 packages, unmodified:

| File | Package | SHA-256 |
|---|---|---|
| shimx64.efi | shim-signed 1.59+15.8-0ubuntu2 (`shimx64.efi.signed.latest`) | 4c89145e958cf592a6f16552eadf112ef2c1c525e2435c2761e6a99fa88188b3 |
| grubx64.efi | grub-efi-amd64-signed 2.14-2ubuntu1 (`grubx64.efi.signed`) | 33e1d46cb68e41a293c767750078bbdb857ad7c1197a2206dea737bc9ccb8dbf |
| mmx64.efi | shim-signed 1.59+15.8-0ubuntu2 | 5f9fc41db3dfe3b581fc20cae696af82c5ca21e96071ec9c4c28ee4a15f989d8 |

For legacy BIOS boot (`BootFiles/legacy`, made by `build.sh` there):

| File | From |
|---|---|
| boot.img, ascii.pf2 | grub-pc-bin and grub-common 2.12-1ubuntu7.3, unmodified |
| core.img | GRUB's own modules from grub-pc-bin 2.12-1ubuntu7.3, put together by grub-mkimage |
| memdisk | syslinux-common 6.04~git20190206.bf6db5b4+dfsg1-3ubuntu3, unmodified |

shim is BSD-licensed; GRUB is GPLv3; memdisk (Syslinux) is GPLv2. Their source code is available from Ubuntu
(`apt-get source shim grub2 syslinux`) or https://launchpad.net/ubuntu/+source/grub2.
