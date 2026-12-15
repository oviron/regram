// The C interface of the widget engine (Telegram.Rust\widgets): the sandbox a widget's scripts run in, the validator
// its page goes through, and the renderer that lays the page out, whose display lists the caller draws.
//
// Strings are UTF-8 with their length, borrowed for the call, never NUL-terminated. Callbacks may come from any thread,
// and must not throw.
#pragma once

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

// A null `data` is none where a value is optional, else empty.
typedef struct TgwBytes {
    const uint8_t* data;
    size_t size;
} TgwBytes;

typedef struct TgwPair {
    TgwBytes key;
    TgwBytes value;
} TgwPair;

// Where bytes go: `put` copies them before it returns.
typedef struct TgwSink {
    void* context;
    void (*put)(void* context, TgwBytes bytes);
} TgwSink;

// What only the OS answers, once for the process.
typedef struct TgwPlatform {
    double (*thread_cpu_seconds)(void);
    int32_t (*time_zone_offset)(int64_t epoch_seconds);
    void (*random)(uint8_t* out, size_t size);
} TgwPlatform;

void tgw_init(const TgwPlatform* platform);

// The JavaScript bundles in `directory`; null, with the reason in `error`, when one is missing.
typedef struct TgwResources TgwResources;
TgwResources* tgw_resources_load(TgwBytes directory, TgwSink error);
void tgw_resources_free(TgwResources* resources);

// ---- The renderer's document. One thread at a time, which is the caller's lock to hold. ----

typedef struct TgwFontMetrics {
    float ascent, descent, height, x_height, zero_width, em_ascent, em_descent;
} TgwFontMetrics;

// Fonts, images and canvases, called inside the calls below.
typedef struct TgwBackend {
    void* context;
    int32_t (*create_font)(void* context, TgwBytes families, float size, int32_t weight, int32_t italic, TgwBytes features, TgwFontMetrics* metrics);
    void (*delete_font)(void* context, int32_t font);
    float (*text_width)(void* context, int32_t font, TgwBytes text);
    int32_t (*load_image)(void* context, int32_t id, TgwBytes url, float* width, float* height);
    // `ops`: a batch in twidget's wire form.
    void (*canvas_run)(void* context, int32_t id, int32_t width, int32_t height, TgwBytes ops);
    // Straight-alpha RGBA into `pixels`; nonzero when it was read.
    int32_t (*canvas_read)(void* context, int32_t id, int32_t x, int32_t y, int32_t width, int32_t height, TgwSink pixels);
    void (*canvas_release)(void* context, int32_t id);
} TgwBackend;

// The document after a call.
typedef struct TgwState {
    uint32_t width, height;     // physical px
    double viewport_height;     // CSS px
    double next_tick;           // seconds until a tick is due while not ticking; infinity for never
    double parse_ms;
    int32_t builds, patched;
    int32_t dirty;              // a paint is due
    int32_t ticking;            // a tick is due on every frame
} TgwState;

// What a call leaves for the widget: hand each to the link, outside the lock and in order.
typedef struct TgwOutput {
    void* context;
    void (*message)(void* context, TgwBytes json);
    void (*diag)(void* context, TgwBytes kind, TgwBytes detail);
} TgwOutput;

typedef struct TgwDocument TgwDocument;
TgwDocument* tgw_document_create(double width, double dpr, int32_t dark, int32_t compositing, const TgwBackend* backend);
void tgw_document_free(TgwDocument* document);

void tgw_document_state(TgwDocument* document, TgwState* state);
void tgw_document_receive(TgwDocument* document, TgwBytes json, const TgwOutput* output, TgwState* state);
void tgw_document_set_theme(TgwDocument* document, int32_t dark, const TgwOutput* output, TgwState* state);
void tgw_document_set_width(TgwDocument* document, double width, const TgwOutput* output, TgwState* state);
void tgw_document_tick(TgwDocument* document, const TgwOutput* output, TgwState* state);
// Returns the gesture claim of a primary press, bit0 horizontal drags, bit1 vertical, bit2 holds; -1 for anything else.
int32_t tgw_document_touch(TgwDocument* document, int32_t action, double x, double y, int32_t pointer, int32_t primary, int32_t mouse,
    int32_t modifiers, int32_t button, const TgwOutput* output, TgwState* state);
void tgw_document_hover(TgwDocument* document, int32_t action, double x, double y, int32_t modifiers, const TgwOutput* output, TgwState* state);
void tgw_document_selected_text(TgwDocument* document, TgwSink text);
// Nonzero when there was a selection.
int32_t tgw_document_clear_selection(TgwDocument* document, const TgwOutput* output, TgwState* state);

// The display list in twidget's wire form; returns the version of the composition over it.
uint64_t tgw_document_paint(TgwDocument* document, TgwSink list);

typedef struct TgwLayerKey {
    float t;
    float matrix[6];
    float opacity;
} TgwLayerKey;

// twlite::Layer but its content.
typedef struct TgwLayer {
    int64_t id;
    int64_t parent;
    float bounds[4];
    uint64_t content_version;
    float raster_scale;
    int32_t has_clip;
    float clip[4];
    float clip_radii[8];
    uint64_t track_version;
    double track_start, track_duration;
    int32_t track_repeat;
    const TgwLayerKey* keys;
    size_t key_count;
} TgwLayer;

// Each layer of the last paint, bottom first, valid for its call.
void tgw_document_layers(TgwDocument* document, void* context, void (*layer)(void* context, const TgwLayer* layer));
// A layer's display list in twidget's wire form.
void tgw_document_layer_content(TgwDocument* document, int64_t id, TgwSink list);

