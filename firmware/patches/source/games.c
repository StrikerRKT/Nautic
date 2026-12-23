/* Dolphin Boot for Nautic: modified by the Nautic authors from 2026-12-06 to 2026-12-22 (see README.md). */

// The concept here is that we have a thread which can be started and performs 3 actions in order
// 1. List all of the games in target_dir and sort them by name (only including certain file extensions)
// 2. Enumerate all of the games and evaluate if they are valid by checking their headers
// 3. Load assets for each approved path and store them in the auxiliarly data RAM using DMA

// Note that the thread is protected by a mutex
// Also note that the cube animation will return WAIT until step 3. starts running

// Given that assets are stored in "external memory" we need to be able to load them from the ARAM
// We will use a thread to handle queue requeust and loading the assets in the background

// This is how data is stored for file entries...

#include <gctypes.h>

#include "pmalloc/pmalloc.h"
#include "picolibc.h"
#include "reloc.h"
#include "attr.h"

#include "dolphin_os.h"
#include "dolphin_arq.h"
#include "dolphin_dvd.h"
#include "flippy_sync.h"
#include "dvd_threaded.h"

#include "gx_tiles.h"

#include "games.h"
#include "grid.h"
#include "menu.h"
#include "time.h"

#include "emu/tweaks.h"
#include "game_blob.h"
#include "gecko_link.h"

// Dolphin frontend: the ARAM banner catalogue of DLGL version 4 (defined further down).
static bool gm_blob_v4 = false;
static void gm_cat_line_load(int line_num);
static void gm_cat_line_free(int line_num);

#define PRELOAD_LINE_COUNT 2
// 152: every banner of a full Dolphin game list (version 3 layout, at most 151) stays resident.
#define ASSET_BUFFER_COUNT 152

// Swiss maintains a recent-games list at this path (when its "Recent List" option is
// enabled). cubeboot boots games by chainloading swiss-gc.dol with Autoload=, so every
// launch from the menu lands here -- Recent_0 is the most recent. We only READ it (no
// sidecar to write), so there is no SD-write dependency. Entries look like
// "Recent_0=sdc:/Games/Game.iso"; the "<dev>:" prefix is stripped to match our paths.
#define SWISS_RECENT_PATH "/swiss/settings/recent.ini"
#define RECENT_READ_SIZE 512   // Recent_0 is line 2, always well within the first sector

// Globals
int number_of_lines = 4;
int game_backing_count = 0;

static OSMutex game_enum_mutex_obj;
OSMutex *game_enum_mutex = &game_enum_mutex_obj;

char game_enum_path[128] = {0};
bool game_enum_running = false;
// Set by the enum thread: gm_scan_stopped when gm_deinit_thread cut a scan short (it polls
// the mutex between entries), gm_scan_complete at the end of a scan that was not cut. A
// complete list for the folder we are already in is kept by gm_start_thread instead of
// being freed and rebuilt.
static bool gm_scan_stopped = false;
static bool gm_scan_complete = false;

int assets_per_page;
int assets_initial_count;

// TODO: use a log2 malloc copy strategy for this
__attribute_data_lowmem__ static gm_path_entry_t __gm_early_path_list[2000];
__attribute_data_lowmem__ static gm_path_entry_t *__gm_sorted_path_list[2000];
__attribute_data_lowmem__ static gm_file_entry_t *gm_entry_backing[2000];

static u32 gm_entry_count = 0;

// Sliding-window mode for folders with more banners than the pool. While false (<=128
// banners) every banner stays resident in MRAM (the proven cold-boot-safe path, no
// per-scroll work). It flips true once the pool fills during gm_check_files; from then
// banners load/free as lines scroll, re-read straight from disc (bypassing the ARAM
// bnr_cache). Reset per folder scan in gm_check_files.
static bool gm_evict_on_scroll = false;

// Last-played: remember_last_game is defined/patched in main.c. This is the index the
// enum thread asks the menu thread to select (-1 = nothing pending).
int gm_pending_last_played_slot = -1;

// When the cold-boot scan lands in the folder that holds the last-played game, we run that
// scan in sliding-window mode (no resident banner preload) so the menu appears immediately;
// the menu thread then jumps to the game and loads just its window, instead of waiting for
// every banner in the folder to load. gm_last_played_path is the game's full path, read once
// at the start of that scan and reused by gm_match_last_played (no second recent.ini read).
static bool gm_scan_is_last_played = false;
static char gm_last_played_path[MAX_FILE_NAME];

gm_file_entry_t *gm_get_game_entry(int index) {
    if (index >= gm_entry_count) return NULL;
    return gm_entry_backing[index];
}

__attribute_aligned_data_lowmem__ static gm_icon_buf_t gm_icon_pool[ASSET_BUFFER_COUNT] = {};
__attribute_aligned_data_lowmem__ static gm_banner_buf_t gm_banner_pool[ASSET_BUFFER_COUNT] = {};

static inline gm_icon_buf_t *gm_get_icon_buf() {
    for (int i = 0; i < ASSET_BUFFER_COUNT; i++) {
        if (gm_icon_pool[i].used == 0) {
            OSReport("Allocating icon buffer\n");
            gm_icon_pool[i].used = 1;
            return &gm_icon_pool[i];
        }
    }

    return NULL;
}

static inline void gm_free_icon_buf(gm_icon_buf_t *buf) {
    if (buf == NULL) return;
    buf->used = 0;
}

static int gm_count_icon_buf() {
    int count = 0;
    for (int i = 0; i < ASSET_BUFFER_COUNT; i++) {
        if (gm_icon_pool[i].used == 1) count++;
    }

    return count;
}

static inline gm_banner_buf_t *gm_get_banner_buf() {
    for (int i = 0; i < ASSET_BUFFER_COUNT; i++) {
        if (gm_banner_pool[i].used == 0) {
            gm_banner_pool[i].used = 1;
            return &gm_banner_pool[i];
        }
    }

    return NULL;
}

static inline void gm_free_banner_buf(gm_banner_buf_t *buf) {
    if (buf == NULL) return;
    buf->used = 0;
}

static int gm_count_banner_buf() {
    int count = 0;
    for (int i = 0; i < ASSET_BUFFER_COUNT; i++) {
        if (gm_banner_pool[i].used == 1) count++;
    }

    return count;
}

static int gm_count_pending_free() {
    int count = 0;
    for (int i = 0; i < gm_entry_count; i++) {
        gm_file_entry_t *entry = gm_entry_backing[i];
        count += entry->asset.icon.schedule_free;
        count += entry->asset.banner.schedule_free;
    }

    return count;
}

// TODO: swap the icon/banner callback with req->owner checks
static void arq_icon_callback_setup(u32 arq_request_ptr) {
    // OSReport("CALLBACK arq_icon_callback_setup\n");
    ARQRequest *req = (ARQRequest*)arq_request_ptr;
    gm_icon_t *icon = (gm_icon_t*)req;

    icon->state = GM_LOAD_STATE_LOADED;
    DCFlushRange(icon, sizeof(gm_icon_t));
}

static void arq_icon_callback_unload(u32 arq_request_ptr) {
    // OSReport("CALLBACK arq_icon_callback_unload\n");
    ARQRequest *req = (ARQRequest*)arq_request_ptr;
    gm_icon_t *icon = (gm_icon_t*)req;

    icon->state = GM_LOAD_STATE_UNLOADED;
    gm_free_icon_buf(icon->buf);
    DCFlushRange(icon, sizeof(gm_icon_t));
}

static void arq_icon_callback_load(u32 arq_request_ptr) {
    // OSReport("CALLBACK arq_icon_callback_load\n");
    ARQRequest *req = (ARQRequest*)arq_request_ptr;
    gm_icon_t *icon = (gm_icon_t*)req;

    icon->state = GM_LOAD_STATE_LOADED;
    DCFlushRange(icon, sizeof(gm_icon_t));
}

static void arq_banner_callback_setup(u32 arq_request_ptr) {
    // OSReport("CALLBACK arq_banner_callback_setup\n");
    ARQRequest *req = (ARQRequest*)arq_request_ptr;
    gm_banner_t *banner = (gm_banner_t*)req;

    banner->state = GM_LOAD_STATE_LOADED;
    DCFlushRange(banner, sizeof(gm_banner_t));
}

static void arq_banner_callback_unload(u32 arq_request_ptr) {
    // OSReport("CALLBACK arq_banner_callback_unload\n");
    ARQRequest *req = (ARQRequest*)arq_request_ptr;
    gm_banner_t *banner = (gm_banner_t*)req;

    banner->state = GM_LOAD_STATE_UNLOADED;
    gm_free_banner_buf(banner->buf);
    DCFlushRange(banner, sizeof(gm_banner_t));
}

static void arq_banner_callback_load(u32 arq_request_ptr) {
    // OSReport("CALLBACK arq_banner_callback_load\n");
    ARQRequest *req = (ARQRequest*)arq_request_ptr;
    gm_banner_t *banner = (gm_banner_t*)req;

    banner->state = GM_LOAD_STATE_LOADED;
    DCFlushRange(banner, sizeof(gm_banner_t));
}

// asset offload helpers
void gm_icon_setup(gm_icon_t *icon, u32 aram_offset) {
    OSReport("Setting up icon\n");
    icon->aram_offset = aram_offset;
    icon->state = GM_LOAD_STATE_SETUP;

    ARQRequest *req = &icon->req;
    u32 owner = make_type('I', 'X', 'X', 'S');
    u32 type = ARAM_DIR_MRAM_TO_ARAM;
    u32 priority = ARQ_PRIORITY_LOW;
    u32 source = (u32)icon->buf->data;
    u32 dest = aram_offset;
    u32 length = ICON_PIXELDATA_LEN;

    dolphin_ARQPostRequest(req, owner, type, priority, source, dest, length, &arq_icon_callback_setup);
}

void gm_icon_setup_unload(gm_icon_t *icon, u32 aram_offset) {
    icon->aram_offset = aram_offset;
    icon->state = GM_LOAD_STATE_UNLOADING;

    ARQRequest *req = &icon->req;
    u32 owner = make_type('I', 'C', 'O', 'U');
    u32 type = ARAM_DIR_MRAM_TO_ARAM;
    u32 priority = ARQ_PRIORITY_LOW;
    u32 source = (u32)icon->buf->data;
    u32 dest = aram_offset;
    u32 length = ICON_PIXELDATA_LEN;

    dolphin_ARQPostRequest(req, owner, type, priority, source, dest, length, &arq_icon_callback_unload);
}

void gm_icon_load(gm_icon_t *icon) {
    // OSReport("Loading icon %d\n", icon->state);
    if (icon->state == GM_LOAD_STATE_SETUP) {
        OSReport("ERROR: banner is still in setup\n");
    }
    if (icon->state == GM_LOAD_STATE_UNLOADING) {
        OSReport("ERROR: banner is still in unload\n");
    }
    if (icon->state == GM_LOAD_STATE_NONE || icon->state == GM_LOAD_STATE_LOADED) return;
    icon->state = GM_LOAD_STATE_LOADING;

    gm_icon_buf_t *icon_ptr = gm_get_icon_buf();
    if (icon_ptr == NULL) {
        OSReport("ERROR: could not allocate memory\n");
        return;
    }
    icon->buf = icon_ptr;
    DCFlushRange(icon, sizeof(gm_icon_t));

    ARQRequest *req = &icon->req;
    u32 owner = make_type('I', 'C', 'O', 'L');
    u32 type = ARAM_DIR_ARAM_TO_MRAM;
    u32 priority = ARQ_PRIORITY_LOW;
    u32 source = icon->aram_offset;
    u32 dest = (u32)icon->buf->data;
    u32 length = ICON_PIXELDATA_LEN;

    dolphin_ARQPostRequest(req, owner, type, priority, source, dest, length, &arq_icon_callback_load);
}

