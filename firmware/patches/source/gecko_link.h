/* Dolphin Boot for Nautic: file added by the Nautic authors on 2026-12-06 (see README.md). */ // USB Gecko link for Dolphin frontend launcher (Slot B, EXI ch 1 dev 0)
#pragma once

#include <gctypes.h>
#include <stdbool.h>

#define GECKO_CMD_HELLO  0x10
#define GECKO_CMD_LAUNCH 0x13
#define GECKO_CMD_DBG    0xDB

#define GECKO_TYPE_GC    0x01

bool gecko_link_probe(void);
void gecko_link_launch(u16 game_index);
void gecko_link_debug(const char *msg, u16 len);
