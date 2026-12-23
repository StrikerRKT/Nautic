/* Dolphin Boot for Nautic: modified by the Nautic authors on 2026-12-17 (see README.md). */ #include <gctypes.h>

#include "settings_types.h"

// SCREEN RANGE
#define SCREEN_BOUND_TOP 224
#define SCREEN_BOUND_BOTTOM -224
#define SCREEN_BOUND_TOTAL_Y (SCREEN_BOUND_TOP - SCREEN_BOUND_BOTTOM)

#define SCREEN_BOUND_LEFT 320
#define SCREEN_BOUND_RIGHT -320
#define SCREEN_BOUND_TOTAL_X (SCREEN_BOUND_LEFT - SCREEN_BOUND_RIGHT)

#define DRAW_BOUND_TOP 104
#define DRAW_BOUND_BOTTOM 328

#define DRAW_OFFSET_Y 56
#define DRAW_OFFSET_X_SQUARE_ICONS DRAW_OFFSET_Y
#define DRAW_OFFSET_X_BANNERS (DRAW_OFFSET_Y * 3)
#define DRAW_OFFSET_X_SMALL_BANNERS ((DRAW_OFFSET_X_BANNERS * 3) / 4)
#define DRAW_TOTAL_ROWS 4

// ????
// #define GRID_LOAD_MAX_LINES (DRAW_TOTAL_ROWS + 2)

#define GRID_MOVE_SUCCESS 0
#define GRID_MOVE_FAIL 1

#define MAX_COLUMNS_PER_LINE 8
// Dolphin frontend: 480 lines, so one folder of the banner layout (3 per line)
// holds 1,440 entries, more than the 1,365 banners of a version 4 catalogue. About 5.7 KB
// more in .data_empty (MRAM); gm_setup_grid clamps to it.
#define GRID_MAX_LINES 480

typedef struct {
    int pending_count;
    int direction;
    f32 remaining;
} anim_list_t;

typedef struct {
    anim_list_t anims;
    // int relative_index; // relative to top (needed??)
    f32 raw_position_y;
    f32 transparency;
    bool moving_out;
    bool moving_in;
} line_backing_t;

extern menu_grid_type_t menu_grid_type;

extern int columns_per_line;
extern line_backing_t browser_lines[];

// helper
f32 get_position_after(line_backing_t *line_backing);

void grid_setup_columns_per_line();
void grid_setup_func();
void grid_jump_to_slot(int slot);
int grid_dispatch_navigate_up();
int grid_dispatch_navigate_down();
void grid_update_icon_positions();
