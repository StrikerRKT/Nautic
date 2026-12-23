/* Dolphin Boot for Nautic: file added by the Nautic authors on 2026-12-17 (see README.md). */ // Dolphin frontend: the banner catalogue.
//
// The PC puts the menu's banners in a DOL data section at CATALOG_STAGING (MEM1). Dolphin's
// DOL loader places it there before any code runs; BS2 later uses that memory as its heap, so
// just before BS2 starts this copies it to ARAM [8, 16) MiB, which BS2 does not use.
// The payload's CRC-32 is checked first; a catalogue that fails is not
// copied and its header goes to ARAM with CATALOG_STATUS_BAD, so the menu shows the fallback
// banner and tells the PC. Without a catalogue (earlier layouts, real hardware)
// nothing is done.
//
// Keep the values in step with patches/source/game_blob.h (CATALOG_*, catalog_hdr_t).
#include <gccore.h>
#include <ogc/aram.h>
#include <ogc/lwp_watchdog.h>
#include <string.h>

#include "catalog.h"

#define CATALOG_MAGIC        0x43415447u
#define CATALOG_VERSION      1u
#define CATALOG_STAGING      0x80500000u
#define CATALOG_ARAM         0x00800000u
#define CATALOG_ARAM_END     0x01000000u
#define CATALOG_HEADER_SIZE  32u
#define CATALOG_BANNER_SIZE  6144u
#define CATALOG_MAX_BANNERS  1365u
#define CATALOG_STATUS_OK    1u
#define CATALOG_STATUS_BAD   2u
#define CATALOG_DMA_CHUNK    0x10000u

typedef struct {
    u32 magic, version, banner_count, banner_size, payload_bytes, payload_crc, status, loader_ms;
} catalog_hdr_t;

static u32 catalog_crc32(const u8 *p, u32 n) {
    static u32 table[256];
    if (table[1] == 0) {
        for (u32 i = 0; i < 256; i++) {
            u32 c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
    }
    u32 c = 0xFFFFFFFFu;
    for (u32 i = 0; i < n; i++) c = table[(c ^ p[i]) & 0xFF] ^ (c >> 8);
    return c ^ 0xFFFFFFFFu;
}

static void catalog_dma(u32 mram, u32 aram, u32 len) {
    AR_StartDMA(AR_MRAMTOARAM, mram, aram, len);
    while (AR_GetDMAStatus());
}

void catalog_stage(bool is_running_dolphin) {
    if (!is_running_dolphin) return;
    const catalog_hdr_t *staged = (const catalog_hdr_t *)CATALOG_STAGING;
    DCFlushRange((void *)CATALOG_STAGING, CATALOG_HEADER_SIZE);
    if (staged->magic != CATALOG_MAGIC) return;

    static catalog_hdr_t out __attribute__((aligned(32)));
    memcpy(&out, staged, sizeof(out));
    u64 start = gettime();
    bool ok = staged->version == CATALOG_VERSION && staged->banner_size == CATALOG_BANNER_SIZE
        && staged->banner_count <= CATALOG_MAX_BANNERS
        && staged->payload_bytes == staged->banner_count * CATALOG_BANNER_SIZE
        && CATALOG_HEADER_SIZE + staged->payload_bytes <= CATALOG_ARAM_END - CATALOG_ARAM;
    if (ok) {
        const u8 *payload = (const u8 *)CATALOG_STAGING + CATALOG_HEADER_SIZE;
        DCFlushRange((void *)payload, staged->payload_bytes);
        ok = catalog_crc32(payload, staged->payload_bytes) == staged->payload_crc;
    }
    if (ok) {
        for (u32 off = 0; off < staged->payload_bytes; off += CATALOG_DMA_CHUNK) {
            u32 len = staged->payload_bytes - off < CATALOG_DMA_CHUNK ? staged->payload_bytes - off : CATALOG_DMA_CHUNK;
            catalog_dma(CATALOG_STAGING + CATALOG_HEADER_SIZE + off, CATALOG_ARAM + CATALOG_HEADER_SIZE + off, (len + 31) & ~31u);
        }
    }
    out.status = ok ? CATALOG_STATUS_OK : CATALOG_STATUS_BAD;
    out.loader_ms = diff_msec(start, gettime());
    DCFlushRange(&out, sizeof(out));
    catalog_dma((u32)&out, CATALOG_ARAM, sizeof(out));
}