void gm_icon_free(gm_icon_t *icon) {
    if (icon->state == GM_LOAD_STATE_NONE) return;
    
    if (icon->state == GM_LOAD_STATE_LOADING || icon->state == GM_LOAD_STATE_SETUP) {
        OSReport("ERROR: icon is still loading\n");
        icon->schedule_free = true;
        return;
    }

    icon->state = GM_LOAD_STATE_UNLOADING;
    // memset(icon->buf->data, 0, ICON_PIXELDATA_LEN); // test only
    gm_free_icon_buf(icon->buf);
    icon->buf = NULL;
    icon->state = GM_LOAD_STATE_UNLOADED;
}

// Banners are kept resident in MRAM (no ARAM streaming). The original async
// MRAM<->ARAM unload/reload path corrupts banners on cold boot; with up to
// ASSET_BUFFER_COUNT buffers the visible set fits in MRAM, so ARAM is never used.
// The pixels are already in banner->buf->data (memcpy'd + flushed by gm_load_banner),
// so we just mark the banner LOADED.
void gm_banner_setup(gm_banner_t *banner, u32 aram_offset) {
    banner->aram_offset = aram_offset;
    banner->state = GM_LOAD_STATE_LOADED;
}

void gm_banner_setup_unload(gm_banner_t *banner, u32 aram_offset) {
    // No ARAM unload — keep the banner resident in MRAM (see gm_banner_setup).
    banner->aram_offset = aram_offset;
    banner->state = GM_LOAD_STATE_LOADED;
}

void gm_banner_load(gm_banner_t *banner) {
    // No ARAM reload: banners are loaded straight into MRAM by gm_load_banner and kept
    // resident, so on scroll they are already LOADED and there is nothing to reload.
    (void)banner;
}

void gm_banner_free(gm_banner_t *banner) {
    if (banner->state == GM_LOAD_STATE_NONE || banner->state == GM_LOAD_STATE_UNLOADING) {
        if (banner->state == GM_LOAD_STATE_UNLOADING) OSReport("ERROR: banner is unloading??\n");
        return;
    }
    
    if (banner->state == GM_LOAD_STATE_LOADING || banner->state == GM_LOAD_STATE_SETUP) {
        OSReport("ERROR: banner is still loading\n");
        banner->schedule_free = true;
        return;
    }

    banner->state = GM_LOAD_STATE_UNLOADING;
    // memset(banner->buf->data, 0, BNR_PIXELDATA_LEN); // test only
    gm_free_banner_buf(banner->buf);
    banner->buf = NULL;
    banner->state = GM_LOAD_STATE_UNLOADED;
}

// HEAP
pmalloc_t pmblock;
pmalloc_t *pm = &pmblock;
__attribute_aligned_data_lowmem__ static u8 gm_heap_buffer[2 * 1024 * 1024];

// MACROS
#define gm_malloc(x) pmalloc_memalign(pm, x, 32);
#define gm_free(x) pmalloc_freealign(pm, x);

void gm_init_heap() {
    OSReport("Initializing heap [%x]\n", sizeof(gm_heap_buffer));

    // The asset pools live in the custom .data_lowmem section, which is NOT
    // zero-cleared on a cold boot (PicoBoot/gekko doesn't clear it). Their .used
    // flags therefore come up as random garbage -> gm_get_*_buf either hands out a
    // slot already in use (banner aliasing/corruption) or finds none free (blank
    // banners), and it gets worse the colder the RAM. Zero them explicitly before
    // any asset is loaded.
    memset(gm_banner_pool, 0, sizeof(gm_banner_pool));
    memset(gm_icon_pool, 0, sizeof(gm_icon_pool));

    // Initialise our pmalloc
	pmalloc_init(pm);
	pmalloc_addblock(pm, &gm_heap_buffer[0], sizeof(gm_heap_buffer));
}

#if 0
// png
static void *ok_gm_alloc(void *user_data, size_t size) {
    (void)user_data;
    return pmalloc_malloc(pm, size);
}

static void ok_gm_free(void *user_data, void *memory) {
    (void)user_data;
    pmalloc_free(pm, memory);
}

const ok_png_allocator OK_PNG_GM_ALLOCATOR = {
    .alloc = ok_gm_alloc,
    .free = ok_gm_free,
    .image_alloc = NULL,
};
#endif

typedef struct {
    uint8_t *data;
    size_t size;
    size_t position;
} ok_mem_state_t;
static ok_mem_state_t ok_mem_state;

static size_t ok_mem_read(void *user_data, uint8_t *buffer, size_t length) {
    (void)user_data;
    ok_mem_state_t *state = &ok_mem_state;
    if (state->position + length > state->size) {
        length = state->size - state->position;  // Adjust length to prevent overflow
    }
    memcpy(buffer, state->data + state->position, length);
    state->position += length;
    return length;
}

static bool ok_mem_seek(void *user_data, long count) {
    (void)user_data;
    ok_mem_state_t *state = &ok_mem_state;
    if (state->position + count > state->size || state->position + count < 0) {
        return false;  // Out of bounds
    }
    state->position += count;
    return true;
}

#if 0
static const ok_png_input OK_PNG_MEM_INPUT = {
    .read = ok_mem_read,
    .seek = ok_mem_seek,
};

ok_png gm_png_decode(void *file_buf, size_t file_size) {
    ok_mem_state.data = file_buf;
    ok_mem_state.size = file_size;
    ok_mem_state.position = 0;

    ok_png png = ok_png_read_from_input(OK_PNG_COLOR_FORMAT_RGBA, OK_PNG_MEM_INPUT, file_buf, OK_PNG_GM_ALLOCATOR, NULL);
    return png;
}
#endif

// HELPERS
static char *valid_game_exts[] = {".gcm", ".iso", ".fdi"};
static char *valid_prog_exts[] = {".dol", ".dol+cli"}; // TODO: add .elf

// An "app" is a folder laid out as <dir>/default.dol next to <dir>/opening.bnr. Both names
// are fixed, which is what keeps detection cheap: one open decides it for almost every
// folder, because a plain folder has no opening.bnr and the probe stops there.
#define APP_BANNER_NAME "/opening.bnr"
#define APP_DOL_NAME    "/default.dol"

// Matches the `path` field in gm_path_entry_t and gm_file_entry_t. Not MAX_FILE_NAME (256):
// these paths are copied straight into those fields.
#define GM_PATH_MAX 128

static bool gm_file_exists(const char *path) {
    if (dvd_custom_open((char*)path, FILE_ENTRY_TYPE_FILE, IPC_FILE_FLAG_DISABLECACHE) != 0)
        return false;

    file_status_t *status = dvd_custom_status();
    if (status == NULL || status->result != 0)
        return false;

    dvd_custom_close(status->fd);
    return true;
}

// Decides whether `dir` is an app folder, writing the .dol to boot into `dol_out` (which
// must hold GM_PATH_MAX bytes). opening.bnr is probed first on purpose: it is the rarer
// of the two, so folders that are just folders cost a single failed open and nothing else.
static bool gm_dir_is_app(const char *dir, char *dol_out) {
    char probe[GM_PATH_MAX];

    int len = snprintf(probe, sizeof(probe), "%s" APP_BANNER_NAME, dir);
    if (len < 0 || len >= (int)sizeof(probe)) return false;
    if (!gm_file_exists(probe)) return false;

    len = snprintf(dol_out, GM_PATH_MAX, "%s" APP_DOL_NAME, dir);
    if (len < 0 || len >= GM_PATH_MAX) return false;

    return gm_file_exists(dol_out);
}

// <dir>/default.dol -> <dir>/opening.bnr. Both names are the same length, so a path that
// fit one fits the other.
static void gm_app_banner_path(const char *dol_path, char *out) {
    const char *slash = strrchr(dol_path, '/');
    int dir_len = slash != NULL ? (int)(slash - dol_path) : 0;

    memcpy(out, dol_path, dir_len);
    strcpy(out + dir_len, APP_BANNER_NAME);
}
static gm_file_type_t gm_get_file_type(const char *path) {
    const char *ext = strrchr(path, '.');
    if (ext == NULL) return GM_FILE_TYPE_UNKNOWN;

    for (int i = 0; i < sizeof(valid_game_exts) / sizeof(char*); i++) {
        if (strcasecmp(ext, valid_game_exts[i]) == 0) return GM_FILE_TYPE_GAME;
    }

    for (int i = 0; i < sizeof(valid_prog_exts) / sizeof(char*); i++) {
        if (strcasecmp(ext, valid_prog_exts[i]) == 0) return GM_FILE_TYPE_PROGRAM;
    }

    return GM_FILE_TYPE_UNKNOWN;
}

static void ipl_panic() {
    // TODO: set XFB
    OSReport("PANIC: unknown\n");
    while(1);
}

static char *hidden_file_names[] = {
    // Windows
    "$RECYCLE.BIN",
    "System Volume Information",
    "Recovery",
    // GameCube
    "swiss",
    "MCBACKUP",
};

static bool check_file_hidden(const char *name) {
    if (name[0] == '.') return true;
    if (name[0] == '~') return true;
    
    int length = strlen(name);
    if (name[length - 1] == '~') return true;

    for (int i = 0; i < countof(hidden_file_names); i++) {
        if (strcasecmp(name, hidden_file_names[i]) == 0) return true;
    }

    return false;
}

int gm_cmp_path_entry(const void* ptr_a, const void* ptr_b){
    const gm_path_entry_t *obj_a = *(gm_path_entry_t**)ptr_a;
    const gm_path_entry_t *obj_b = *(gm_path_entry_t**)ptr_b;

    return strcasecmp(obj_a->path, obj_b->path);
}

// DEFS
typedef struct {
    int num_paths;
} gm_list_info;

// 1. func named gm_list_files returns {pointer to path array, number of paths}
// 2. func named gm_check_headers returns {pointer to valid path array, number of valid paths}
// 3. func named gm_load_assets returns {void}

// Before the next go a dealloc function is called to free all of the memory before the thread is started again

gm_list_info gm_list_files(const char *target_dir) {
    // List all of the games in target_dir and sort them by name (only including certain file extensions)
    OSReport("Listing files in %s\n", target_dir);
    u64 start_time = gettime();

    int res = dvd_custom_open(target_dir, FILE_ENTRY_TYPE_DIR, 0);
    if (res != 0) {
        OSReport("PANIC: SD Card could not be opened\n");
        while(1);
    }

    // TODO: if the SD card is not inserted this would be a good place to bail out 
    file_status_t *status = dvd_custom_status();
    if (status->result != 0) {
        OSReport("PANIC: SD Card could not be opened\n");
        while(1);
    }

    uint8_t dir_fd = status->fd;
    OSReport("found readdir fd=%u\n", dir_fd);

    // now list everything
    static GCN_ALIGNED(file_entry_t) ent;
    int path_entry_count = 0;
    char file_full_path_buf[128] = {0};

    // TODO: switch to using DVD Mutex (this is all happening in a thread)
    while(1) {
        int ret = dvd_custom_readdir(&ent, dir_fd);
        if (ret != 0) ipl_panic();
        if (ent.name[0] == 0) break; // end of directory
        if (ent.attrib & FILE_ATTRIB_FLAG_HIDDEN) continue; // skip hidden files
        if (check_file_hidden(ent.name)) continue; // skip hidden files

        // only check file ext for now
        gm_file_type_t file_type = GM_FILE_TYPE_UNKNOWN;
        if (ent.type == FILE_ENTRY_TYPE_DIR) {
            file_type = GM_FILE_TYPE_DIRECTORY;
        } else {
            file_type = gm_get_file_type(ent.name);
        }

        if (file_type == GM_FILE_TYPE_UNKNOWN) continue; // check if the file is valid

#ifdef PRINT_READDIR_NAMES
        // logging
        OSReport("READDIR ent(%u): %s [len=%d]\n", ent.type, ent.name, strlen(ent.name));
#endif

        // combine the path
        strcpy(file_full_path_buf, target_dir);
        strcat(file_full_path_buf, ent.name);
#ifdef PRINT_READDIR_NAMES
        // logging
        OSReport("PATH ent(%u): %s\n", ent.type, file_full_path_buf);
#endif

        // store the path
        gm_path_entry_t *entry = &__gm_early_path_list[path_entry_count];
        strcpy(entry->path, file_full_path_buf);
        entry->type = file_type;

        // setup sort list
        __gm_sorted_path_list[path_entry_count] = entry;
        path_entry_count++;

        if (path_entry_count >= 1920) {
            OSReport("WARNING: Too many files in directory\n");
            break;
        }
    }

    dvd_custom_close(dir_fd);

    f32 runtime = (f32)diff_usec(start_time, gettime()) / 1000.0;
    OSReport("File enum completed! took=%f (%d)\n", runtime, game_backing_count);
    (void)runtime;

    return (gm_list_info){path_entry_count};
}

