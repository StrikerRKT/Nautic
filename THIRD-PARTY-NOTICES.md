# Third-party notices

Nautic's own code is Copyright (c) 2026 StrikerRKT, under the GNU General Public License, version 2 or
(at your option) any later version: `LICENSE`.

Nautic is built on the work listed here. Each component keeps its own licence. This
file is an inventory and replaces none of the licence texts. The full texts are in the
components themselves (`firmware/LICENSE`, the headers of the source files) or at the given
links.

## Shipped with the application

The package carries every licence text and notice, complete and unchanged, in one file,
`System\ThirdPartyNotices.txt`. The build writes it: the numbered sections come from
`assets/licenses/THIRD-PARTY-NOTICES.txt`; the last one holds `firmware/LICENSE`,
`firmware/CREDIT.md`, the other texts in `assets/licenses/` and the .NET application host's licence
and notices, which the Release publish adds. The About window opens it. The separate files
stay in this source tree.

| Component | Version | Licence | Where |
|---|---|---|---|
| Dolphin Boot: CubiBoot New UI (DarthMotzkus), a fork of cubiboot (makeo), based on cubeboot (Team OffBroadway), adapted to Dolphin | `firmware/` (CubiBoot New UI `06df58d` with the Dolphin adaptation) | GPL-2.0 | Program in `System\firmware\dolphin-boot` of the package; source in `firmware/`, offered from the same place as the package; rebuild check: README.md |
| CommunityToolkit.Mvvm (.NET Foundation and contributors) | 8.4.2 | MIT | `System\CommunityToolkit.Mvvm.dll`; licence `assets/licenses/CommunityToolkit.Mvvm-MIT.txt` (in `System\ThirdPartyNotices.txt`) |
| GAMECUBEN DualSet typeface (`GameCube.ttf`, bleutuna.com and Q Manning, 2001), unmodified | 2001 | Free typeface; distributed in Nautic with its authors' permission | Embedded in the application (`System\Nautic.dll`) as a private resource for the text boot logo, never installed in Windows; source file `assets/fonts/GameCube.ttf` |
| Controllercons 2.1 controller drawings (Kieran McClung), derived: split into controls, scaled, trigger tabs added | 2.1 | SIL OFL 1.1, with the author's permission | Embedded in the application (`System\Nautic.dll`); source `assets/controllers/pads.json`; licence `assets/licenses/Controllercons-OFL-1.1.txt` (in `System\ThirdPartyNotices.txt`) |
| .NET application host (.NET Foundation and contributors) | 10.0 | MIT | `Nautic.exe`, `Nautic Settings.exe` and `System\Nautic Updater.exe`; the .NET licence and third-party notices, from the runtime pack, in `System\ThirdPartyNotices.txt` |

## Inside the firmware

`firmware/CREDIT.md` lists the origin of each part, and the source files keep their headers.
The firmware as a whole is distributed under GPL-2.0. Parts with their own notices:

| Part | Origin | Licence and text |
|---|---|---|
| `patches/source/mcp.*`, `usbgecko.*` and code adapted from it | [Swiss](https://github.com/emukidid/swiss-gc), Extrems | GPL-2.0-or-later (file headers) |
| `gcm.h` | The GameCube Linux Team, Albert Herranz | GPL-2.0-or-later (file header) |
| `cubeboot/source/boot` | [iplboot](https://github.com/redolution/iplboot); SideStep by softdev | GPL-2.0 |
| `cubeboot/source/pcg_basic.*` | [pcg-c](https://github.com/imneme/pcg-c) `83252d9`, Melissa O'Neill and the PCG Project contributors | Apache-2.0 or MIT, used under MIT: `firmware/cubeboot/source/LICENSE-PCG-MIT.txt` |
| `cubeboot/source/ini.*` | [rxi/ini](https://github.com/rxi/ini) | MIT: `dolphin-boot-parts.txt` |
| `patches/source/GRRLIB_pixel.*` | [GRRLIB](https://github.com/GRRLIB/GRRLIB) | MIT: `dolphin-boot-parts.txt` |
| `patches/source/pmalloc` | [pmalloc](https://github.com/tomdionysus/pmalloc), Tom Cully | MIT: `dolphin-boot-parts.txt` |
| `cubeboot/source/crc32.*` | [libcsp](https://github.com/libcsp/libcsp) 2.0 | MIT: `dolphin-boot-parts.txt` |
| `cubeboot/include/elf_abi.h` | Erik Theisen | BSD: `dolphin-boot-parts.txt` |
| `cubeboot/source/emu/ffs` | [FatFs](http://elm-chan.org/fsw/ff/), ChaN | FatFs licence: `dolphin-boot-parts.txt` |
| `cubeboot/source/tinf_crc32.c`, `patches/source/crc32.c` | [tinf](https://github.com/jibsen/tinf), Joergen Ibsen | zlib: `dolphin-boot-parts.txt` |
| `patches/source/rpl_vsnprintf.c` | Patrick Powell, Holger Weiss | Permissive: `dolphin-boot-parts.txt` |
| `patches/source/picolibc` | picolibc and newlib | BSD-style: `newlib-picolibc-BSD.txt` |
| `patches/source/arith64.c` | [glitchub/arith64](https://github.com/glitchub/arith64) | Public domain (Unlicense) |
| `cubeboot/source/descrambler.c` | Segher Boessenkool | Copyright line in the file |
| Code from decompilation projects | zeldaret/tp, zeldaret/tww, projectPiki/pikmin2, ACreTeam/ac-decomp; PrimeDecomp/prime; doldecomp/melee | CC0 1.0 the first four; none found for the other two |
| Code from libogc, wii64, FRAY, gc-boot-tools and Nintendont | see `firmware/CREDIT.md` | The projects' licences |

Linked by the compiler, not in this source tree:

| Library | Version | Licence and text |
|---|---|---|
| [libogc2](https://github.com/extremscorner/libogc2) (libogc, libasnd) | revision `c0bed66` | zlib, BSD and others: `libogc2.txt` |
| [newlib](https://sourceware.org/newlib/), with devkitPro's system layer | 4.6.0.20260123 | BSD-style: `newlib-picolibc-BSD.txt` |
| GCC support code (libgcc) | 16.2.0 | GPL-3.0-or-later with the GCC Runtime Library Exception |

The texts named without a folder are in `assets/licenses/`, and all of them are in the package's
`System\ThirdPartyNotices.txt`.

## Used at runtime, not shipped

| Component | Notes |
|---|---|
| Microsoft .NET 10 Desktop Runtime (x64) | Installed by the user; Nautic runs on it (MIT). |
| Dolphin and DolphinTool | Installed by the user; Nautic only runs them. |
| GameTDB title lists | Commercial game names are read from the title lists inside the user's Dolphin (`Sys` folder). Nautic bundles none of them. Data from [GameTDB](https://www.gametdb.com). |

## Acknowledgements

- The text boot logo follows the composition of [trevor.cafe/logo](https://trevor.cafe/logo)
  (sizes and placement of the text in the 352 x 40 logo); no code of it is included.
- The Switch controller decoder follows SDL's button order for simple-mode reports; no SDL
  code is included.
