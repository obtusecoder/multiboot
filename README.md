# MultiBoot USB Builder

Puts several ISOs on one USB stick, each on its own partition, with a boot menu to pick one.
UEFI only. Secure Boot can stay switched on: every step of the boot is signed.

## How the stick is laid out

| Partition | Label | Contents |
|---|---|---|
| 1 | MBUSB_BOOT | Microsoft-signed shim, Canonical-signed GRUB, `EFI\BOOT\grub.cfg` (the menu) |
| 2 | from ISO 1 | Files copied from the first ISO |
| 3 | from ISO 2 | Files copied from the second ISO, and so on |

All partitions are FAT32 (GPT disk). Each menu entry finds its partition by a marker file
(`\.mbusb\<build id>-<n>`) and starts that ISO's own `EFI\BOOT\BOOTX64.EFI`, so Secure Boot
checks the ISO's own signature. Unsigned boot files are refused.

Windows ISOs: an `install.wim` over 4 GB is split into `install.swm` parts with DISM
(built into Windows). Windows Setup reads split images automatically.

## Using it

Run `MultiBootUSB.exe` (asks for admin rights).

- **Window (default):** pick the USB drive, add ISOs, click **Build USB**.
- **Command line:** click **Open command line** in the window, or run from an admin prompt:

```
MultiBootUSB --list
MultiBootUSB --disk 2 --iso "C:\ISOs\Win11.iso" --iso "C:\ISOs\ubuntu.iso"
MultiBootUSB --help
```

The whole USB drive is erased and rebuilt every time.

## Building the .exe from source

Needs the .NET 8 SDK on a Windows PC:

```
winget install Microsoft.DotNet.SDK.8
cd multiboot
dotnet publish -c Release -o out
```

The result is a single self-contained `out\MultiBootUSB.exe`; the target PC needs nothing installed.

## Limits

- UEFI only (no Legacy BIOS).
- Each ISO must have `EFI\BOOT\BOOTX64.EFI`, and no file over 4 GB apart from Windows' `install.wim`.
- Each ISO partition must be under 32 GB (Windows can't format larger FAT32 volumes).
- Up to 20 ISOs (each needs a drive letter while building).
- Linux ISOs that find their files by volume label (e.g. Fedora) may fail if the label is longer
  than FAT32's 11 characters. Ubuntu does not use the label.
- The boot menu (shim) is signed with the Microsoft UEFI CA 2011, the same as Ubuntu's own USB
  sticks. PCs where the "third-party UEFI CA" is disabled in firmware won't start the menu.

## Bundled boot files

From Ubuntu 26.04 packages, unmodified:

| File | Package | SHA-256 |
|---|---|---|
| shimx64.efi | shim-signed 1.59+15.8-0ubuntu2 (`shimx64.efi.signed.latest`) | 4c89145e958cf592a6f16552eadf112ef2c1c525e2435c2761e6a99fa88188b3 |
| grubx64.efi | grub-efi-amd64-signed 2.14-2ubuntu1 (`grubx64.efi.signed`) | 33e1d46cb68e41a293c767750078bbdb857ad7c1197a2206dea737bc9ccb8dbf |
| mmx64.efi | shim-signed 1.59+15.8-0ubuntu2 | 5f9fc41db3dfe3b581fc20cae696af82c5ca21e96071ec9c4c28ee4a15f989d8 |

shim is BSD-licensed; GRUB is GPLv3. Their source code is available from Ubuntu
(`apt-get source shim grub2`) or https://launchpad.net/ubuntu/+source/grub2.

## Automatic builds

Every push to `main` builds the .exe with GitHub Actions (`.github/workflows/build.yml`).
Download it from the **Actions** tab: open the latest "Build exe" run and get the
**MultiBootUSB** artifact.