void gm_sort_files(int path_count) {
    // Sort the paths by name
    u64 start_time = gettime();
    qsort(__gm_sorted_path_list, path_count, sizeof(gm_path_entry_t*), &gm_cmp_path_entry);

    f32 runtime = (f32)diff_usec(start_time, gettime()) / 1000.0;
    OSReport("Sort took=%f\n", runtime);
    (void)runtime;
}
// Left over on an NKit-compressed image once the real extension comes off:
// "Game.nkit.iso" -> "Game.nkit" -> "Game".
#define GM_NKIT_SUFFIX     ".nkit"
#define GM_NKIT_SUFFIX_LEN (sizeof(GM_NKIT_SUFFIX) - 1)

// Title is the .iso/.gcm filename with the extension stripped (matching Swiss), so
// multi-disc games are told apart by the "Disc N" in their filename. Names are expected
// to fit the title box (~28 chars); a longer one is just clipped by the box at draw time
// (no in-code truncation) -- keep filenames short.
static void gm_set_title_from_path(gm_file_entry_t *entry) {
    char *out = entry->desc.fullGameName; // BNR_FULL_TEXT_LEN bytes

    const char *base = strrchr(entry->path, '/');
    base = base ? base + 1 : entry->path;

    const char *dot = strrchr(base, '.');
    int len = dot ? (int)(dot - base) : (int)strlen(base);
    if (len >= BNR_FULL_TEXT_LEN) len = BNR_FULL_TEXT_LEN - 1; // buffer safety only

    memcpy(out, base, len);
    out[len] = '\0';

    // Second pass for NKit images. patches/ has no strncasecmp to link (see the Recent_
    // parser further down), so the tail is compared as a whole string against the NUL
    // just written. Only a ".nkit" sitting immediately before the real extension is
    // taken, which is why a name like "Ver.1.2.iso" keeps its ".2". The strict > leaves
    // a name that is nothing but the suffix alone rather than blanking the title.
    // Always derived from the path, never from the previous title, so the repeated calls
    // on the >128 scroll path cannot eat into the name.
    if (len > (int)GM_NKIT_SUFFIX_LEN &&
        strcasecmp(out + len - GM_NKIT_SUFFIX_LEN, GM_NKIT_SUFFIX) == 0) {
        out[len - GM_NKIT_SUFFIX_LEN] = '\0';
    }
}

// returns amount of space used in aram
static int gm_load_banner(gm_file_entry_t *entry, u32 aram_offset, bool force_unload, bool use_cache) {
    // Offset 0 means "no banner" for a disc image, but it is where an app's opening.bnr
    // legitimately starts, so the flag has to be checked first.
    if (!entry->extra.standalone_bnr && entry->extra.dvd_bnr_offset == 0) return false;
    // Already resident: never re-read or re-allocate. Guards the scroll re-read path so
    // a still-loaded banner can't leak its pool buffer.
    if (entry->asset.banner.state == GM_LOAD_STATE_LOADED) return true;

    __attribute_aligned_data_lowmem__ static BNR banner_buffer;
    // The cache is keyed by the file's path (bnr_cache_key), never by the disc header: two
    // files with the same game id, disc number and version -- a game and a ROM hack of it --
    // have their own banners and used to come back with the same one. An app's path is as
    // good a key as a disc's, so apps go through the cache too.
    //
    // use_cache keeps makeo's bnr_cache for the resident (<=128) path; the >128 scroll
    // re-reads pass use_cache=false so they read straight from disc and never touch ARAM.
    u32 cache_key = use_cache ? bnr_cache_key(entry->path) : 0;
    if (use_cache && bnr_cache_get(cache_key, &banner_buffer))
        goto cached;

    // load the banner
    char bnr_path_buf[GM_PATH_MAX];
    const char *bnr_path = entry->path;
    if (entry->extra.standalone_bnr) {
        gm_app_banner_path(entry->path, bnr_path_buf);
        bnr_path = bnr_path_buf;
    }

    dvd_custom_open((char*)bnr_path, FILE_ENTRY_TYPE_FILE, IPC_FILE_FLAG_DISABLECACHE | IPC_FILE_FLAG_DISABLESPEEDEMU);
    file_status_t *status = dvd_custom_status();
    if (status == NULL || status->result != 0) {
        OSReport("ERROR: could not open file\n");
        return false;
    }

    u32 read_len = sizeof(BNR);
    if (entry->extra.standalone_bnr) {
        // The BNR struct is BNR2-shaped (six BNRDesc, 0x1FA0 bytes); a BNR1 file stops after
        // one (0x1960). Reading the larger size off the smaller file leaves the tail holding
        // the previous banner's bytes, so clamp to the real size and clear first. desc[0] and
        // the pixel data sit inside both, which is why either format works from here on.
        memset(&banner_buffer, 0, sizeof(BNR));
        u32 fsize = (u32)__builtin_bswap64(*(u64*)&status->fsize);
        if (fsize < read_len) read_len = fsize;
    }

    //__attribute_aligned_data_lowmem__ static BNR banner_buffer;
    dvd_threaded_read(&banner_buffer, read_len, entry->extra.dvd_bnr_offset, status->fd);
    dvd_custom_close(status->fd);

    if (entry->extra.standalone_bnr) {
        // 'BNR1' carries one language, 'BNR2' carries six.
        entry->extra.dvd_bnr_type = banner_buffer.magic[3] == '2' ? 1 : 0;
    }

    if (use_cache) bnr_cache_put(cache_key, &banner_buffer);
    cached:

    entry->asset.banner.state = GM_LOAD_STATE_LOADING;
    gm_banner_buf_t *banner_ptr = gm_get_banner_buf();
    if (banner_ptr == NULL) {
        OSReport("ERROR: could not allocate memory\n");
        return false;
    }

    memcpy(&banner_ptr->data[0], &banner_buffer.pixelData[0], BNR_PIXELDATA_LEN);
    DCFlushRange(&banner_ptr->data[0], BNR_PIXELDATA_LEN);
    entry->asset.banner.buf = banner_ptr;
    if (force_unload) {
        gm_banner_setup_unload(&entry->asset.banner, aram_offset);
    } else {
        gm_banner_setup(&entry->asset.banner, aram_offset);
    }

    // TODO: check current language using extra.dvd_bnr_type
    memcpy(&entry->desc, &banner_buffer.desc[0], sizeof(BNRDesc));

    // Override the banner's internal name with the .iso filename (the banner name is
    // identical across discs of the same game). Description/company stay for the info line.
    // An app is the exception: its filename is always default.dol, and it has no sibling
    // disc to tell apart, so the banner's own name is the only useful one.
    if (entry->type != GM_FILE_TYPE_APP)
        gm_set_title_from_path(entry);

    return true;
}

#if 0

// returns amount of space used in aram
static bool gm_load_icon(gm_file_entry_t *entry, u32 aram_offset, bool force_unload) {
    // split path and add png extension
    char icon_path[128];
    strcpy(icon_path, entry->path);
    char *ext = strrchr(icon_path, '.');
    if (ext == NULL) strcat(icon_path, ".png");
    else strcpy(ext, ".png");

    // load the icon
    dvd_custom_open(icon_path, FILE_ENTRY_TYPE_FILE, IPC_FILE_FLAG_DISABLECACHE | IPC_FILE_FLAG_DISABLEFASTSEEK);
    file_status_t *status = dvd_custom_status();
    if (status == NULL || status->result != 0) {
        OSReport("ERROR: could not open icon file: %s\n", icon_path);
        return false;
    }

    // allocate file buffer
    u32 file_size = (u32)__builtin_bswap64(*(u64*)(&status->fsize));
    file_size += 31;
    file_size &= 0xffffffe0;
    void *file_buf = gm_malloc(file_size);

    // read
    dvd_threaded_read(file_buf, file_size, 0, status->fd);
    dvd_custom_close(status->fd);

    ok_png png = gm_png_decode(file_buf, file_size);
    if (png.error_code != OK_PNG_SUCCESS) {
        OSReport("ERROR: could not decode icon file\n");
        return false;
    }

    OSReport("PNG: %d x %d\n", png.width, png.height);
    gm_free(file_buf);

    if (png_width != 32 || png_height != 32) {
        OSReport("ERROR: invalid png size\n");
        return false;
    }

    entry->asset.icon.state = GM_LOAD_STATE_LOADING;
    gm_icon_buf_t *icon_ptr = gm_get_icon_buf();
    if (icon_ptr == NULL) {
        OSReport("ERROR: could not allocate memory\n");
        return false;
    }

    gx_tile_rgb5a3((const u32*)png.data, &icon_ptr->data[0], png.width, png.height);
    DCFlushRange(&icon_ptr->data[0], ICON_PIXELDATA_LEN);
    pmalloc_free(pm, png.data);

    entry->asset.icon.buf = icon_ptr;
    if (force_unload) {
        gm_icon_setup_unload(&entry->asset.icon, aram_offset);
    } else {
        gm_icon_setup(&entry->asset.icon, aram_offset);
    }

    return true;
}

#endif

