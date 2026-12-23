# Dolphin Boot

Dolphin Boot is the GameCube menu program that Nautic runs in Dolphin. It boots through the
GameCube IPL (BIOS), shows the user's games with their banners and reports the chosen one to
Nautic over a USB Gecko in slot B.

## Origin and changes

Dolphin Boot is a modified version of other people's work, distributed under the GNU General
Public License, version 2:

- **cubeboot** by Team OffBroadway (https://github.com/OffBroadway/cubeboot), the original program;
- **cubiboot** by makeo (https://github.com/makeo/cubiboot), a modified version of cubeboot;
- **CubiBoot New UI** by Richard "Darth" Motzkus (DarthMotzkus,
  https://github.com/DarthMotzkus/cubiboot-new-ui), a modified version of cubiboot. Dolphin
  Boot is based on its commit `06df58d` of 2026-10-04.

The Nautic authors (StrikerRKT, https://github.com/StrikerRKT) modified CubiBoot New UI between 2026-12-06 and 2026-12-22 to run in
Dolphin. The changes:

- The PC writes the menu's inputs into the program (DOL data sections): settings, the IPL
  image, the game list (`patches/source/game_blob.h`, `games.c`, `games.h`) and a banner
  catalogue that the loader copies to ARAM before BS2 starts (`cubeboot/source/catalog.c`,
  `catalog.h`, `main.c`, `ipl.c`, `ipl.h`, `settings.c`, `settings.h`).
- The menu reads that list instead of a storage device: menu folders, formats, programs, the
  custom boot logo, the first entry and Shift-JIS titles (`patches/source/games.c`, `grid.c`,
  `grid.h`, `menu.c`, `main.c`).
- A USB Gecko link reports the menu's state and the chosen entry to the PC
  (`patches/source/gecko_link.c`, `gecko_link.h`).
- The menu keeps the console's language: the bottom prompt bar and the NTSC language setting
  (`patches/source/prompt.c`, `patch.s`).
- `patches/include/bnr.h`, `gcm.h`, `ipc.h` and `settings_types.h` are regular copies of the
  `cubeboot/include` and `cubeboot/source` headers instead of links.
- The menu disc banner reads NAUTIC (`patches/data/default_opening.bin`), and the file system
  layer recognises Dolphin (`cubeboot/source/emu/tweaks.c`).
- The origin notices of the CRC routines and of `pmalloc` are back in their files, and the PCG
  code comes from pcg-c (`cubeboot/source/crc32.*`, `tinf_crc32.c`, `pcg_basic.*`,
  `patches/source/crc32.c`, `patches/source/pmalloc/pmalloc.c`).
- The texture conversion of the custom logo and the icons (`patches/source/gx_tiles.c`,
  `gx_tiles.h`, in place of `metaphrasis.c` and `metaphrasis.h`) and the comparison of section
  names (`cubeboot/source/helpers.c`, `helpers.h`) are the Nautic authors' own code. Unused colour
  and texture functions are gone (`patches/source/util.c`, `util.h`).

Each source file changed or added for Nautic says so, with the dates, at the start of its first
line. `CREDIT.md`, kept as the original program had it, lists the origin and authors of the parts;
the source files keep their headers.

## Building

The build needs an MSYS2 shell with devkitPPC (devkitPro, GCC 16.2.0, newlib
4.6.0.20260123), libogc2 (revision `c0bed66`), GNU Make, Go
(`GOROOT=/mingw64/lib/go`) and Python 3 with `pyelftools` (`patches/scripts/requirements.txt`).

```bash
export CUBIBOOT_VERSION=new-ui-dolphin
rm -rf patches/source/emu && cp -r cubeboot/source/emu patches/source/emu
cd cubeboot && make clean && make
```

The result is `cubeboot/cubeboot.dol`. From the repository root,
`bash tools/firmware/reproduce.sh "$(mktemp -d)"` rebuilds it in a copy and compares it
byte for byte with `assets/firmware/dolphin-boot/dolphin-boot.dol`.

`tools/zbtn-texgen/gen.py` generates `patches/data/zbtn_tex.bin`, the Z-button texture of the
menu header.

## Licence

GNU General Public License, version 2: `LICENSE`. Parts with their own notices keep them in
their file headers. Every part and linked library, with its licence: `CREDIT.md` and
`THIRD-PARTY-NOTICES.md` in the repository root.
