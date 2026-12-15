//! The renderer's document: laid out here, drawn by the caller.

use std::ffi::c_void;
use std::sync::{Arc, OnceLock};

use twidget_compositor::Layer;
use twidget_document::{DocumentEngine, Process};
use twidget_gesture::EDGE_STRIP_PX;
use twidget_json::Json;
use twidget_renderer::{Backend, Clock, Renderer};
use twidget_wire::{CanvasOp, Command, FontMetrics};

use crate::ffi::{TgwBytes, TgwSink, guard};

#[repr(C)]
pub struct TgwFontMetrics {
    pub ascent: f32,
    pub descent: f32,
    pub height: f32,
    pub x_height: f32,
    pub zero_width: f32,
    pub em_ascent: f32,
    pub em_descent: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct TgwBackend {
    pub context: *mut c_void,
    pub create_font: unsafe extern "C" fn(
        context: *mut c_void,
        families: TgwBytes,
        size: f32,
        weight: i32,
        italic: i32,
        features: TgwBytes,
        metrics: *mut TgwFontMetrics,
    ) -> i32,
    pub delete_font: unsafe extern "C" fn(context: *mut c_void, font: i32),
    pub text_width: unsafe extern "C" fn(context: *mut c_void, font: i32, text: TgwBytes) -> f32,
    pub load_image: unsafe extern "C" fn(context: *mut c_void, id: i32, url: TgwBytes, width: *mut f32, height: *mut f32) -> i32,
    pub canvas_run: unsafe extern "C" fn(context: *mut c_void, id: i32, width: i32, height: i32, ops: TgwBytes),
    pub canvas_read:
        unsafe extern "C" fn(context: *mut c_void, id: i32, x: i32, y: i32, width: i32, height: i32, pixels: TgwSink) -> i32,
    pub canvas_release: unsafe extern "C" fn(context: *mut c_void, id: i32),
}

impl Backend for TgwBackend {
    fn create_font(&mut self, families: &[u8], size: f32, weight: i32, italic: bool, features: &[u8], out: &mut FontMetrics) -> i32 {
        let mut m = TgwFontMetrics { ascent: 0.0, descent: 0.0, height: 0.0, x_height: 0.0, zero_width: 0.0, em_ascent: 0.0, em_descent: 0.0 };
        let (families, features) = (TgwBytes::of(families), TgwBytes::of(features));
        let font = unsafe { (self.create_font)(self.context, families, size, weight, i32::from(italic), features, &raw mut m) };
        *out = FontMetrics {
            ascent: m.ascent,
            descent: m.descent,
            height: m.height,
            x_height: m.x_height,
            zero_width: m.zero_width,
            em_ascent: m.em_ascent,
            em_descent: m.em_descent,
        };
        font
    }
    fn delete_font(&mut self, font: i32) {
        unsafe { (self.delete_font)(self.context, font) }
    }
    fn text_width(&mut self, font: i32, text: &[u8]) -> f32 {
        unsafe { (self.text_width)(self.context, font, TgwBytes::of(text)) }
    }
    fn load_image(&mut self, id: i32, url: &[u8], w: &mut f32, h: &mut f32) -> bool {
        unsafe { (self.load_image)(self.context, id, TgwBytes::of(url), w, h) != 0 }
    }
    fn canvas_run(&mut self, id: i32, w: i32, h: i32, ops: &[CanvasOp]) {
        let mut batch = Vec::new();
        if twidget_wire::encode_batch(ops, &Default::default(), &mut batch) {
            unsafe { (self.canvas_run)(self.context, id, w, h, TgwBytes::of(&batch)) }
        }
    }
    fn canvas_read(&mut self, id: i32, x: i32, y: i32, w: i32, h: i32, rgba: &mut Vec<u8>) -> bool {
        let (read, pixels) = TgwSink::collect(|sink| unsafe { (self.canvas_read)(self.context, id, x, y, w, h, sink) });
        if read != 0 {
            *rgba = pixels;
        }
        read != 0
    }
    fn canvas_release(&mut self, id: i32) {
        unsafe { (self.canvas_release)(self.context, id) }
    }
}

struct SteadyClock;

impl Clock for SteadyClock {
    fn now_ms(&mut self) -> f64 {
        tgw_clock() * 1000.0
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn tgw_clock() -> f64 {
    twidget_js::now()
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct TgwState {
    pub width: u32,
    pub height: u32,
    pub viewport_height: f64,
    pub next_tick: f64,
    pub parse_ms: f64,
    pub builds: i32,
    pub patched: i32,
    pub dirty: i32,
    pub ticking: i32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct TgwOutput {
    pub context: *mut c_void,
    pub message: unsafe extern "C" fn(context: *mut c_void, json: TgwBytes),
    pub diag: unsafe extern "C" fn(context: *mut c_void, kind: TgwBytes, detail: TgwBytes),
}

impl TgwOutput {
    fn message(&self, message: &Json) {
        if message.get("type").as_str() == b"violation" {
            self.diag(b"renderer-violation", message.get("detail").as_str());
        }
        unsafe { (self.message)(self.context, TgwBytes::of(&message.dump())) }
    }
    fn diag(&self, kind: &[u8], detail: &[u8]) {
        unsafe { (self.diag)(self.context, TgwBytes::of(kind), TgwBytes::of(detail)) }
    }
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct TgwLayerKey {
    pub t: f32,
    pub matrix: [f32; 6],
    pub opacity: f32,
}

#[repr(C)]
pub struct TgwLayer {
    pub id: i64,
    pub parent: i64,
    pub bounds: [f32; 4],
    pub content_version: u64,
    pub raster_scale: f32,
    pub has_clip: i32,
    pub clip: [f32; 4],
    pub clip_radii: [f32; 8],
    pub track_version: u64,
    pub track_start: f64,
    pub track_duration: f64,
    pub track_repeat: i32,
    pub keys: *const TgwLayerKey,
    pub key_count: usize,
}

// Nothing here reads the context, and the caller keeps its calls, and so the document's, one at a time.
unsafe impl Send for TgwBackend {}

type Doc = Renderer<DocumentEngine<TgwBackend>, TgwBackend>;

// The caller's threads take turns with one document.
const _: fn() = || {
    fn send<T: Send>() {}
    send::<Doc>();
};

pub struct TgwDocument {
    doc: Doc,
    /// It panicked: what it is in the middle of is unknown, so nothing calls it again.
    broken: bool,
}

impl TgwDocument {
    fn state(&mut self) -> TgwState {
        let doc = &mut self.doc;
        let stats = doc.stats();
        let (parse_ms, builds, patched) = (stats.parse_ms, stats.builds, stats.patched);
        TgwState {
            width: doc.px_width(),
            height: doc.px_height(),
            viewport_height: f64::from(doc.viewport_height()),
            next_tick: doc.next_tick_in(),
            parse_ms,
            builds,
            patched,
            dirty: i32::from(doc.dirty()),
            ticking: i32::from(doc.wants_tick()),
        }
    }

    /// `body` on the document, unless it is broken.
    fn run<R>(&mut self, body: impl FnOnce(&mut TgwDocument) -> R) -> Option<R> {
        if self.broken {
            return None;
        }
        let result = guard(None, || Some(body(self)));
        self.broken = result.is_none();
        result
    }
}

/// `body` on the document: the messages it leaves and the state after it go out.
///
/// # Safety
/// Every pointer is valid for the call, and `document` is not in use elsewhere.
unsafe fn call(
    document: *mut TgwDocument,
    output: *const TgwOutput,
    state: *mut TgwState,
    body: impl FnOnce(&mut Doc) -> Vec<Json>,
) {
    let (document, output) = unsafe { (&mut *document, &*output) };
    let broken = document.broken;
    let done = document.run(|d| {
        let messages = body(&mut d.doc);
        (messages, d.state())
    });
    match done {
        Some((messages, after)) => {
            unsafe { *state = after };
            for message in &messages {
                output.message(message);
            }
        }
        None => {
            unsafe { *state = TgwState { next_tick: f64::INFINITY, ..TgwState::default() } };
            if !broken {
                output.diag(b"renderer", b"the renderer failed and stopped");
            }
        }
    }
}

fn process() -> Arc<Process> {
    static PROCESS: OnceLock<Arc<Process>> = OnceLock::new();
    Arc::clone(PROCESS.get_or_init(|| Arc::new(Process::default())))
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_document_create(
    width: f64,
    dpr: f64,
    dark: i32,
    compositing: i32,
    backend: *const TgwBackend,
) -> *mut TgwDocument {
    let backend = unsafe { *backend };
    guard(std::ptr::null_mut(), || {
        let engine = DocumentEngine::new(process(), backend);
        let mut doc = Renderer::new(width, dpr, dark != 0, engine, backend, Some(Box::new(SteadyClock)));
        doc.set_compositing(compositing != 0);
        Box::into_raw(Box::new(TgwDocument { doc, broken: false }))
    })
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_document_free(document: *mut TgwDocument) {
    if !document.is_null() {
        let document = unsafe { Box::from_raw(document) };
        guard((), || drop(document));
    }
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_document_state(document: *mut TgwDocument, state: *mut TgwState) {
    let after = unsafe { &mut *document }.run(TgwDocument::state);
    unsafe { *state = after.unwrap_or_default() };
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_document_receive(
    document: *mut TgwDocument,
    json: TgwBytes,
    output: *const TgwOutput,
    state: *mut TgwState,
) {
    let message = Json::parse(unsafe { json.slice() });
    if message.is_none() {
        unsafe { &*output }.diag(b"renderer-violation", b"bad message");
    }
    unsafe { call(document, output, state, |doc| message.map(|message| doc.receive(&message)).unwrap_or_default()) }
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_document_set_theme(
    document: *mut TgwDocument,
    dark: i32,
    output: *const TgwOutput,
    state: *mut TgwState,
) {
    unsafe {
        call(document, output, state, |doc| {
            let mut messages = Vec::new();
            doc.set_theme(dark != 0, &mut messages);
            messages
        })
    }
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_document_set_width(
    document: *mut TgwDocument,
    width: f64,
    output: *const TgwOutput,
    state: *mut TgwState,
) {
    unsafe {
        call(document, output, state, |doc| {
            let mut messages = Vec::new();
            doc.set_width(width, &mut messages);
            messages
        })
    }
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_document_tick(document: *mut TgwDocument, output: *const TgwOutput, state: *mut TgwState) {
    unsafe { call(document, output, state, Doc::tick) }
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_document_touch(
    document: *mut TgwDocument,
    action: i32,
    x: f64,
    y: f64,
    pointer: i32,
    primary: i32,
    mouse: i32,
    modifiers: i32,
    button: i32,
    output: *const TgwOutput,
    state: *mut TgwState,
) -> i32 {
    let mut claim = -1;
    unsafe {
        call(document, output, state, |doc| {
            let mut messages = doc.touch(action, x, y, pointer, primary != 0, mouse != 0, modifiers, button);
            for message in &messages {
                if message.get("type").as_str() == b"gesture" {
                    let bit = |key: &str, bit: i32| if message.get(key).as_bool(false) { bit } else { 0 };
                    claim = bit("x", 1) | bit("y", 2) | bit("hold", 4);
                }
            }
            // The renderer announces a press but not its end, which the haptics' time after it is counted from.
            if primary != 0 && (action == 2 || action == 3) {
                let mut release = Json::object();
                release.set("type", "release");
                messages.push(release);
            }
            messages
        });
    }
    // The gesture message reports what the element claims; a touch in the leading edge strip claims nothing.
    if claim > 0 && mouse == 0 && x < EDGE_STRIP_PX { 0 } else { claim }
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_document_hover(
    document: *mut TgwDocument,
    action: i32,
    x: f64,
    y: f64,
    modifiers: i32,
    output: *const TgwOutput,
    state: *mut TgwState,
) {
    unsafe { call(document, output, state, |doc| doc.hover(action, x, y, modifiers)) }
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_document_selected_text(document: *mut TgwDocument, text: TgwSink) {
    if let Some(selected) = unsafe { &mut *document }.run(|d| d.doc.selected_text()) {
        text.put(&selected);
    }
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_document_clear_selection(
    document: *mut TgwDocument,
    output: *const TgwOutput,
    state: *mut TgwState,
) -> i32 {
    let mut had = false;
    unsafe {
        call(document, output, state, |doc| {
            had = doc.clear_selection();
            Vec::new()
        });
    }
    i32::from(had)
}

fn put_list(list: &[Command], sink: TgwSink) {
    let mut out = Vec::new();
    if twidget_wire::encode_list(list, &Default::default(), &mut out) {
        sink.put(&out);
    }
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_document_paint(document: *mut TgwDocument, list: TgwSink) -> u64 {
    let painted = unsafe { &mut *document }.run(|d| {
        put_list(&d.doc.paint(), list);
        d.doc.composition().version
    });
    painted.unwrap_or(0)
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_document_layers(
    document: *mut TgwDocument,
    context: *mut c_void,
    each: unsafe extern "C" fn(context: *mut c_void, layer: *const TgwLayer),
) {
    let mut keys: Vec<TgwLayerKey> = Vec::new();
    unsafe { &mut *document }.run(|d| {
        for layer in &d.doc.composition().layers {
            keys.clear();
            keys.extend(layer.track.keys.iter().map(|k| {
                let m = &k.matrix;
                TgwLayerKey { t: k.t, matrix: [m.a, m.b, m.c, m.d, m.e, m.f], opacity: k.opacity }
            }));
            unsafe { each(context, &describe(layer, &keys)) };
        }
    });
}

fn describe(layer: &Layer, keys: &[TgwLayerKey]) -> TgwLayer {
    let rect = |r: &twidget_wire::Rect| [r.x, r.y, r.w, r.h];
    let q = &layer.clip_radii;
    TgwLayer {
        id: layer.id,
        parent: layer.parent,
        bounds: rect(&layer.bounds),
        content_version: layer.content_version,
        raster_scale: layer.raster_scale,
        has_clip: i32::from(layer.has_clip),
        clip: rect(&layer.clip),
        clip_radii: [q.tlx, q.tly, q.trx, q.try_, q.brx, q.bry, q.blx, q.bly],
        track_version: layer.track_version,
        track_start: layer.track.start,
        track_duration: layer.track.duration,
        track_repeat: i32::from(layer.track.repeat),
        keys: keys.as_ptr(),
        key_count: keys.len(),
    }
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_document_layer_content(document: *mut TgwDocument, id: i64, list: TgwSink) {
    unsafe { &mut *document }.run(|d| {
        if let Some(layer) = d.doc.composition().layers.iter().find(|l| l.id == id) {
            put_list(&layer.content, list);
        }
    });
}