// The clock the tracks start on, in seconds.
double tgw_clock(void);

// ---- A widget ----

// The renderer's way to the widget, from any thread; nothing once the widget is gone.
typedef struct TgwLink TgwLink;
void tgw_link_message(const TgwLink* link, TgwBytes json);
void tgw_link_diag(const TgwLink* link, TgwBytes kind, TgwBytes detail);
void tgw_link_free(TgwLink* link);

// The widget's renderer, which the caller writes over a document. Called on the widget's own thread, but `create`,
// during tgw_widget_start, and `release`, during tgw_widget_free, on theirs.
typedef struct TgwRenderer {
    // The caller's renderer, or null when it could not be made.
    void* (*create)(void* context, int32_t dark, double width);
    void (*connect)(void* renderer, TgwLink* link);
    void (*load)(void* renderer);
    void (*send)(void* renderer, TgwBytes json);
    void (*set_theme)(void* renderer, int32_t dark);
    void (*set_width)(void* renderer, double width);
    void (*destroy)(void* renderer);
    void (*release)(void* context, void* renderer);
} TgwRenderer;

typedef struct TgwStats {
    double js_ms;
    int32_t tasks, ops, queries, throttled;
    uint64_t memory_bytes;
} TgwStats;

enum TgwActionKind { TGW_READY = 0, TGW_OPEN_LINK = 1, TGW_OPEN_TELEGRAM_LINK = 2, TGW_HAPTIC = 3 };

// What the widget tells its host.
typedef struct TgwHost {
    void* context;
    TgwRenderer renderer;
    // The answer to an Intl request (JSON).
    void (*intl)(void* context, TgwBytes request, TgwSink answer);
    void (*log)(void* context, TgwBytes level, TgwBytes text);
    void (*diag)(void* context, TgwBytes kind, TgwBytes detail);
    void (*stats)(void* context, const TgwStats* stats);
    void (*loaded)(void* context);
    // The renderer applied everything the widget loaded with.
    void (*rendered)(void* context);
    void (*died)(void* context, TgwBytes reason);
    void (*action)(void* context, int32_t kind, TgwBytes url, TgwBytes haptic_kind, TgwBytes haptic_value);
    void (*copy_text)(void* context, TgwBytes text);
    // The new content of an area, "local" or "session".
    void (*storage)(void* context, TgwBytes area, const TgwPair* values, size_t count);
    void (*resize_anchor)(void* context, int32_t bottom);
    void (*watch_public_data)(void* context, int32_t on);
    // Answered with tgw_widget_answer, unless it returns zero: nobody answers requests here.
    int32_t (*request)(void* context, int64_t id, TgwBytes data, int32_t wallet);
    int32_t (*wallet)(void* context, int64_t id, int32_t sign_data, TgwBytes json, TgwBytes data);
} TgwHost;

// NaN and null are unset.
typedef struct TgwTheme {
    int32_t dark;
    const TgwPair* params;
    size_t param_count;
    TgwBytes button_background, button_text, button_radius, button_font, button_padding, button_height;
    double button_pressed_opacity, button_disabled_opacity;
    double text_font_size, text_line_height;
    TgwBytes text_padding;
} TgwTheme;

typedef struct TgwSafeArea {
    double top, right, bottom, left, corner_left, corner_right;
} TgwSafeArea;

typedef struct TgwOptions {
    TgwBytes html;
    TgwTheme theme;
    double width, dpr;
    TgwBytes locale;            // null for the default
    TgwBytes stopped_label;     // null for the default
    const TgwPair* local_storage;
    size_t local_storage_count;
    const TgwPair* session_storage;
    size_t session_storage_count;
    TgwBytes chat_data, public_data;
    TgwSafeArea safe_area;
    int32_t is_copy, can_query, background_query, has_wallet;
    TgwBytes chat_type;
    int64_t viewer_id;          // 0 for none
    TgwBytes viewer_first_name, viewer_last_name, viewer_username;
    int32_t viewer_is_premium;
} TgwOptions;

typedef struct TgwWidget TgwWidget;
// Builds nothing yet: what is set before tgw_widget_start waits for it.
TgwWidget* tgw_widget_create(const TgwResources* resources, const TgwOptions* options, const TgwHost* host);
// Once; a widget that cannot be built dies.
void tgw_widget_start(TgwWidget* widget);
// Ends the widget and joins its threads: no callback comes after it. Never from one of them.
void tgw_widget_free(TgwWidget* widget);

void tgw_widget_set_theme(TgwWidget* widget, const TgwTheme* theme);
void tgw_widget_set_width(TgwWidget* widget, double width);
void tgw_widget_set_visible(TgwWidget* widget, int32_t visible);
void tgw_widget_set_data(TgwWidget* widget, TgwBytes chat_data, TgwBytes public_data);
void tgw_widget_set_safe_area(TgwWidget* widget, const TgwSafeArea* area);

enum TgwFailure { TGW_ANSWERED = 0, TGW_TIMEOUT = 1, TGW_RATE_LIMITED = 2, TGW_FAILED = 3, TGW_REJECTED = 4, TGW_BAD_REQUEST = 5 };
// The outcome of a request or a wallet call, once, from any thread; `result` null for none.
void tgw_widget_answer(TgwWidget* widget, int64_t id, int32_t failure, TgwBytes result);

#ifdef __cplusplus
}
#endif
