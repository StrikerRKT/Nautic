/* Dolphin Boot for Nautic: file added by the Nautic authors on 2026-12-22 (see README.md). */
#pragma once
#include <gctypes.h>

// Converts a row-by-row RGBA image (one big-endian 0xRRGGBBAA word per pixel) into the 4x4
// tiles the GX hardware reads, and flushes the result from the data cache. Width and height
// are multiples of 4. The tile layouts are those of GX_TF_RGBA8 and GX_TF_RGB5A3.
void gx_tile_rgba8(const u32 *pixels, void *tiles, u32 width, u32 height);
void gx_tile_rgb5a3(const u32 *pixels, void *tiles, u32 width, u32 height);