void gm_check_files(int path_count) {
    // Here we will also check for override assets and matching save icons
    u32 aram_offset = (1 * 1024 * 1024); // 1MB mark

    // Re-evaluate resident-vs-sliding per folder scan (pool is empty here after dealloc).
    gm_evict_on_scroll = false;

    char app_dol_path[GM_PATH_MAX];

    // Enumerate all of the games
    u64 start_time = gettime();
    for (int i = 0; i < path_count; i++) {
        gm_path_entry_t *entry = __gm_sorted_path_list[i];
        // OSReport("Checking header %s [%d]\n", entry->path, entry->type);

        bool force_unload = false;
        if (gm_entry_count - (top_line_num * columns_per_line) > assets_initial_count) {
            force_unload = true;
        }

        if (!OSTryLockMutex(game_enum_mutex)) {
            OSReport("STOPPING GAME LOADING\n");
            gm_scan_stopped = true;
            break;
        }
        OSUnlockMutex(game_enum_mutex);

        // Load assets and store them in the auxiliarly data RAM using DMA
        if (entry->type == GM_FILE_TYPE_GAME) {
            // OSReport("DEBUG: Game Check %d\n", i);
            // check if the banner file exists
            dolphin_game_into_t info = get_game_info(entry->path);
            if (!info.valid) continue;
            OSReport("Found game %s (%d)\n", entry->path, force_unload); // lets do this!

            // create a new entry
            gm_file_entry_t *backing = gm_malloc(sizeof(gm_file_entry_t));
            memset(backing, 0, sizeof(gm_file_entry_t));
            memcpy(backing->path, entry->path, sizeof(backing->path));
            backing->type = GM_FILE_TYPE_GAME;
            gm_set_title_from_path(backing); // title even before the banner loads (>128 sliding window)

            // copy the extra info
            memcpy(backing->extra.game_id, info.game_id, sizeof(backing->extra.game_id));
            backing->extra.disc_num = info.disc_num;
            backing->extra.disc_ver = info.disc_ver;
            backing->extra.dvd_bnr_offset = info.bnr_offset;
            backing->extra.dvd_bnr_type = info.bnr_type;
            backing->extra.dvd_dol_offset = info.dol_offset;
            backing->extra.dvd_fst_offset = info.fst_offset;
            backing->extra.dvd_fst_size = info.fst_size;
            backing->extra.dvd_max_fst_size = info.max_fst_size;

            // load the banner, keeping it resident in MRAM. Once the pool fills (folder
            // has more than ASSET_BUFFER_COUNT games) switch to the sliding window: leave
            // the rest unloaded and let gm_line_load read them from disc on scroll.
            // <=128 games => all resident (the proven, cold-boot-safe path, unchanged).
            if (!gm_evict_on_scroll && gm_count_banner_buf() >= ASSET_BUFFER_COUNT) {
                gm_evict_on_scroll = true;
            }
            // Last-played scan: defer ALL banner loading to the background loader
            // (gm_bg_load_last_played) so the menu can appear and jump to the game first,
            // instead of blocking here until every banner in the folder is read.
            // Banner is normally already cached by get_game_info (read during validation),
            // so this is a cheap cache hit with no extra file open.
            if (!gm_evict_on_scroll && !gm_scan_is_last_played) {
                bool bnr_loaded = gm_load_banner(backing, aram_offset, force_unload, true);
                if (!bnr_loaded) {
                    OSReport("Failed to load banner %s\n", entry->path);
                }
            }
            aram_offset += BNR_PIXELDATA_LEN;

            // load the icon
            backing->asset.use_banner = true;

            // bool icon_loaded = gm_load_icon(backing, aram_offset, force_unload);
            // if (!icon_loaded) {
            //     // OSReport("Failed to load icon %s\n", entry->path);
            //     backing->asset.use_banner = true;
            // } else {
            //     backing->asset.use_banner = false;
            // }
            backing->asset.use_banner = true;
            aram_offset += ICON_PIXELDATA_LEN;

            // set heap pointer
            gm_entry_backing[gm_entry_count] = backing;
            gm_entry_count++;
        } else if (entry->type == GM_FILE_TYPE_DIRECTORY && gm_dir_is_app(entry->path, app_dol_path)) {
            OSReport("Found app %s\n", app_dol_path);

            // The .dol is what gets booted, so it is what the entry points at -- that keeps
            // the boot path identical to a plain homebrew program. The banner is derived
            // from it when it loads.
            gm_file_entry_t *backing = gm_malloc(sizeof(gm_file_entry_t));
            memset(backing, 0, sizeof(gm_file_entry_t));
            strcpy(backing->path, app_dol_path);
            backing->type = GM_FILE_TYPE_APP;
            backing->extra.standalone_bnr = true;

            // Same pool rules as games: resident while there is room, sliding window after.
            if (!gm_evict_on_scroll && gm_count_banner_buf() >= ASSET_BUFFER_COUNT) {
                gm_evict_on_scroll = true;
            }
            if (!gm_evict_on_scroll && !gm_scan_is_last_played) {
                if (!gm_load_banner(backing, aram_offset, force_unload, false)) {
                    OSReport("Failed to load app banner %s\n", app_dol_path);
                }
            }
            aram_offset += BNR_PIXELDATA_LEN;

            backing->asset.use_banner = true;
            aram_offset += ICON_PIXELDATA_LEN;

            gm_entry_backing[gm_entry_count] = backing;
            gm_entry_count++;
        } else if (entry->type == GM_FILE_TYPE_PROGRAM || entry->type == GM_FILE_TYPE_DIRECTORY) {
            OSReport("Found other %s\n", entry->path); // lets do this!

            // create a new entry
            gm_file_entry_t *backing = gm_malloc(sizeof(gm_file_entry_t));
            memset(backing, 0, sizeof(gm_file_entry_t));
            memcpy(backing->path, entry->path, sizeof(backing->path));
            backing->type = entry->type;

            // get the basename (bounded copy: fullGameName is BNR_FULL_TEXT_LEN bytes)
            char *base = strrchr(entry->path, '/');
            const char *name = base ? base + 1 : entry->path;
            int nlen = (int)strlen(name);
            if (nlen >= BNR_FULL_TEXT_LEN) nlen = BNR_FULL_TEXT_LEN - 1;
            memcpy(backing->desc.fullGameName, name, nlen);
            backing->desc.fullGameName[nlen] = '\0';
            if (entry->type == GM_FILE_TYPE_PROGRAM) {
                strcpy(backing->desc.description, "Homebrew Program");
            } else {
                strcpy(backing->desc.description, "Directory");
            }

            // // load the icon
            // bool icon_loaded = gm_load_icon(backing, aram_offset, force_unload);
            // if (!icon_loaded) {
            //     // OSReport("Failed to load icon %s\n", entry->path);
            // }
            backing->asset.use_banner = false;
            aram_offset += ICON_PIXELDATA_LEN;

            // set heap pointer
            gm_entry_backing[gm_entry_count] = backing;
            gm_entry_count++;
        }

        // udelay_threaded(100 * 1000); // test only
        game_backing_count = gm_entry_count;
    }

    OSReport("Total entries = %d\n", gm_entry_count);

    // find multi-disc games
    for (int i = 0; i < gm_entry_count; i++) {
        gm_file_entry_t *entry = gm_entry_backing[i];
        if (entry->type != GM_FILE_TYPE_GAME) continue;
        if (entry->extra.disc_num == 0) continue; // check Disc 2 only

        OSReport("Checking multi-disc %s[%d] (%d)\n", entry->path, i, entry->extra.disc_num);

        for (int j = 0; j < gm_entry_count; j++) {
            gm_file_entry_t *entry2 = gm_entry_backing[j];
            if (entry2->type != GM_FILE_TYPE_GAME) continue;
            if (entry2 == entry) continue;

            // check if the game is multi-disc
            bool is_same_game = memcmp(entry->extra.game_id, entry2->extra.game_id, 6) == 0;
            bool is_different_disc = entry->extra.disc_num != entry2->extra.disc_num;
            if (is_same_game && is_different_disc) {
                OSReport("Found multi-disc %s[%d] (%d)\n", entry2->path, j, entry2->extra.disc_num);
                entry->second = entry2;
                entry2->second = entry;
            }
        }
    }

    f32 runtime = (f32)diff_usec(start_time, gettime()) / 1000.0;
    OSReport("Header check took=%f\n", runtime);
    (void)runtime;
}

void gm_line_load(int line_num) {
    // OSReport("Line load %d\n", line_num);
    if (is_running_dolphin && gm_blob_v4) { gm_cat_line_load(line_num); return; }

    for (int i = 0; i < columns_per_line; i++) {
        int index = (line_num * columns_per_line) + i;
        if (index >= gm_entry_count) break;

        gm_file_entry_t *entry = gm_entry_backing[index];
        if (entry->type == GM_FILE_TYPE_GAME || entry->type == GM_FILE_TYPE_APP) {
            gm_icon_load(&entry->asset.icon);
            if (gm_evict_on_scroll) {
                // sliding window (>128): re-read from disc, no bnr_cache => no ARAM.
                // gm_load_banner guards against re-loading an already-resident banner.
                gm_load_banner(entry, 0, false, false);
            } else {
                gm_banner_load(&entry->asset.banner); // no-op: <=128 stays resident
            }
        } else {
            gm_icon_load(&entry->asset.icon);
        }
    }
}

void gm_line_free(int line_num) {
    if (is_running_dolphin && gm_blob_v4) { gm_cat_line_free(line_num); return; }
    // <=128: banners stay resident in MRAM (no per-scroll free + ARAM reload, which
    // corrupted banners on cold boot). Buffers are released by the folder-change dealloc.
    if (!gm_evict_on_scroll) return;

    // >128 sliding window: free this off-screen line so its buffers return to the pool
    // for the lines scrolling into view (gm_line_load re-reads those from disc).
    for (int i = 0; i < columns_per_line; i++) {
        int index = (line_num * columns_per_line) + i;
        if (index >= gm_entry_count) break;

        gm_file_entry_t *entry = gm_entry_backing[index];
        if (entry->type == GM_FILE_TYPE_GAME || entry->type == GM_FILE_TYPE_APP) {
            gm_banner_free(&entry->asset.banner);
        }
    }
}

void gm_line_changed(int delta) {
    // OSReport("Line changed %+d\n", delta);

    // int previous_line_num = top_line_num;
    int new_line_num = top_line_num + delta;

    // two slots should be processed, one to load and one to unload

    // get number of lines to process. Free BEFORE load so the >128 sliding window always
    // has a free pool buffer for the line scrolling in (no-op order for the <=128 path).
    if (delta < 0) {
        // unload from the bottom
        int unload_line = new_line_num + DRAW_TOTAL_ROWS + PRELOAD_LINE_COUNT;
        if (unload_line < number_of_lines) {
            // OSReport("DEBUG: Unload line %d\n", unload_line);
            gm_line_free(unload_line);
        }

        int load_line = new_line_num - PRELOAD_LINE_COUNT + 1;
        if (load_line >= 0) {
            // OSReport("DEBUG: Load line %d\n", load_line);
            gm_line_load(load_line);
        }
    } else if (delta > 0) {
        // unload from the top
        int unload_line = new_line_num - PRELOAD_LINE_COUNT;
        if (unload_line >= 0) {
            // OSReport("DEBUG: Unload line %d\n", unload_line);
            gm_line_free(unload_line);
        }

        int load_line = new_line_num + DRAW_TOTAL_ROWS + PRELOAD_LINE_COUNT - 1;
        if (load_line < number_of_lines) {
            // OSReport("DEBUG: Load line %d\n", load_line);
            gm_line_load(load_line);
        }
    }

    // int icon_buf_count = gm_count_icon_buf();
    // int banner_buf_count = gm_count_banner_buf();

    // OSReport("icon buf count = %d\n", icon_buf_count);
    // OSReport("banner buf count = %d\n", banner_buf_count);

    // int pending_free = gm_count_pending_free();
    // OSReport("pending free = %d\n", pending_free);
}

// so grid can check if load/unload is possible
bool gm_can_move() {
    return true;
}

// ===== Last played =========================================================

// Strip the "<dev>:" device prefix Swiss writes (e.g. "sdc:/Games/x.iso" -> "/Games/x.iso")
// so the path matches cubeboot's internal entry paths. Returns the value unchanged if there
// is no prefix.
static const char *gm_strip_device(const char *value) {
    const char *colon = strchr(value, ':');
    return colon != NULL ? colon + 1 : value;
}

// The slash separating the browsed folder from the list entry a recent path maps to.
// A file sits in its parent folder; an app's default.dol maps to the app-folder entry,
// which sits one level further up -- recognized, like the enumerator does, by the
// opening.bnr sibling (a bare default.dol without one is a plain program entry).
static char *gm_recent_entry_slash(char *path) {
    char *last_slash = strrchr(path, '/');
    if (last_slash == NULL) return NULL;
    if (strcasecmp(last_slash, APP_DOL_NAME) != 0) return last_slash;

    char banner[GM_PATH_MAX];
    gm_app_banner_path(path, banner);
    if (!gm_file_exists(banner)) return last_slash;

    for (char *p = last_slash - 1; p >= path; p--)
        if (*p == '/') return p;
    return last_slash; // malformed (no slash before the app folder)
}

// Read Swiss's recent list and return the most-recently-played path into `out`. Swiss
// writes entries newest-first ("Recent_0=...", "Recent_1=..."), so we walk the lines
// top-to-bottom and return the first that maps to a list entry: a game image or a .dol
// (a plain homebrew program and an app's default.dol alike -- everything the browser can
// re-select). "dvd:" lines are skipped: a physical disc has no list entry to come back to
// (its screen is reached by Z), so it must not shadow the SD entries below it. Uses the
// synchronous DI read so it is safe both pre-thread (startup folder selection) and on the
// enum thread (matching). Returns false if the option is off, the file is missing/empty,
// or it holds no usable entry (e.g. Swiss's "Recent List" setting is disabled).
static bool gm_read_last_played(char *out, int out_len) {
    static GCN_ALIGNED(char) rbuf[RECENT_READ_SIZE];
    memset(rbuf, 0, sizeof(rbuf));

    if (dvd_custom_open(SWISS_RECENT_PATH, FILE_ENTRY_TYPE_FILE, IPC_FILE_FLAG_DISABLECACHE) != 0) return false;
    file_status_t *status = dvd_custom_status();
    if (status == NULL || status->result != 0) return false;
    int r = dvd_read(rbuf, sizeof(rbuf) - 1, 0, status->fd);
    dvd_custom_close(status->fd);
    if (r != 0) return false;
    rbuf[sizeof(rbuf) - 1] = '\0';

    char *p = rbuf;
    while (*p != '\0') {
        // terminate the current line (paths may contain spaces, so only stop at CR/LF)
        char *eol = p;
        while (*eol != '\0' && *eol != '\r' && *eol != '\n') eol++;
        char saved = *eol;
        *eol = '\0';

        if (strncmp(p, "Recent_", 7) == 0) {
            char *eq = strchr(p, '=');
            // "dvd:" is machine-written by Swiss, always lowercase -- plain strncmp is
            // enough (and patches/ has no strncasecmp implementation to link).
            if (eq != NULL && strncmp(eq + 1, "dvd:", 4) != 0) {
                const char *path = gm_strip_device(eq + 1);
                gm_file_type_t type = path[0] != '\0' ? gm_get_file_type(path) : GM_FILE_TYPE_UNKNOWN;
                if (type == GM_FILE_TYPE_GAME || type == GM_FILE_TYPE_PROGRAM) {
                    strncpy(out, path, out_len - 1);
                    out[out_len - 1] = '\0';
                    return true;
                }
            }
        }

        if (saved == '\0') break;               // last line, no trailing newline
        p = eol + 1;
        while (*p == '\r' || *p == '\n') p++;   // skip the line break(s)
    }
    return false;
}

