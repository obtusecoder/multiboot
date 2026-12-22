#!/bin/bash
# Makes the legacy BIOS boot files from Ubuntu's own packages (grub-pc-bin, grub-common, syslinux-common).
# Nothing is compiled or changed here: core.img is GRUB's own modules put together by grub-mkimage.
# early.cfg runs first: it finds the boot partition by mbusb/stick.json (the drive the PC started from first) and opens
# the menu. GRUB reads it with its simplest parser: no comments, quotes or "if" in that file.
# Usage: build.sh <folder with the packages unpacked with dpkg -x>
set -e
P="$1"; cd "$(dirname "$0")"
"$P/usr/bin/grub-mkimage" -d "$P/usr/lib/grub/i386-pc" -O i386-pc -p /EFI/BOOT -c early.cfg -o core.img \
  biosdisk part_gpt part_msdos fat iso9660 ext2 loopback search search_fs_file search_fs_uuid search_label \
  normal configfile linux linux16 echo test sleep reboot halt terminal vga_text vbe vga all_video \
  gfxterm gfxterm_background gfxmenu font png jpeg keystatus true ls cat cpuid gettext regexp minicmd gzio
cp "$P/usr/lib/grub/i386-pc/boot.img" "$P/usr/lib/syslinux/memdisk" "$P/usr/share/grub/ascii.pf2" .
sha256sum boot.img core.img memdisk ascii.pf2 > SHA256SUMS
