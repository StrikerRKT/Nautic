/* Dolphin Boot for Nautic: file added by the Nautic authors from 2026-12-06 to 2026-12-17 (see README.md). */ // Embedded game list blob for cubiboot-new-ui on Dolphin (Dolphin Boot).
//
// The PC (Nautic) writes this blob into the menu DOL as a data section; Dolphin's DOL loader
// places it at GAME_BLOB_ADDR before any code runs. The menu copies everything it needs out of
// it once, at menu start (gm_load_from_blob), so nothing depends on the region afterwards.
//
// Version 3 of the layout below; version 4 (further down) keeps its header fields and
// entries and moves the banners into a catalogue. This tree reads versions 3 and 4, as the
// header's version field says.
#pragma once

#include <gctypes.h>
#include "bnr.h"

#define GAME_BLOB_ADDR    0x81200100  // after the 2 MiB + 32 B IPL payload at 0x81000000
#define GAME_BLOB_LIMIT   0x812F0000  // contract reservedLimit; BS2 uses the top of 0x812Fxxxx
#define GAME_BLOB_MAGIC   0x444C474C  // "DLGL"
#define GAME_BLOB_VERSION 3

#define GAME_BLOB_MAX_ENTRIES 1920    // gm_entry_backing holds 2000; same cap as the SD listing
#define GAME_BLOB_NONE        0xFFFF  // no parent folder (root) / no banner / no initial entry

#define CUBE_LOGO_BLOB_SIZE (352 * 40 * 4) // raw linear RGBA8, as config.ini cube_logo

// The banner catalogue (shared by the loader and the menu).
#define CATALOG_MAGIC        0x43415447  // "CATG"
#define CATALOG_VERSION      1
#define CATALOG_STAGING      0x80500000  // MEM1: BS2's heap later, free during the loader
#define CATALOG_ARAM         0x00800000  // ARAM [8, 16) MiB: not used by BS2
#define CATALOG_ARAM_END     0x01000000
#define CATALOG_HEADER_SIZE  32
#define CATALOG_MAX_BANNERS  1365        // (8 MiB - 32) / 6144
#define CATALOG_STATUS_STAGED 0          // as the PC writes it
#define CATALOG_STATUS_OK     1          // the loader checked the CRC and copied the banners
#define CATALOG_STATUS_BAD    2          // the loader refused it; no banners in ARAM

typedef struct {
    u32 magic;          // CATALOG_MAGIC
    u32 version;        // CATALOG_VERSION
    u32 banner_count;
    u32 banner_size;    // 6144
    u32 payload_bytes;  // banner_count * banner_size
    u32 payload_crc;    // CRC-32 (zlib) of the payload
    u32 status;         // CATALOG_STATUS_*
    u32 loader_ms;      // the loader's check and copy, for the session log
} catalog_hdr_t;        // 32 bytes

typedef enum {
    GAME_BLOB_TYPE_GAME    = 1,  // a GameCube disc image
    GAME_BLOB_TYPE_FOLDER  = 2,  // a folder of the library (navigation)
    GAME_BLOB_TYPE_PROGRAM = 3,  // a stand-alone DOL or ELF
    GAME_BLOB_TYPE_APP     = 4,  // a folder with default.dol (and opening.bnr)
} game_blob_type_t;

#define GAME_BLOB_TEXT_SJIS 0x01  // the text fields are Shift-JIS (Japanese font)

// The original format of the entry's file, as the info box shows it. Only a
// label: how the entry starts still follows its type. 0 (what earlier writers left in this
// byte) and unknown codes keep the label by type (ISO, APP, DOL, DIR).
#define GAME_BLOB_FORMAT_COUNT 12  // 0 unknown, 1 ISO, 2 GCM, 3 RVZ, 4 GCZ, 5 CISO, 6 WIA,
                                   // 7 BIN, 8 DOL, 9 ELF, 10 APP, 11 DIR

typedef struct {
    u32 magic;           // GAME_BLOB_MAGIC
    u32 version;         // GAME_BLOB_VERSION
    u32 header_size;     // sizeof(game_blob_hdr_t)
    u32 entry_count;
    u32 entry_size;      // sizeof(game_blob_entry_t)
    u32 entries_offset;  // from the start of the blob
    u32 banner_count;
    u32 banner_size;     // BNR_PIXELDATA_LEN
    u32 banners_offset;
    u32 logo_offset;     // 0 = no custom boot logo
    u32 logo_size;       // CUBE_LOGO_BLOB_SIZE when present
    u16 initial_entry;   // entry selected when the menu opens, GAME_BLOB_NONE = first
    u16 flags;           // reserved, 0
    u32 total_size;      // the whole blob, header included
    u32 crc32;           // CRC-32 (zlib) of total_size bytes with this field read as 0
    u32 reserved[2];
} game_blob_hdr_t;       // 64 bytes

typedef struct {
    u8   type;           // game_blob_type_t
    u8   disc_num;
    u8   disc_ver;
    u8   bnr_type;       // 0 = BNR1, 1 = BNR2
    u16  parent;         // folder entry index, GAME_BLOB_NONE = root
    u16  banner;         // banner index, GAME_BLOB_NONE = none
    u8   game_id[6];     // games only; zero otherwise
    u8   text_flags;     // GAME_BLOB_TEXT_*
    u8   format;         // GAME_BLOB_FORMAT_*: the format shown in the info box, 0 = by type
    BNRDesc desc;        // 320 bytes: game_name, company, full_game_name, full_company, description
    u8   reserved2[16];
} game_blob_entry_t;     // 352 bytes

// DLGL version 4. Same header fields and
// entries as version 3, plus a catalogue descriptor. Banners are not in the blob: the PC puts
// them in a catalogue data section staged in MEM1 at CATALOG_STAGING, which the loader checks
// (CRC-32) and copies to ARAM [8, 16) MiB before BS2 starts (cubeboot/source/catalog.c). In a
// version 4 blob, banners_offset is the offset of the per-banner CRC-32 table (banner_count
// u32), and fallback_offset that of one banner shown when the catalogue cannot be used.
#define GAME_BLOB_VERSION_CAT 4

typedef struct {
    game_blob_hdr_t base;     // version GAME_BLOB_VERSION_CAT, header_size 96
    u32 catalog_staging;      // CATALOG_STAGING
    u32 catalog_aram;         // CATALOG_ARAM
    u32 catalog_bytes;        // CATALOG_HEADER_SIZE + banner_count * BNR_PIXELDATA_LEN
    u32 catalog_crc;          // CRC-32 of the catalogue's banners (its payload)
    u32 fallback_offset;      // one BNR_PIXELDATA_LEN banner in the blob
    u32 reserved[3];
} game_blob_hdr_v4_t;         // 96 bytes

_Static_assert(sizeof(game_blob_hdr_t) == 64, "DLGL v3 header must be 64 bytes");
_Static_assert(sizeof(game_blob_hdr_v4_t) == 96, "DLGL v4 header must be 96 bytes");
_Static_assert(sizeof(game_blob_entry_t) == 352, "DLGL v3 entry must be 352 bytes");