// Cold-boot startup folder: when a last-played game is saved, return the folder that
// CONTAINS it, so the menu opens wherever that game lives -- including letter/genre
// subfolders, not just default_folder. Returns NULL (caller falls back to default_folder)
// when the option is off, nothing is saved, or the folder can't be opened.
char *gm_last_played_folder(void) {
    static char folder_buf[MAX_FILE_NAME];
    if (!remember_last_game) return NULL;
    if (!gm_read_last_played(folder_buf, sizeof(folder_buf))) return NULL;

    // strip down to the folder whose listing holds the entry (an app strips two levels)
    char *last_slash = gm_recent_entry_slash(folder_buf);
    if (last_slash == NULL) return NULL;        // malformed (no slash)
    if (last_slash == folder_buf) {
        folder_buf[1] = '\0';                   // entry at root -> "/"
    } else {
        *last_slash = '\0';                     // "/a/b/Game.iso" -> "/a/b"
    }

    // verify the folder still exists; otherwise fall back to the default
    if (dvd_custom_open(folder_buf, FILE_ENTRY_TYPE_DIR, 0) != 0) return NULL;
    dvd_custom_close(dvd_custom_status()->fd);
    return folder_buf;
}

// Run once, at the very start of the cold-boot scan (before gm_check_files), to decide
// whether this folder is the one holding the last-played game. If so it arms
// gm_scan_is_last_played (so gm_check_files skips the resident banner preload and the menu
// appears immediately) and stashes the game's path for gm_match_last_played. One-shot: only
// the first cold-boot folder pre-selects; later navigation is unaffected. `folder` is the
// folder being scanned, with a trailing slash (game_enum_path).
static void gm_arm_last_played(const char *folder) {
    static bool consumed = false;
    gm_scan_is_last_played = false;
    if (!remember_last_game || consumed) return;
    consumed = true;

    if (!gm_read_last_played(gm_last_played_path, sizeof(gm_last_played_path))) return;

    // Only arm if we actually landed in the entry's folder (pre-thread normally ensures
    // this). Derive that folder (keep the trailing slash) and compare to the scanned one.
    char game_folder[MAX_FILE_NAME];
    strcpy(game_folder, gm_last_played_path);
    char *slash = gm_recent_entry_slash(game_folder);
    if (slash == NULL) return;
    slash[1] = '\0';                                // "/Games/x.iso" -> "/Games/"
    if (strcasecmp(game_folder, folder) == 0) {
        gm_scan_is_last_played = true;
    }
}

// After gm_check_files, if this scan was armed, find the last-played game among the scanned
// entries and stash its index for the menu thread to select. Runs on the enum thread.
static void gm_match_last_played() {
    if (!gm_scan_is_last_played) return;

    for (int i = 0; i < gm_entry_count; i++) {
        gm_file_entry_t *e = gm_entry_backing[i];
        if (e == NULL) continue;
        // Games, apps and plain programs all boot through Swiss and land in its recent
        // list; their entry paths are all the booted file's path, so one compare fits all.
        if (e->type != GM_FILE_TYPE_GAME && e->type != GM_FILE_TYPE_APP && e->type != GM_FILE_TYPE_PROGRAM) continue;
        // Case-INSENSITIVE: the folder is opened via FAT (case-insensitive), so Swiss can
        // record a path whose casing differs from the on-disc directory entry. A
        // case-sensitive compare would open the right folder yet fail to highlight.
        if (strcasecmp(e->path, gm_last_played_path) == 0) {
            gm_pending_last_played_slot = i;
            return;
        }
    }

    // Armed but the game wasn't found (e.g. it failed validation): we ran in sliding-window
    // mode, so nothing is resident. Fall back to slot 0 so gm_apply still loads the top
    // window and the menu isn't left with blank banners until the user scrolls.
    gm_pending_last_played_slot = 0;
}

// Load every game banner on one line directly (used by the background loader). use_cache
// keeps the ARAM bnr_cache for the resident path; the >ASSET_BUFFER_COUNT sliding path passes
// false. gm_load_banner is a no-op for an already-resident banner, so re-calls are cheap.
// Icons are intentionally left to the menu thread (gm_line_load on scroll), so the only pool
// the background loader touches is the banner pool -- no contention with the live menu.
static void gm_bg_load_line(int line_num, bool use_cache) {
    for (int i = 0; i < columns_per_line; i++) {
        int index = (line_num * columns_per_line) + i;
        if (index >= gm_entry_count) break;
        gm_file_entry_t *entry = gm_entry_backing[index];
        // Apps use the same banner pool; gm_load_banner itself skips the ARAM cache
        // for them (standalone_bnr), so use_cache can pass through unchanged.
        if (entry->type == GM_FILE_TYPE_GAME || entry->type == GM_FILE_TYPE_APP) {
            gm_load_banner(entry, 0, false, use_cache);
        }
    }
}

// Background banner loader for the last-played folder. Runs on the enum thread AFTER the (fast,
// banner-less) scan. It loads the selected game's on-screen window FIRST so that game's banner
// appears almost immediately, then fills the rest of the folder while the menu is already
// interactive (the cursor is already on the game via gm_apply_pending_last_played).
// game_enum_running stays true throughout so a boot (Start -> gm_deinit_thread) still joins this
// thread; navigation/boot interrupt it via game_enum_mutex.
static void gm_bg_load_last_played(int target_slot) {
    // Count banner-bearing entries (games AND apps -- both take a pool buffer): only
    // <=ASSET_BUFFER_COUNT fit resident.
    int game_count = 0;
    for (int i = 0; i < gm_entry_count; i++) {
        int type = gm_entry_backing[i]->type;
        if (type == GM_FILE_TYPE_GAME || type == GM_FILE_TYPE_APP) game_count++;
    }
    bool resident = (game_count <= ASSET_BUFFER_COUNT);
    // >pool: must use the sliding window (banners load/free on scroll). <=pool: stay resident
    // so scrolling never re-reads once filled.
    gm_evict_on_scroll = !resident;

    if (target_slot < 0) target_slot = 0;

    // Mirror grid_jump_to_slot's top-line clamp so the window we load matches what's shown.
    int start = target_slot / columns_per_line;
    int max_start = number_of_lines - DRAW_TOTAL_ROWS;
    if (max_start < 0) max_start = 0;
    if (start > max_start) start = max_start;
    if (start < 0) start = 0;

    int first = start - PRELOAD_LINE_COUNT;
    if (first < 0) first = 0;
    int last = start + DRAW_TOTAL_ROWS + PRELOAD_LINE_COUNT;
    if (last >= number_of_lines) last = number_of_lines - 1;

    // 1) Selected game's window first -> its banner is ready almost immediately.
    for (int l = first; l <= last; l++) gm_bg_load_line(l, resident);

    // >pool: the rest stream in on scroll (sliding window); nothing more to preload.
    if (!resident) return;

    // 2) Fill the rest of the folder resident, so later scrolling is instant. Poll the enum
    // mutex each line so gm_deinit_thread (boot/navigation) can stop us promptly.
    for (int l = 0; l < number_of_lines; l++) {
        if (l >= first && l <= last) continue;            // window already loaded
        if (!OSTryLockMutex(game_enum_mutex)) {           // stop requested
            gm_scan_stopped = true;
            return;
        }
        OSUnlockMutex(game_enum_mutex);
        gm_bg_load_line(l, resident);
    }
}

// Menu-thread side of the jump. The pending slot is set only after the grid is fully built
// (gm_match_last_played), so this fires immediately -- the cursor lands on the last game right
// away (even while its banner is still loading in the background), so pressing Start boots the
// right game. Banners are loaded by the background loader on the enum thread; the jump only
// touches menu-thread state (cursor/scroll), so the two never contend.
void gm_apply_pending_last_played() {
    if (gm_pending_last_played_slot < 0) return;

    int slot = gm_pending_last_played_slot;
    gm_pending_last_played_slot = -1;
    if (slot >= gm_entry_count) return;

    grid_jump_to_slot(slot);
}

#if 0
void gm_debug_func() {
    int icon_buf_count = gm_count_icon_buf();
    int banner_buf_count = gm_count_banner_buf();

    OSReport("icon buf count = %d\n", icon_buf_count);
    OSReport("banner buf count = %d\n", banner_buf_count);

    for (int i = 0; i < gm_entry_count; i++) {
        gm_file_entry_t *entry = gm_entry_backing[i];
        OSReport("Entry %d: %s\n", i, entry->path);

        if (entry->type == GM_FILE_TYPE_GAME) {
            // banner buf
            OSReport("Banner: %p (%d)\n", entry->asset.banner.buf, entry->asset.banner.state);
        }
    }
}
#endif

void gm_setup_grid(int line_count, bool initial) {
    grid_setup_columns_per_line();

    number_of_lines = (line_count + (columns_per_line - 1)) / columns_per_line;
    // Never past browser_lines (MAX_LINES in grid.c); entries beyond the last line are
    // not shown rather than written past the array.
    if (number_of_lines > GRID_MAX_LINES) {
        number_of_lines = GRID_MAX_LINES;
    }
    if (number_of_lines < 4) {
        number_of_lines = 4;
    }

    assets_per_page = columns_per_line * DRAW_TOTAL_ROWS;
    assets_initial_count = assets_per_page + (PRELOAD_LINE_COUNT * columns_per_line); // assuming we start at the top

    if (initial) {
        // Setup the grid
        grid_setup_func();
    }
}

// Cold boot: the starting folder is decided HERE, on the enum thread, not in
// pre_thread_init. That hook runs too early for the memory card slot readers: on EXI
// channels 0/1 the BIOS still owns the channel, so the very first SD access fails and
// falls back to the root -- which silently disabled default_folder and
// remember_last_game on slot A/B while SD2SP2 (channel 2, uncontended) kept working.
// This thread is where the root listing already loads from, so its first access is the
// one that works. Same reads, same order, just later.
static bool gm_cold_boot_resolve = false;
extern char* resolve_default_folder(void);

