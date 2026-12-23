/* Dolphin Boot for Nautic: file added by the Nautic authors on 2026-12-06 (see README.md). */ // USB Gecko link for Dolphin frontend launcher (Slot B, EXI ch 1 dev 0)
#include <stdint.h>
#include <stdbool.h>
#include <gctypes.h>

#include "gecko_link.h"

extern volatile u32 EXI[3][5];

#define GECKO_EXI_CHAN  1
#define GECKO_EXI_DEV   0
#define GECKO_EXI_SPEED 5  // EXI_SPEED_32MHZ

static void gecko_exi_select(void)
{
    EXI[GECKO_EXI_CHAN][0] = (EXI[GECKO_EXI_CHAN][0] & 0x405) |
                             ((1 << GECKO_EXI_DEV) << 7) |
                             (GECKO_EXI_SPEED << 4);
}

static void gecko_exi_deselect(void)
{
    EXI[GECKO_EXI_CHAN][0] &= 0x405;
}

static u32 gecko_exi_imm(u32 data, u32 len)
{
    EXI[GECKO_EXI_CHAN][4] = data;
    EXI[GECKO_EXI_CHAN][3] = ((len - 1) << 4) | (2 << 2) | 1;
    while (EXI[GECKO_EXI_CHAN][3] & 1)
        ;
    return EXI[GECKO_EXI_CHAN][4] >> ((4 - len) * 8);
}

static bool gecko_usb_probe(void)
{
    gecko_exi_select();
    u16 val = gecko_exi_imm(0x9 << 28, 2);
    gecko_exi_deselect();
    return val == 0x470;
}

static bool gecko_tx_byte(u8 byte)
{
    gecko_exi_select();
    u16 val = gecko_exi_imm((0xB << 28) | ((u32)byte << 20), 2);
    gecko_exi_deselect();
    return (val & 0x400) != 0;
}

static bool gecko_tx_check(void)
{
    gecko_exi_select();
    u8 val = gecko_exi_imm(0xC << 28, 1);
    gecko_exi_deselect();
    return !(val & 0x4);
}

static void gecko_send(const void *buf, u32 len)
{
    const u8 *p = (const u8 *)buf;
    for (u32 i = 0; i < len; i++) {
        while (!gecko_tx_byte(p[i])) {
            while (gecko_tx_check())
                ;
        }
    }
}

static void gecko_send_frame(u8 cmd, const void *payload, u16 payload_len)
{
    u8 hdr[3];
    hdr[0] = cmd;
    hdr[1] = (u8)(payload_len >> 8);
    hdr[2] = (u8)(payload_len & 0xFF);
    gecko_send(hdr, 3);
    if (payload_len > 0 && payload != NULL) {
        gecko_send(payload, payload_len);
    }
}

bool gecko_link_probe(void)
{
    return gecko_usb_probe();
}

void gecko_link_launch(u16 game_index)
{
    u8 payload[2];
    payload[0] = (u8)(game_index >> 8);
    payload[1] = (u8)(game_index & 0xFF);
    gecko_send_frame(GECKO_CMD_LAUNCH, payload, 2);
}

void gecko_link_debug(const char *msg, u16 len)
{
    gecko_send_frame(GECKO_CMD_DBG, msg, len);
}
