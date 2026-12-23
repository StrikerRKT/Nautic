/* Dolphin Boot for Nautic: modified by the Nautic authors on 2026-12-22 (see README.md). */ #include <stdbool.h>

#define PPC_NOP 0x60000000
#define PPC_BLR 0x4e800020

#define ROUND_UP_1K(x) (((x) + 0x400) & ~(0x400 - 1))

u32 generate_random_color();
bool is_dolphin();
bool has_suffix(const char *text, const char *suffix);
size_t arrlen(char **arr);