// Custom "GAMECUBE" boot text (config.ini cube_logo). The file is RAW linear RGBA8,
// exactly 352x40x4 = 56320 bytes, top-left origin -- NOT a PNG: the tree no longer
// carries a PNG decoder (upng and ok_png were both dropped upstream), so the pixel
// conversion happens on the PC. Loaded here on the
// enum thread for the same reason as the cold-boot folder above: at the pre_thread_init
// hook the BIOS still owns EXI 0/1 and a slot A/B reader's first access would fail.
// Runs once, before any banner I/O, so it lands before the boot animation needs it.
#define CUBE_LOGO_WIDTH  352
#define CUBE_LOGO_HEIGHT 40
#define CUBE_LOGO_SIZE   (CUBE_LOGO_WIDTH * CUBE_LOGO_HEIGHT * 4)
extern char cube_logo_path[];
extern u8 *cube_text_tex;
extern void mod_cube_text(void);
__attribute_aligned_data_lowmem__ static u8 cube_logo_tiled[CUBE_LOGO_SIZE];
static void gm_load_cube_logo(void) {
    static bool attempted = false;
    if (attempted) return;
    attempted = true;

    if (cube_logo_path[0] == '\0') return;

    OSReport("Loading cube logo: %s\n", cube_logo_path);
    if (dvd_custom_open(cube_logo_path, FILE_ENTRY_TYPE_FILE, IPC_FILE_FLAG_DISABLECACHE) != 0) return;
    file_status_t *status = dvd_custom_status();
    if (status == NULL || status->result != 0) {
        OSReport("ERROR: could not open cube logo\n");
        return;
    }

    u32 fsize = (u32)__builtin_bswap64(*(u64*)&status->fsize);
    if (fsize != CUBE_LOGO_SIZE) {
        OSReport("ERROR: cube logo must be %d bytes of raw RGBA8, got %u\n", CUBE_LOGO_SIZE, fsize);
        dvd_custom_close(status->fd);
        return;
    }

    u8 *file_buf = gm_malloc(CUBE_LOGO_SIZE);
    if (file_buf == NULL) {
        dvd_custom_close(status->fd);
        return;
    }

    int r = dvd_read(file_buf, CUBE_LOGO_SIZE, 0, status->fd);
    dvd_custom_close(status->fd);
    if (r != 0) {
        OSReport("ERROR: cube logo read failed (%d)\n", r);
        gm_free(file_buf);
        return;
    }

    // The converter flushes the destination itself.
    gx_tile_rgba8((const u32*)file_buf, cube_logo_tiled, CUBE_LOGO_WIDTH, CUBE_LOGO_HEIGHT);
    gm_free(file_buf);

    cube_text_tex = cube_logo_tiled;
    mod_cube_text();
}

// CRC-32 (zlib polynomial), nibble table: the blob check runs once per menu start.
static u32 gm_blob_crc32(u32 crc, const u8 *p, u32 n) {
    static const u32 tab[16] = {
        0x00000000, 0x1DB71064, 0x3B6E20C8, 0x26D930AC, 0x76DC4190, 0x6B6B51F4, 0x4DB26158, 0x5005713C,
        0xEDB88320, 0xF00F9344, 0xD6D6A3E8, 0xCB61B38C, 0x9B64C2B0, 0x86D3D2D4, 0xA00AE278, 0xBDBDF21C,
    };
    for (u32 i = 0; i < n; i++) {
        crc ^= p[i];
        crc = tab[crc & 0x0F] ^ (crc >> 4);
        crc = tab[crc & 0x0F] ^ (crc >> 4);
    }
    return crc;
}

static void gm_blob_error(const char *why) {
    OSReport("Dolphin game blob rejected: %s\n", why);
    char msg[48];
    int n = snprintf(msg, sizeof(msg), "BLOB:ERR:%s", why);
    if (n > 0) gecko_link_debug(msg, (u16)n);
}

// A range [offset, offset + size) of the blob, checked against its total size without overflow.
static bool gm_blob_range_ok(u32 offset, u32 size, u32 total) {
    return offset <= total && size <= total - offset && (offset % 32) == 0;
}

static gm_file_type_t gm_blob_menu_type(const game_blob_entry_t *e) {
    switch (e->type) {
    case GAME_BLOB_TYPE_GAME:   return GM_FILE_TYPE_GAME;
    case GAME_BLOB_TYPE_FOLDER: return GM_FILE_TYPE_DIRECTORY;
    // An app without a banner draws like a program (the DOL icon); with one, like a game.
    case GAME_BLOB_TYPE_APP:    return e->banner == GAME_BLOB_NONE ? GM_FILE_TYPE_PROGRAM : GM_FILE_TYPE_APP;
    default:                    return GM_FILE_TYPE_PROGRAM;
    }
}

// The square-icon layout shows a 32x32 icon per entry. The DLGL carries
// banners only, so the icon is derived from the banner: the whole 96x32 banner scaled to a
// third (32x11, alpha-weighted 3x3 average) and centred, transparent above and below. The
// banner keeps its proportions and nothing is cut; the info panel still shows the full banner.
// Both images are RGB5A3 in 4x4 tiles.
static inline u32 gm_rgb5a3_index(u32 x, u32 y, u32 width) {
    return (((y >> 2) * (width >> 2) + (x >> 2)) << 4) + ((y & 3) << 2) + (x & 3);
}

