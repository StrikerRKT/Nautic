/* Dolphin Boot for Nautic: modified by the Nautic authors on 2026-12-22 (see README.md). */ #include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include <stdbool.h>
#include <ogc/system.h>
#include <ogc/lwp_watchdog.h>
#include <ogc/machine/processor.h>

#include "pcg_basic.h"

// Special purpose register indices
#define SPR_ECID_U 924
#define SPR_ECID_M 925
#define SPR_ECID_L 926

// Based on https://github.com/dolphin-emu/dolphin/blob/stable/Source/Core/Core/PowerPC/PowerPC.cpp#L96L98
#define DOLPHIN_ECID_U 0x0d96e200
#define DOLPHIN_ECID_M 0x1840c00d
#define DOLPHIN_ECID_L 0x82bb08e8

bool is_dolphin() {
    if (mfspr(SPR_ECID_U) != DOLPHIN_ECID_U) return FALSE;
    if (mfspr(SPR_ECID_M) != DOLPHIN_ECID_M) return FALSE;
    if (mfspr(SPR_ECID_L) != DOLPHIN_ECID_L) return FALSE;
    return TRUE;
}

u32 generate_random_color() {
    u32 seq = gettick() % 0x20;
    pcg32_srandom(__SYS_GetSystemTime(), 0x97e6 + seq);
    return pcg32_boundedrand(0x00FFFFFF) & 0x00FFFFFF;
}

// True when text finishes with suffix. Walks both backwards from their last character.
bool has_suffix(const char *text, const char *suffix) {
    size_t t = strlen(text), s = strlen(suffix);

    while (s > 0) {
        if (t == 0 || text[--t] != suffix[--s]) return false;
    }
    return true;
}

size_t arrlen(char **arr) {
    size_t k;
    for(k = 0; arr[k] != NULL; k++);
    return k;
}
