/* Dolphin Boot for Nautic: file added by the Nautic authors on 2026-12-22 (see README.md). */
#include "gx_tiles.h"

#include "os.h"

#define TILE_SIDE 4
#define TILE_PIXELS (TILE_SIDE * TILE_SIDE)

// An RGBA8 tile holds its 16 alpha/red pairs first and its 16 green/blue pairs after them.
void gx_tile_rgba8(const u32 *pixels, void *tiles, u32 width, u32 height) {
    u16 *out = tiles;

    for (u32 top = 0; top < height; top += TILE_SIDE, pixels += TILE_SIDE * width) {
        for (u32 left = 0; left < width; left += TILE_SIDE, out += TILE_PIXELS) {
            const u32 *line = pixels + left;

            for (u32 row = 0; row < TILE_SIDE; row++, line += width) {
                for (u32 col = 0; col < TILE_SIDE; col++, out++) {
                    u32 rgba = line[col];
                    out[0] = (u16)(rgba << 8 | rgba >> 24);
                    out[TILE_PIXELS] = (u16)(rgba >> 8);
                }
            }
        }
    }

    DCFlushRange(tiles, width * height * sizeof(u32));
}

// Nearly opaque pixels keep 5 bits per colour; the others keep 4 and 3 bits of alpha.
// The alpha goes in the lowest bits, below the colours, as the menu has always written it.
static u16 pack_rgb5a3(u32 rgba) {
    u32 r = rgba >> 24, g = rgba >> 16 & 0xFF, b = rgba >> 8 & 0xFF, a = rgba & 0xFF;

    if (a >= 0xE0) return (u16)(0x8000 | r >> 3 << 10 | g >> 3 << 5 | b >> 3);
    return (u16)(r >> 4 << 11 | g >> 4 << 7 | b >> 4 << 3 | a >> 5);
}

void gx_tile_rgb5a3(const u32 *pixels, void *tiles, u32 width, u32 height) {
    u16 *out = tiles;

    for (u32 top = 0; top < height; top += TILE_SIDE, pixels += TILE_SIDE * width) {
        for (u32 left = 0; left < width; left += TILE_SIDE) {
            const u32 *line = pixels + left;

            for (u32 row = 0; row < TILE_SIDE; row++, line += width) {
                for (u32 col = 0; col < TILE_SIDE; col++) *out++ = pack_rgb5a3(line[col]);
            }
        }
    }

    DCFlushRange(tiles, width * height * sizeof(u16));
}