static void gm_icon_from_banner(const u16 *banner, u16 *icon) {
    // Exact lookup tables for the RGB5A3 channel expansions (the same integer results as
    // c * 255 / 31, c * 17 and a * 255 / 7), so no division runs per sample. Version 4 derives
    // icons while scrolling, 8 per line; the divisions cost about 0.7 ms per icon.
    static u8 x5[32], x3[8];
    if (x5[31] == 0) {
        for (u32 c = 0; c < 32; c++) x5[c] = (u8)(c * 255 / 31);
        for (u32 c = 0; c < 8; c++) x3[c] = (u8)(c * 255 / 7);
    }
    memset(icon, 0, ICON_PIXELDATA_LEN);
    const u32 rows = 11, top = (32 - rows) / 2;
    for (u32 oy = 0; oy < rows; oy++) {
        for (u32 ox = 0; ox < 32; ox++) {
            // Opaque samples (alpha 255, the usual case) are summed apart and weighted once.
            u32 sr = 0, sg = 0, sb = 0, sa = 0, n = 0, or_ = 0, og = 0, ob = 0, on = 0;
            for (u32 dy = 0; dy < 3; dy++) {
                u32 y = oy * 3 + dy;
                if (y >= 32) break;
                for (u32 dx = 0; dx < 3; dx++) {
                    u16 p = banner[gm_rgb5a3_index(ox * 3 + dx, y, 96)];
                    if (p & 0x8000) {
                        or_ += x5[(p >> 10) & 31]; og += x5[(p >> 5) & 31]; ob += x5[p & 31]; on++;
                    } else {
                        u32 a = x3[(p >> 12) & 7];
                        sr += ((p >> 8) & 15) * 17 * a; sg += ((p >> 4) & 15) * 17 * a; sb += (p & 15) * 17 * a; sa += a;
                    }
                    n++;
                }
            }
            sr += or_ * 255; sg += og * 255; sb += ob * 255; sa += on * 255;
            u16 out = 0;
            if (sa > 0) {
                u32 r = sr / sa, g = sg / sa, b = sb / sa, a = sa / n;
                out = a >= 0xF0 ? (u16)(0x8000 | ((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3))
                                : (u16)(((a >> 5) << 12) | ((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4));
            }
            icon[gm_rgb5a3_index(ox, top + oy, 32)] = out;
        }
    }
}

// Entries of the whole blob after the last successful read (READY reports this, once).
static int gm_blob_entry_total = 0;

// Set after the first blob read, whatever its outcome (cube_text_tex is final by then).
volatile bool gm_blob_first_read = false;

// The name of the folder shown (its entry's gameName), empty at the root; the menu header shows it.
char gm_folder_title[33] = {0};
bool gm_folder_title_sjis = false; // Shift-JIS: drawn with the BIOS's own (Japanese) font

// The blob index of the folder game_enum_path names (its last "e<i>" element), or NONE for the
// root and for anything that is not a folder entry of this blob.
static u16 gm_blob_path_parent(const game_blob_entry_t *entries, u32 count) {
    size_t len = strlen(game_enum_path);
    if (len < 3 || game_enum_path[len - 1] != '/') return GAME_BLOB_NONE;
    int start = (int)len - 2;
    while (start > 0 && game_enum_path[start] != '/') start--;
    if (game_enum_path[start] != '/' || game_enum_path[start + 1] != 'e') return GAME_BLOB_NONE;
    u32 index = 0;
    for (int k = start + 2; k < (int)len - 1; k++) {
        char c = game_enum_path[k];
        if (c < '0' || c > '9' || index > GAME_BLOB_MAX_ENTRIES) return GAME_BLOB_NONE;
        index = index * 10 + (u32)(c - '0');
    }
    if (index >= count || entries[index].type != GAME_BLOB_TYPE_FOLDER) return GAME_BLOB_NONE;
    return (u16)index;
}

// ===== Dolphin frontend: the ARAM banner catalogue (DLGL version 4) =====================
// The loader copied the catalogue to ARAM (cubeboot/source/catalog.c). Banners are read from
// there into the existing pool only for the lines on screen and the PRELOAD_LINE_COUNT lines
// around them (upstream's sliding window), or for the whole folder when it fits the pool. Each
// banner is checked against its CRC-32 in the blob; a banner that fails, a timeout or a refused
// catalogue shows the blob's fallback banner and is reported once over Gecko (CAT:ERR). In v4
// every entry has a pool buffer of its own, so freeing a line never pulls a banner from another.
static bool gm_cat_checked = false;      // the ARAM header was read in this menu process
static bool gm_cat_ok = false;           // banners may be read from ARAM
static const u32 *gm_cat_crcs = NULL;    // the blob's per-banner CRC-32 table
static const u8 *gm_cat_fallback = NULL; // the blob's fallback banner
static u32 gm_cat_count = 0;
static u32 gm_cat_errors = 0;
static OSMutex gm_cat_mutex;
static bool gm_cat_mutex_ready = false;
static volatile bool gm_cat_bsy;
static ARQRequest gm_cat_req;
static void gm_cat_cb(u32 r) { (void)r; gm_cat_bsy = false; }

static void gm_cat_say2(const char *fmt, u32 a, u32 b) {
    char msg[48];
    int n = snprintf(msg, sizeof(msg), fmt, a, b);
    if (n > 0) gecko_link_debug(msg, (u16)n);
}

// One read through BS2's own ARQ queue, bounded at 500 ms (the tweaks.c pattern). A request
// that timed out may still land later, so the catalogue is not used again in this process.
static bool gm_cat_read(u32 aram, void *dst, u32 len) {
    if (!gm_cat_ok) return false;
    gm_cat_bsy = true;
    DCInvalidateRange(dst, len);
    dolphin_ARQPostRequest(&gm_cat_req, CATALOG_MAGIC, ARAM_DIR_ARAM_TO_MRAM, ARQ_PRIORITY_LOW, aram, (u32)dst, len, &gm_cat_cb);
    u64 start = gettime();
    while (gm_cat_bsy) {
        if (diff_msec(start, gettime()) > 500) {
            gm_cat_ok = false;
            gecko_link_debug("CAT:ERR:timeout", 15);
            return false;
        }
        OSYieldThread();
    }
    DCInvalidateRange(dst, len);
    return true;
}

// Once per menu process: the header the loader left in ARAM must say it checked and copied
// this very catalogue (count and CRC as the blob names them).
static void gm_cat_check(const game_blob_hdr_v4_t *h4) {
    if (!gm_cat_mutex_ready) {
        OSInitMutex(&gm_cat_mutex);
        gm_cat_mutex_ready = true;
    }
    if (gm_cat_checked) return;
    gm_cat_checked = true;
    static catalog_hdr_t aram_hdr __attribute__((aligned(32)));
    const char *why = NULL;
    gm_cat_ok = true;
    if (!gm_cat_read(CATALOG_ARAM, &aram_hdr, sizeof(aram_hdr))) why = "read";
    else if (aram_hdr.magic != CATALOG_MAGIC) why = "missing";
    else if (aram_hdr.status != CATALOG_STATUS_OK) why = "loader";
    else if (aram_hdr.banner_count != h4->base.banner_count || aram_hdr.payload_crc != h4->catalog_crc) why = "mismatch";
    if (why != NULL) {
        gm_cat_ok = false;
        char msg[32];
        int n = snprintf(msg, sizeof(msg), "CAT:ERR:%s", why);
        if (n > 0) gecko_link_debug(msg, (u16)n);
        return;
    }
    gm_cat_say2("CAT:OK:%u,%u", aram_hdr.banner_count, aram_hdr.loader_ms);
}

static void gm_cat_fill(const gm_file_entry_t *entry, u8 *data) {
    u32 idx = entry->cat_banner;
    bool good = false;
    if (gm_cat_ok && idx < gm_cat_count &&
        gm_cat_read(CATALOG_ARAM + CATALOG_HEADER_SIZE + idx * BNR_PIXELDATA_LEN, data, BNR_PIXELDATA_LEN)) {
        good = (gm_blob_crc32(0xFFFFFFFF, data, BNR_PIXELDATA_LEN) ^ 0xFFFFFFFF) == gm_cat_crcs[idx];
        if (!good && gm_cat_errors++ < 4) gm_cat_say2("CAT:ERR:crc:%u,%u", idx, gm_cat_errors);
    }
    if (!good) memcpy(data, gm_cat_fallback, BNR_PIXELDATA_LEN);
    DCFlushRange(data, BNR_PIXELDATA_LEN);
}

static void gm_cat_free_entry(gm_file_entry_t *entry) {
    if (entry->asset.banner.state == GM_LOAD_STATE_LOADED) {
        gm_free_banner_buf(entry->asset.banner.buf);
        entry->asset.banner.buf = NULL;
        entry->asset.banner.state = GM_LOAD_STATE_UNLOADED;
    }
    if (entry->asset.icon.state == GM_LOAD_STATE_LOADED) {
        gm_free_icon_buf(entry->asset.icon.buf);
        entry->asset.icon.buf = NULL;
        entry->asset.icon.state = GM_LOAD_STATE_NONE; // the grid reads icon.buf for any other state
    }
}

// Pool exhausted (a jump left lines loaded): free what is not in the window around the top line.
static void gm_cat_reclaim(void) {
    int lo = (top_line_num - PRELOAD_LINE_COUNT) * columns_per_line;
    int hi = (top_line_num + DRAW_TOTAL_ROWS + PRELOAD_LINE_COUNT) * columns_per_line;
    for (int i = 0; i < gm_entry_count; i++) {
        if (i < lo || i >= hi) gm_cat_free_entry(gm_entry_backing[i]);
    }
}

static void gm_cat_load_entry(gm_file_entry_t *entry) {
    if (entry->cat_banner == GAME_BLOB_NONE || entry->asset.banner.state == GM_LOAD_STATE_LOADED) return;
    gm_banner_buf_t *buf = gm_get_banner_buf();
    if (buf == NULL && gm_evict_on_scroll) { gm_cat_reclaim(); buf = gm_get_banner_buf(); }
    if (buf == NULL) return;
    gm_cat_fill(entry, &buf->data[0]);
    entry->asset.banner.buf = buf;
    entry->asset.banner.state = GM_LOAD_STATE_LOADED;
    if (menu_grid_type == MENU_GRID_SQUARE_ICONS) {
        gm_icon_buf_t *icon = gm_get_icon_buf();
        if (icon != NULL) {
            gm_icon_from_banner((const u16 *)&buf->data[0], (u16 *)&icon->data[0]);
            DCFlushRange(&icon->data[0], ICON_PIXELDATA_LEN);
            entry->asset.icon.buf = icon;
            entry->asset.icon.state = GM_LOAD_STATE_LOADED;
        }
    }
}

static void gm_cat_line_load(int line_num) {
    OSLockMutex(&gm_cat_mutex);
    for (int i = 0; i < columns_per_line; i++) {
        int index = line_num * columns_per_line + i;
        if (index < 0 || index >= gm_entry_count) break;
        gm_cat_load_entry(gm_entry_backing[index]);
    }
    OSUnlockMutex(&gm_cat_mutex);
}

static void gm_cat_line_free(int line_num) {
    if (!gm_evict_on_scroll) return; // the whole folder is resident
    OSLockMutex(&gm_cat_mutex);
    for (int i = 0; i < columns_per_line; i++) {
        int index = line_num * columns_per_line + i;
        if (index < 0 || index >= gm_entry_count) break;
        gm_cat_free_entry(gm_entry_backing[index]);
    }
    OSUnlockMutex(&gm_cat_mutex);
}

// After the grid of a folder is set up (enum thread): the whole folder when its banners fit the
// pool, else the window around the entry the menu opens on.
static void gm_cat_after_grid(void) {
    if (!gm_blob_v4) return;
    u64 start = gettime();
    int with_banner = 0;
    for (int i = 0; i < gm_entry_count; i++) {
        if (gm_entry_backing[i]->cat_banner != GAME_BLOB_NONE) with_banner++;
    }
    gm_evict_on_scroll = with_banner > ASSET_BUFFER_COUNT;
    int first = 0, last = number_of_lines - 1;
    if (gm_evict_on_scroll) {
        int slot = gm_pending_last_played_slot >= 0 ? gm_pending_last_played_slot : 0;
        int top = slot / columns_per_line;
        int max_top = number_of_lines - DRAW_TOTAL_ROWS;
        if (max_top < 0) max_top = 0;
        if (top > max_top) top = max_top;
        first = top - PRELOAD_LINE_COUNT;
        last = top + DRAW_TOTAL_ROWS + PRELOAD_LINE_COUNT - 1;
        if (first < 0) first = 0;
        if (last >= number_of_lines) last = number_of_lines - 1;
    }
    int loaded = 0;
    for (int l = first; l <= last; l++) {
        gm_cat_line_load(l);
        loaded += columns_per_line;
    }
    gm_cat_say2("CAT:LOAD:%u,%u", (u32)gm_count_banner_buf(), diff_msec(start, gettime()));
    (void)loaded;
}

// Reads the DLGL v3 blob (game_blob.h). Every field is checked against the blob's own size and
// the contract's limit before anything is copied, and the whole blob must match its CRC-32: a
// blob that fails is refused as a whole (the menu then shows no entries and the PC is told why
// over Gecko). Entries and banners are copied into the menu's own heap and banner pool, so the
// region is not needed afterwards.
static int gm_load_from_blob(void) {
    const game_blob_hdr_t *hdr = (const game_blob_hdr_t *)GAME_BLOB_ADDR;
    DCInvalidateRange((void *)GAME_BLOB_ADDR, sizeof(game_blob_hdr_t));

    if (hdr->magic != GAME_BLOB_MAGIC) {
        OSReport("No game blob at %08x (magic=%08x)\n", GAME_BLOB_ADDR, hdr->magic);
        gm_blob_error("magic");
        return -1;
    }
    // Version 4 keeps its banners in the ARAM catalogue; the rest is version 3's layout.
    const bool v4 = hdr->version == GAME_BLOB_VERSION_CAT;
    const game_blob_hdr_v4_t *h4 = (const game_blob_hdr_v4_t *)hdr;
    if ((hdr->version != GAME_BLOB_VERSION && !v4) ||
        hdr->header_size != (v4 ? sizeof(game_blob_hdr_v4_t) : sizeof(game_blob_hdr_t)) ||
        hdr->entry_size != sizeof(game_blob_entry_t) || hdr->banner_size != BNR_PIXELDATA_LEN) {
        gm_blob_error("version");
        return -1;
    }

    const u32 total = hdr->total_size;
    if (total < hdr->header_size || total > GAME_BLOB_LIMIT - GAME_BLOB_ADDR ||
        hdr->entry_count > GAME_BLOB_MAX_ENTRIES || hdr->banner_count > (v4 ? CATALOG_MAX_BANNERS : ASSET_BUFFER_COUNT) ||
        !gm_blob_range_ok(hdr->entries_offset, hdr->entry_count * sizeof(game_blob_entry_t), total) ||
        !gm_blob_range_ok(hdr->banners_offset, hdr->banner_count * (v4 ? 4 : BNR_PIXELDATA_LEN), total) ||
        (v4 && (h4->catalog_aram != CATALOG_ARAM || h4->catalog_staging != CATALOG_STAGING ||
                h4->catalog_bytes != CATALOG_HEADER_SIZE + hdr->banner_count * BNR_PIXELDATA_LEN ||
                !gm_blob_range_ok(h4->fallback_offset, BNR_PIXELDATA_LEN, total))) ||
        (hdr->logo_offset != 0 && (hdr->logo_size != CUBE_LOGO_BLOB_SIZE || !gm_blob_range_ok(hdr->logo_offset, hdr->logo_size, total)))) {
        gm_blob_error("bounds");
        return -1;
    }

    DCInvalidateRange((void *)GAME_BLOB_ADDR, total);
    const u8 *blob = (const u8 *)GAME_BLOB_ADDR;
    static const u8 zero_crc[4] = {0, 0, 0, 0};
    const u32 crc_at = (u32)((const u8 *)&hdr->crc32 - blob);
    u32 crc = 0xFFFFFFFF;
    crc = gm_blob_crc32(crc, blob, crc_at);
    crc = gm_blob_crc32(crc, zero_crc, 4);
    crc = gm_blob_crc32(crc, blob + crc_at + 4, total - crc_at - 4);
    if ((crc ^ 0xFFFFFFFF) != hdr->crc32) {
        gm_blob_error("crc");
        return -1;
    }

    // The custom boot logo travels in the blob (352x40 linear RGBA8, the
    // cube_logo format) and replaces the "GAMECUBE" text once per menu process, as
    // gm_load_cube_logo does from storage on hardware. Its size was checked above. This
    // worker starts in pre_thread_init, before menu_init loads the text model, so only the
    // texture pointer is set here: pre_menu_init waits for this first read (gm_blob_first_read)
    // and swaps the texture on the menu thread itself.
    static bool logo_applied = false;
    if (!logo_applied && hdr->logo_offset != 0) {
        logo_applied = true;
        gx_tile_rgba8((const u32*)(blob + hdr->logo_offset), cube_logo_tiled, CUBE_LOGO_WIDTH, CUBE_LOGO_HEIGHT);
        cube_text_tex = cube_logo_tiled;
    }

    const u32 count = hdr->entry_count;
    OSReport("Dolphin game blob v%u: %u entries, %u banners, %u bytes\n", hdr->version, count, hdr->banner_count, total);
    gm_blob_v4 = v4;
    if (v4) {
        gm_cat_count = hdr->banner_count;
        gm_cat_crcs = (const u32 *)(blob + hdr->banners_offset);
        gm_cat_fallback = blob + h4->fallback_offset;
        gm_cat_check(h4);
    }
    const game_blob_entry_t *entries = (const game_blob_entry_t *)(blob + hdr->entries_offset);
    const u8 *banners = blob + hdr->banners_offset;
    gm_banner_buf_t *banner_slot[ASSET_BUFFER_COUNT] = {0};
    static gm_icon_buf_t *icon_slot[ASSET_BUFFER_COUNT]; // static: keeps the worker's stack small
    memset(icon_slot, 0, sizeof(icon_slot));
    gm_blob_entry_total = (int)count;

    // The folder shown: game_enum_path is "/" or "/e<i>/.../e<j>/", built from blob indices when
    // a folder is entered and popped by "..". Anything that is not a folder of this blob falls
    // back to the root.
    // The initial entry may be inside folders. On the first read of a menu
    // process the path is built from its parent chain (checked: folders of this blob, no loop,
    // bounded depth) so the menu opens in that folder; a bad chain keeps the top level.
    static bool initial_path_applied = false;
    if (!initial_path_applied) {
        initial_path_applied = true;
        u16 chain[24];
        int depth = 0;
        u16 at = hdr->initial_entry < count ? entries[hdr->initial_entry].parent : GAME_BLOB_NONE;
        while (at != GAME_BLOB_NONE && at < count && entries[at].type == GAME_BLOB_TYPE_FOLDER && depth < 24) {
            chain[depth++] = at;
            at = entries[at].parent;
        }
        if (depth > 0 && at == GAME_BLOB_NONE) {
            char path[sizeof(game_enum_path)];
            int len = 1;
            path[0] = '/';
            path[1] = 0;
            for (int d = depth - 1; d >= 0 && len > 0; d--) {
                int n = snprintf(&path[len], sizeof(path) - (size_t)len, "e%u/", chain[d]);
                len = (n > 0 && len + n < (int)sizeof(path) - 8) ? len + n : -1; // room left for an entry name
            }
            if (len > 0) strcpy(game_enum_path, path);
        }
    }

    u16 parent = gm_blob_path_parent(entries, count);
    if (parent == GAME_BLOB_NONE && strcmp(game_enum_path, "/") != 0) {
        strcpy(game_enum_path, "/");
    }
    gm_folder_title[0] = 0;
    if (parent != GAME_BLOB_NONE) {
        memcpy(gm_folder_title, entries[parent].desc.gameName, sizeof(gm_folder_title) - 1);
        gm_folder_title[sizeof(gm_folder_title) - 1] = 0;
        gm_folder_title_sjis = (entries[parent].text_flags & GAME_BLOB_TEXT_SJIS) != 0;
    }

    for (u32 i = 0; i < count; i++) {
        const game_blob_entry_t *e = &entries[i];
        if (e->parent != parent) continue;

        gm_file_entry_t *backing = gm_malloc(sizeof(gm_file_entry_t));
        if (backing == NULL) break;
        memset(backing, 0, sizeof(gm_file_entry_t));

        int path_len = snprintf(backing->path, sizeof(backing->path), "%se%u", game_enum_path, i);
        if (path_len <= 0 || path_len >= (int)sizeof(backing->path) - 1) {
            gm_free(backing); // too deep to enter and come back: not shown (the PC caps the depth)
            continue;
        }

        backing->type = gm_blob_menu_type(e);
        backing->blob_index = (u16)i;
        backing->text_sjis = (e->text_flags & GAME_BLOB_TEXT_SJIS) != 0;
        backing->format = e->format < GAME_BLOB_FORMAT_COUNT ? e->format : 0;

        memcpy(backing->extra.game_id, e->game_id, 6);
        backing->extra.disc_num = e->disc_num;
        backing->extra.disc_ver = e->disc_ver;
        backing->extra.dvd_bnr_type = e->bnr_type;
        memcpy(&backing->desc, &e->desc, sizeof(BNRDesc));
        backing->cat_banner = GAME_BLOB_NONE;

        if (v4) {
            // Read from the ARAM catalogue by gm_cat_after_grid and the sliding window.
            if (e->banner < hdr->banner_count) {
                backing->cat_banner = e->banner;
                backing->extra.dvd_bnr_offset = 1; // non-zero marks banner present
                backing->asset.banner.state = GM_LOAD_STATE_UNLOADED;
                backing->asset.use_banner = true;
            }
        } else if (e->banner < hdr->banner_count) {
            gm_banner_buf_t *buf = banner_slot[e->banner];
            if (buf == NULL) {
                buf = gm_get_banner_buf();
                if (buf != NULL) {
                    memcpy(&buf->data[0], banners + (u32)e->banner * BNR_PIXELDATA_LEN, BNR_PIXELDATA_LEN);
                    DCFlushRange(&buf->data[0], BNR_PIXELDATA_LEN);
                    banner_slot[e->banner] = buf;
                }
            }
            if (buf != NULL && menu_grid_type == MENU_GRID_SQUARE_ICONS) {
                gm_icon_buf_t *icon = icon_slot[e->banner];
                if (icon == NULL) {
                    icon = gm_get_icon_buf();
                    if (icon != NULL) {
                        gm_icon_from_banner((const u16 *)&buf->data[0], (u16 *)&icon->data[0]);
                        DCFlushRange(&icon->data[0], ICON_PIXELDATA_LEN);
                        icon_slot[e->banner] = icon;
                    }
                }
                if (icon != NULL) {
                    backing->asset.icon.buf = icon;
                    backing->asset.icon.state = GM_LOAD_STATE_LOADED;
                }
            }
            if (buf != NULL) {
                backing->extra.dvd_bnr_offset = 1; // non-zero marks banner present
                backing->asset.banner.buf = buf;
                backing->asset.banner.state = GM_LOAD_STATE_LOADED;
                backing->asset.use_banner = true;
            }
        }

        gm_entry_backing[gm_entry_count] = backing;
        gm_entry_count++;
        game_backing_count = gm_entry_count;
    }

    // The entry the PC asks to show selected (the last one launched); the menu thread moves
    // the cursor there through the same path as remember_last_game.
    static bool initial_applied = false;
    if (!initial_applied && hdr->initial_entry != GAME_BLOB_NONE) {
        initial_applied = true;
        for (u32 v = 0; v < gm_entry_count; v++) {
            if (gm_entry_backing[v]->blob_index == hdr->initial_entry) {
                gm_pending_last_played_slot = (int)v;
                break;
            }
        }
    }

    return (int)gm_entry_count;
}

void *gm_thread_worker(void* param) {
    gm_scan_stopped = false;
    gm_scan_complete = false;

    if (is_running_dolphin) {
        bool has_gecko = gecko_link_probe();
        int loaded = gm_load_from_blob();
        gm_blob_first_read = true; // pre_menu_init may now apply the boot logo
        gm_setup_grid(gm_entry_count, true);
        gm_cat_after_grid(); // banners of a version 4 blob come from ARAM
        gm_scan_complete = true;
        game_enum_running = false;
        DCFlushRange((void*)OSRoundDown32B((u32)&game_enum_running), 4);
        // Once per menu process: the first load. Entering and leaving folders reads the blob
        // again (re-checked, CRC included) but is not a new READY.
        static bool ready_sent = false;
        if (has_gecko && !ready_sent) {
            ready_sent = true;
            char msg[32];
            int n = snprintf(msg, sizeof(msg), "READY:%d", loaded < 0 ? loaded : gm_blob_entry_total);
            if (n > 0) gecko_link_debug(msg, (u16)n);
        }
        return NULL;
    }

    gm_load_cube_logo();

    if (gm_cold_boot_resolve) {
        gm_cold_boot_resolve = false;
        const char *resolved = gm_last_played_folder();
        if (resolved == NULL)
            resolved = resolve_default_folder();
        strcpy(game_enum_path, resolved);
        if (game_enum_path[strlen(game_enum_path) - 1] != '/')
            strcat(game_enum_path, "/");
        OSReport("Cold boot folder: %s\n", game_enum_path);
    }

    const char *target = &game_enum_path[0];
    if (target == NULL || strlen(target) == 0) {
        OSReport("ERROR: target is NULL\n");
        return NULL;
    }

    // Scan ONLY the folder we land in, then draw its list. The menu draws from
    // game_backing_count (populated by gm_check_files), so the default_folder appears
    // immediately -- that is the instant cold boot. Other folders are read on demand when
    // opened (banners load on first visit, then stay cached for the session).
    //
    // There is deliberately NO whole-card background warm. Warming every folder up front
    // needs its own dedicated banner buffer (so it can't race the live menu's banner_buffer),
    // and that extra 8KB buffer is exactly what grew the loader image and broke launching
    // swiss-gc.dol from a folder (the boot hard-reset to the console IPL). The instant boot
    // comes from scanning just this folder -- not from the warm -- so dropping the warm keeps
    // the speed and fixes the regression.
    gm_list_info list_info = gm_list_files(target);
    gm_setup_grid(list_info.num_paths, true);
    gm_sort_files(list_info.num_paths);

    // Decide BEFORE loading banners whether this is the last-played folder: if so gm_check_files
    // skips the resident preload (sliding-window mode) so the menu appears immediately and only
    // the selected game's window is loaded afterwards.
    gm_arm_last_played(target);
    gm_check_files(list_info.num_paths);
    gm_setup_grid(gm_entry_count, false);

    // Pre-select the last-played game and, for that scan, load its banner window in the
    // background: the menu jumps to the game first (cursor + its banner), then the rest of
    // the folder's banners fill in here while the menu is already interactive.
    gm_match_last_played();
    if (gm_scan_is_last_played) {
        gm_bg_load_last_played(gm_pending_last_played_slot);
    }

    gm_scan_complete = !gm_scan_stopped;
    game_enum_running = false;
    // DCBlockStore((void*)OSRoundDown32B((u32)&game_enum_running));
    DCFlushRange((void*)OSRoundDown32B((u32)&game_enum_running), 4);

    // pmalloc_dump_stats(pm);
    return NULL;
}

void gm_init_thread() {
    OSInitMutex(game_enum_mutex);
}

// match https://github.com/projectPiki/pikmin2/blob/snakecrowstate-work/include/Dolphin/OS/OSThread.h#L55-L74
static OSThread thread_obj;
static u8 thread_stack[32 * 1024]; // TODO: move to lowmem slab?
void gm_start_thread(const char *target) {
    if (game_enum_running) {
        OSReport("ERROR: game enum thread is already running\n");
        return;
    }

    // The folder shown right now, taken before the ".." case below rewrites
    // game_enum_path in place; the same-folder test further down compares against this.
    char previous_path[128];
    strcpy(previous_path, game_enum_path);

    // NULL is the cold-boot start: the real folder is resolved on the worker (see
    // gm_cold_boot_resolve above). "/" is only what the header shows until then.
    if (target == NULL) {
        gm_cold_boot_resolve = true;
        target = "/";
    }

    // pop one path element
    if (strcmp(target, "..") == 0) {
        OSReport("Previous path...\n");
        // zero the last char
        game_enum_path[strlen(game_enum_path) - 1] = 0;

        // find the last slash
        char *last_slash = strrchr(game_enum_path, '/');
        if (last_slash != NULL) {
            *last_slash++ = 0;
        }

        if (strlen(game_enum_path) == 0) {
            OSReport("ERROR: cannot go back any further\n");
            game_enum_path[0] = '/';
            game_enum_path[1] = 0;
        }

        target = game_enum_path;
    }

    char path[128];
    strcpy(path, target);
    if (path[strlen(path) - 1] != '/') {
        strcat(path, "/");
    }

    // Same folder, list already complete: keep it. Leaving for the disc screen (Z) and
    // coming back, or a lid event, restarts enumeration on the folder we never left, and
    // freeing and rescanning it re-opened every ISO twice (header + banner) for a list that
    // had not changed. A scan that was cut short (gm_deinit_thread mid-way) is not complete
    // and is redone, as before.
    if (gm_scan_complete && gm_entry_count > 0 && strcmp(path, previous_path) == 0) {
        OSReport("Same folder %s, keeping the list\n", path);
        return;
    }

    OSReport("Starting game thread %s\n", path);
    strcpy(game_enum_path, path);

    game_enum_running = true;
    DCBlockStore((void*)OSRoundDown32B((u32)&game_enum_running));
    
    // OSUnlockMutex(game_enum_mutex);

    if (gm_entry_count > 0) {
        for (int i = 0; i < gm_entry_count; i++) {
            gm_file_entry_t *entry = gm_entry_backing[i];
            // Games AND apps hold a banner buffer (gm_check_files gives apps one too). The
            // old GAME-only test leaked every app's slot on each folder change, until the
            // 128-slot pool was all leaks and no banner could load any more.
            gm_icon_free(&entry->asset.icon);
            if (entry->type == GM_FILE_TYPE_GAME || entry->type == GM_FILE_TYPE_APP)
                gm_banner_free(&entry->asset.banner);
            gm_free(entry);
        }
        gm_entry_count = 0;
    }

    // Every entry is gone, so nothing can own a pool slot now: reset the pools outright
    // rather than trust the per-entry frees. A slot that slipped through (a schedule_free
    // nobody services, a free path missing a type) would otherwise be lost for the session.
    memset(gm_banner_pool, 0, sizeof(gm_banner_pool));
    memset(gm_icon_pool, 0, sizeof(gm_icon_pool));

    number_of_lines = 0;
    DCBlockStore((void*)OSRoundDown32B((u32)&number_of_lines));

    game_backing_count = 0;
    DCBlockStore((void*)OSRoundDown32B((u32)&game_backing_count));

    // Start the thread
    u32 thread_stack_size = sizeof(thread_stack);
    void *thread_stack_top = thread_stack + thread_stack_size;
    s32 thread_priority = DEFAULT_THREAD_PRIO + 3;

    dolphin_OSCreateThread(&thread_obj, gm_thread_worker, NULL, thread_stack_top, thread_stack_size, thread_priority, 0);
    dolphin_OSResumeThread(&thread_obj);
}


void gm_deinit_thread() {
    if (game_enum_running) {
        OSReport("Stopping file enum\n");
        OSLockMutex(game_enum_mutex);
        OSReport("Waiting for thread to exit, %d\n", game_enum_running);
        OSJoinThread(&thread_obj, NULL);
        OSReport("File enum done\n");
        OSUnlockMutex(game_enum_mutex);
    }
}

