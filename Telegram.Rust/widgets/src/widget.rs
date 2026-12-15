//! One widget: its sandbox and validator here, its renderer the caller's.

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, OnceLock, PoisonError, Weak};

use twidget_bundle_stamp::SandboxResources;
use twidget_engine::{
    QueryAnswer, SandboxConfig, SandboxHostedStart, SandboxStats, WidgetButtonTokens, WidgetContentSafeArea, WidgetTextTokens,
    WidgetTheme,
};
use twidget_host::{HostedPlatform, HostedRendererFactory, Renderer, RendererLink, SandboxHostedRuntime};
use twidget_js::Platform;
use twidget_json::Json;
use twidget_sdk_policy::{self as sdk, ActionKind, WalletMethod, WidgetContext, WidgetData, WidgetRequestFailure, WidgetStorage, WidgetViewer};
use twidget_server::coding::decode_wallet;
use twidget_server::{HostedRuntime, SandboxRemoteOutcome, SandboxRemoteSink};

use crate::ffi::{PLATFORM, TgwBytes, TgwPair, TgwPlatform, TgwSink, guard, pairs};

/// What the runtime puts before the reason a widget could not be built.
const NOT_BUILT: &[u8] = b"the widget could not be built in the engine process: ";

/// The messages that reach the renderer through the runtime, for its thread and its order.
const SET_WIDTH: u8 = 1;
const SET_THEME: u8 = 2;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct TgwRenderer {
    pub create: unsafe extern "C" fn(context: *mut c_void, dark: i32, width: f64) -> *mut c_void,
    pub connect: unsafe extern "C" fn(renderer: *mut c_void, link: *mut TgwLink),
    pub load: unsafe extern "C" fn(renderer: *mut c_void),
    pub send: unsafe extern "C" fn(renderer: *mut c_void, json: TgwBytes),
    pub set_theme: unsafe extern "C" fn(renderer: *mut c_void, dark: i32),
    pub set_width: unsafe extern "C" fn(renderer: *mut c_void, width: f64),
    pub destroy: unsafe extern "C" fn(renderer: *mut c_void),
    pub release: unsafe extern "C" fn(context: *mut c_void, renderer: *mut c_void),
}

#[repr(C)]
pub struct TgwStats {
    pub js_ms: f64,
    pub tasks: i32,
    pub ops: i32,
    pub queries: i32,
    pub throttled: i32,
    pub memory_bytes: u64,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct TgwHost {
    pub context: *mut c_void,
    pub renderer: TgwRenderer,
    pub intl: unsafe extern "C" fn(context: *mut c_void, request: TgwBytes, answer: TgwSink),
    pub log: unsafe extern "C" fn(context: *mut c_void, level: TgwBytes, text: TgwBytes),
    pub diag: unsafe extern "C" fn(context: *mut c_void, kind: TgwBytes, detail: TgwBytes),
    pub stats: unsafe extern "C" fn(context: *mut c_void, stats: *const TgwStats),
    pub loaded: unsafe extern "C" fn(context: *mut c_void),
    pub rendered: unsafe extern "C" fn(context: *mut c_void),
    pub died: unsafe extern "C" fn(context: *mut c_void, reason: TgwBytes),
    pub action:
        unsafe extern "C" fn(context: *mut c_void, kind: i32, url: TgwBytes, haptic_kind: TgwBytes, haptic_value: TgwBytes),
    pub copy_text: unsafe extern "C" fn(context: *mut c_void, text: TgwBytes),
    pub storage: unsafe extern "C" fn(context: *mut c_void, area: TgwBytes, values: *const TgwPair, count: usize),
    pub resize_anchor: unsafe extern "C" fn(context: *mut c_void, bottom: i32),
    pub watch_public_data: unsafe extern "C" fn(context: *mut c_void, on: i32),
    pub request: unsafe extern "C" fn(context: *mut c_void, id: i64, data: TgwBytes, wallet: i32) -> i32,
    pub wallet: unsafe extern "C" fn(context: *mut c_void, id: i64, sign_data: i32, json: TgwBytes, data: TgwBytes) -> i32,
}

// The context is only handed back, to callbacks that take any thread.
unsafe impl Send for TgwHost {}
unsafe impl Sync for TgwHost {}

#[repr(C)]
pub struct TgwTheme {
    pub dark: i32,
    pub params: *const TgwPair,
    pub param_count: usize,
    pub button_background: TgwBytes,
    pub button_text: TgwBytes,
    pub button_radius: TgwBytes,
    pub button_font: TgwBytes,
    pub button_padding: TgwBytes,
    pub button_height: TgwBytes,
    pub button_pressed_opacity: f64,
    pub button_disabled_opacity: f64,
    pub text_font_size: f64,
    pub text_line_height: f64,
    pub text_padding: TgwBytes,
}

impl TgwTheme {
    /// # Safety
    /// Every pointer is valid for the call.
    unsafe fn theme(&self) -> WidgetTheme {
        let number = |value: f64| if value.is_nan() { None } else { Some(value) };
        unsafe {
            WidgetTheme {
                color_scheme: if self.dark != 0 { b"dark".to_vec() } else { b"light".to_vec() },
                params: pairs(self.params, self.param_count),
                button: WidgetButtonTokens {
                    bg: self.button_background.optional(),
                    text: self.button_text.optional(),
                    radius: self.button_radius.optional(),
                    font: self.button_font.optional(),
                    padding: self.button_padding.optional(),
                    height: self.button_height.optional(),
                    pressed_opacity: number(self.button_pressed_opacity),
                    disabled_opacity: number(self.button_disabled_opacity),
                },
                text: WidgetTextTokens {
                    font_size: number(self.text_font_size),
                    line_height: number(self.text_line_height),
                    padding: self.text_padding.optional(),
                },
            }
        }
    }
}

#[repr(C)]
pub struct TgwSafeArea {
    pub top: f64,
    pub right: f64,
    pub bottom: f64,
    pub left: f64,
    pub corner_left: f64,
    pub corner_right: f64,
}

impl TgwSafeArea {
    fn area(&self) -> WidgetContentSafeArea {
        WidgetContentSafeArea {
            top: self.top,
            right: self.right,
            bottom: self.bottom,
            left: self.left,
            corner_left: self.corner_left,
            corner_right: self.corner_right,
        }
    }
}

#[repr(C)]
pub struct TgwOptions {
    pub html: TgwBytes,
    pub theme: TgwTheme,
    pub width: f64,
    pub dpr: f64,
    pub locale: TgwBytes,
    pub stopped_label: TgwBytes,
    pub local_storage: *const TgwPair,
    pub local_storage_count: usize,
    pub session_storage: *const TgwPair,
    pub session_storage_count: usize,
    pub chat_data: TgwBytes,
    pub public_data: TgwBytes,
    pub safe_area: TgwSafeArea,
    pub is_copy: i32,
    pub can_query: i32,
    pub background_query: i32,
    pub has_wallet: i32,
    pub chat_type: TgwBytes,
    pub viewer_id: i64,
    pub viewer_first_name: TgwBytes,
    pub viewer_last_name: TgwBytes,
    pub viewer_username: TgwBytes,
    pub viewer_is_premium: i32,
}

impl TgwOptions {
    /// # Safety
    /// Every pointer is valid for the call.
    unsafe fn config(&self) -> SandboxConfig {
        let mut config = SandboxConfig {
            inner_width: self.width,
            device_pixel_ratio: self.dpr,
            // What profile 1 sets on every platform.
            features: vec![b"webAnimations".to_vec()],
            content_safe_area: self.safe_area.area(),
            ..SandboxConfig::default()
        };
        unsafe {
            if let Some(locale) = self.locale.optional() {
                config.locale = locale;
            }
            config.storage = WidgetStorage {
                local: pairs(self.local_storage, self.local_storage_count),
                session: pairs(self.session_storage, self.session_storage_count),
            };
            config.data = WidgetData { chat_data: self.chat_data.optional(), public_data: self.public_data.optional() };
            config.context = WidgetContext {
                is_copy: self.is_copy != 0,
                can_query: self.can_query != 0,
                background_query: self.background_query != 0,
                chat_type: self.chat_type.slice().to_vec(),
                wallet: self.has_wallet != 0,
                ..WidgetContext::default()
            };
            if self.viewer_id > 0 {
                config.context.viewer = Some(WidgetViewer {
                    id: self.viewer_id,
                    first_name: self.viewer_first_name.optional(),
                    last_name: self.viewer_last_name.optional(),
                    username: self.viewer_username.optional(),
                    is_premium: self.viewer_is_premium != 0,
                });
            }
        }
        config
    }
}

pub struct TgwLink(RendererLink);

/// The caller's renderer, as the runtime sees it.
struct Proxy {
    host: TgwHost,
    renderer: usize,
}

impl Proxy {
    fn renderer(&self) -> *mut c_void {
        self.renderer as *mut c_void
    }
}

impl Renderer for Proxy {
    fn connect(&self, link: RendererLink) {
        unsafe { (self.host.renderer.connect)(self.renderer(), Box::into_raw(Box::new(TgwLink(link)))) }
    }
    fn load(&self) {
        unsafe { (self.host.renderer.load)(self.renderer()) }
    }
    fn send(&self, json: &[u8]) {
        unsafe { (self.host.renderer.send)(self.renderer(), TgwBytes::of(json)) }
    }
    fn set_theme(&self, theme: &[u8]) {
        unsafe { (self.host.renderer.set_theme)(self.renderer(), i32::from(theme == b"dark")) }
    }
    fn set_width(&self, width: f64) {
        unsafe { (self.host.renderer.set_width)(self.renderer(), width) }
    }
    fn destroy(&self) {
        unsafe { (self.host.renderer.destroy)(self.renderer()) }
    }
}

impl Drop for Proxy {
    fn drop(&mut self) {
        unsafe { (self.host.renderer.release)(self.host.context, self.renderer()) }
    }
}

fn renderers(host: TgwHost) -> HostedRendererFactory {
    Arc::new(move |_, theme: &[u8], width: f64, platform: Arc<HostedPlatform>| {
        let renderer = unsafe { (host.renderer.create)(host.context, i32::from(theme == b"dark"), width) };
        if renderer.is_null() {
            return Err("the renderer could not be made".to_string());
        }
        let proxy = Proxy { host, renderer: renderer as usize };
        // Called on the widget's thread alone, which ends before the renderer does.
        let (table, address) = (host.renderer, proxy.renderer);
        platform.set_on_message(move |message| {
            let renderer = address as *mut c_void;
            match message {
                [SET_WIDTH, width @ ..] => {
                    if let Ok(width) = width.try_into() {
                        unsafe { (table.set_width)(renderer, f64::from_le_bytes(width)) }
                    }
                }
                [SET_THEME, dark, theme @ ..] => unsafe {
                    (table.set_theme)(renderer, i32::from(*dark));
                    (table.send)(renderer, TgwBytes::of(theme));
                },
                _ => {}
            }
        });
        Ok(Some(Box::new(proxy) as Box<dyn Renderer>))
    })
}

struct Sink {
    host: TgwHost,
    dead: AtomicBool,
    runtime: OnceLock<Weak<SandboxHostedRuntime>>,
}

impl Sink {
    fn answer(&self, id: i64, outcome: SandboxRemoteOutcome) {
        if let Some(runtime) = self.runtime.get().and_then(Weak::upgrade) {
            runtime.answer(id, &outcome);
        }
    }
}

impl SandboxRemoteSink for Sink {
    // The runtime answers the engine's calls to its renderer itself.
    fn remote_task_started(&self) {}
    fn remote_task_completed(&self) {}
    fn remote_ops(&self, _json: &[u8]) {}
    fn remote_query(&self, _json: &[u8]) -> QueryAnswer {
        QueryAnswer { json: b"{\"error\":\"dead\"}".to_vec(), ..QueryAnswer::default() }
    }
    fn remote_listen(&self, _json: &[u8]) {}
    fn remote_prevent_default(&self, _json: &[u8]) {}
    fn remote_anim(&self, _json: &[u8]) {}
    fn remote_requests_frame(&self) {}
    fn remote_disconnected(&self) {}

    fn remote_intl(&self, request_json: &[u8]) -> Vec<u8> {
        TgwSink::collect(|answer| unsafe { (self.host.intl)(self.host.context, TgwBytes::of(request_json), answer) }).1
    }
    fn remote_log(&self, level: &[u8], text: &[u8]) {
        unsafe { (self.host.log)(self.host.context, TgwBytes::of(level), TgwBytes::of(text)) }
    }
    fn remote_diag(&self, kind: &[u8], detail: &[u8]) {
        unsafe { (self.host.diag)(self.host.context, TgwBytes::of(kind), TgwBytes::of(detail)) }
    }
    fn remote_stats(&self, stats: &SandboxStats) {
        let stats = TgwStats {
            js_ms: stats.js_ms,
            tasks: stats.tasks,
            ops: stats.ops,
            queries: stats.queries,
            throttled: stats.throttled_tasks,
            memory_bytes: stats.memory_bytes as u64,
        };
        unsafe { (self.host.stats)(self.host.context, &raw const stats) }
    }
    fn remote_loaded(&self) {
        unsafe { (self.host.loaded)(self.host.context) }
    }
    fn remote_rendered(&self) {
        unsafe { (self.host.rendered)(self.host.context) }
    }
    fn remote_died(&self, reason: &[u8]) {
        if !self.dead.swap(true, Ordering::SeqCst) {
            let reason = reason.strip_prefix(NOT_BUILT).unwrap_or(reason);
            unsafe { (self.host.died)(self.host.context, TgwBytes::of(reason)) }
        }
    }
    fn remote_bridge(&self, method: &[u8], args_json: &[u8]) {
        let args = Json::parse(args_json).unwrap_or_else(Json::array);
        if let Some(action) = sdk::check_bridge_call(&Json::from(method), &args).and_then(|call| call.action) {
            let kind = match action.kind {
                ActionKind::Ready => 0,
                ActionKind::OpenLink => 1,
                ActionKind::OpenTelegramLink => 2,
                ActionKind::Haptic => 3,
            };
            let (url, haptic, value) = (TgwBytes::of(&action.url), TgwBytes::of(&action.haptic_kind), TgwBytes::of(&action.haptic_value));
            unsafe { (self.host.action)(self.host.context, kind, url, haptic, value) }
        }
    }
    fn remote_copy_text(&self, text: &[u8]) {
        unsafe { (self.host.copy_text)(self.host.context, TgwBytes::of(text)) }
    }
    fn remote_request(&self, id: i64, data: &[u8], wallet: bool) {
        if unsafe { (self.host.request)(self.host.context, id, TgwBytes::of(data), i32::from(wallet)) } == 0 {
            self.answer(id, SandboxRemoteOutcome::Unsupported);
        }
    }
    fn remote_wallet(&self, id: i64, payload: &[u8]) {
        let Some(call) = decode_wallet(payload) else {
            return self.answer(id, SandboxRemoteOutcome::Failure(WidgetRequestFailure::Failed));
        };
        let sign_data = call.method == WalletMethod::SignData;
        let json = if sign_data { call.payload.to_json() } else { call.transaction.to_json() }.dump();
        let (json, data) = (TgwBytes::of(&json), TgwBytes::of(&call.data));
        if unsafe { (self.host.wallet)(self.host.context, id, i32::from(sign_data), json, data) } == 0 {
            self.answer(id, SandboxRemoteOutcome::Unsupported);
        }
    }
    fn remote_storage(&self, commit_json: &[u8]) {
        let Some(commit) = Json::parse(commit_json) else { return };
        for area in ["local", "session"] {
            if let Some(values) = commit.find(area).filter(|v| v.is_object()) {
                let pairs: Vec<TgwPair> =
                    values.obj().iter().map(|(k, v)| TgwPair { key: TgwBytes::of(k), value: TgwBytes::of(v.as_str()) }).collect();
                unsafe { (self.host.storage)(self.host.context, TgwBytes::of(area.as_bytes()), pairs.as_ptr(), pairs.len()) }
            }
        }
    }
    fn remote_resize_anchor(&self, edge: &[u8]) {
        unsafe { (self.host.resize_anchor)(self.host.context, i32::from(edge == b"bottom")) }
    }
    fn remote_watches_public_data(&self, on: bool) {
        unsafe { (self.host.watch_public_data)(self.host.context, i32::from(on)) }
    }
}

pub struct TgwResources(Arc<SandboxResources>);

struct Start {
    html: Vec<u8>,
    config: SandboxConfig,
    start: SandboxHostedStart,
}

pub struct TgwWidget {
    runtime: Arc<SandboxHostedRuntime>,
    sink: Arc<Sink>,
    start: Mutex<Option<Start>>,
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_init(platform: *const TgwPlatform) {
    let _ = PLATFORM.set(unsafe { *platform });
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_resources_load(directory: TgwBytes, error: TgwSink) -> *mut TgwResources {
    let directory = String::from_utf8_lossy(unsafe { directory.slice() });
    guard(std::ptr::null_mut(), || match SandboxResources::from_directory(&directory) {
        Ok(resources) => Box::into_raw(Box::new(TgwResources(Arc::new(resources)))),
        Err(reason) => {
            error.put(reason.as_bytes());
            std::ptr::null_mut()
        }
    })
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_resources_free(resources: *mut TgwResources) {
    if !resources.is_null() {
        drop(unsafe { Box::from_raw(resources) });
    }
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_link_message(link: *const TgwLink, json: TgwBytes) {
    let (link, json) = unsafe { (&*link, json.slice()) };
    guard((), || link.0.message(json));
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_link_diag(link: *const TgwLink, kind: TgwBytes, detail: TgwBytes) {
    let (link, kind, detail) = unsafe { (&*link, kind.slice(), detail.slice()) };
    guard((), || link.0.diag(kind, detail));
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_link_free(link: *mut TgwLink) {
    if !link.is_null() {
        drop(unsafe { Box::from_raw(link) });
    }
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_widget_create(
    resources: *const TgwResources,
    options: *const TgwOptions,
    host: *const TgwHost,
) -> *mut TgwWidget {
    let (resources, options, host) = unsafe { (Arc::clone(&(*resources).0), &*options, *host) };
    guard(std::ptr::null_mut(), || {
        let Some(platform) = PLATFORM.get().copied() else { return std::ptr::null_mut() };
        let platform: Arc<dyn Platform> = Arc::new(platform);

        let mut start = SandboxHostedStart { theme: unsafe { options.theme.theme() }, ..SandboxHostedStart::default() };
        if let Some(label) = unsafe { options.stopped_label.optional() } {
            start.stopped_label = label;
        }
        let start = Start { html: unsafe { options.html.slice() }.to_vec(), config: unsafe { options.config() }, start };

        let sink = Arc::new(Sink { host, dead: AtomicBool::new(false), runtime: OnceLock::new() });
        let runtime = Arc::new(SandboxHostedRuntime::new(
            Arc::clone(&sink) as Arc<dyn SandboxRemoteSink>,
            resources,
            Some(renderers(host)),
            platform,
        ));
        let _ = sink.runtime.set(Arc::downgrade(&runtime));
        Box::into_raw(Box::new(TgwWidget { runtime, sink, start: Mutex::new(Some(start)) }))
    })
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_widget_start(widget: *mut TgwWidget) {
    let widget = unsafe { &*widget };
    let start = widget.start.lock().unwrap_or_else(PoisonError::into_inner).take();
    if let Some(start) = start
        && !guard(false, || {
            widget.runtime.start(&start.html, start.config, start.start);
            true
        })
    {
        widget.sink.remote_died(b"the widget could not be built");
    }
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_widget_free(widget: *mut TgwWidget) {
    if widget.is_null() {
        return;
    }
    let widget = unsafe { Box::from_raw(widget) };
    guard((), || {
        let mut runtime = widget.runtime;
        runtime.close();
        // The sink holds it for the length of an answer: the last owner joins the threads, so it has to be this one.
        loop {
            match Arc::try_unwrap(runtime) {
                Ok(last) => return drop(last),
                Err(shared) => {
                    runtime = shared;
                    std::thread::yield_now();
                }
            }
        }
    });
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_widget_set_theme(widget: *mut TgwWidget, theme: *const TgwTheme) {
    let (widget, theme) = unsafe { (&*widget, (*theme).theme()) };
    guard((), || {
        // The runtime drops a theme once its engine died, but the last frame is still on screen.
        if widget.sink.dead.load(Ordering::SeqCst) {
            let dark = theme.color_scheme == b"dark";
            let mut body = Json::object();
            body.set("colorScheme", theme.color_scheme.as_slice())
                .set("params", sdk::theme_params_json(&sdk::check_theme_params_map(&theme.params)))
                .set("button", theme.button.json())
                .set("text", theme.text.json());
            let mut message = Json::object();
            message.set("type", "theme").set("theme", body);
            widget.runtime.platform(&[&[SET_THEME, u8::from(dark)], message.dump().as_slice()].concat());
        } else {
            widget.runtime.theme(theme);
        }
    });
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_widget_set_width(widget: *mut TgwWidget, width: f64) {
    let widget = unsafe { &*widget };
    guard((), || widget.runtime.platform(&[&[SET_WIDTH], width.to_le_bytes().as_slice()].concat()));
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_widget_set_visible(widget: *mut TgwWidget, visible: i32) {
    let widget = unsafe { &*widget };
    guard((), || widget.runtime.set_visible(visible != 0));
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_widget_set_data(widget: *mut TgwWidget, chat_data: TgwBytes, public_data: TgwBytes) {
    let widget = unsafe { &*widget };
    let data = unsafe { WidgetData { chat_data: chat_data.optional(), public_data: public_data.optional() } };
    guard((), || widget.runtime.set_data(data));
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_widget_set_safe_area(widget: *mut TgwWidget, area: *const TgwSafeArea) {
    let (widget, area) = unsafe { (&*widget, (*area).area()) };
    guard((), || widget.runtime.content_safe_area(area));
}

/// # Safety
/// See telegram_widgets.h.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn tgw_widget_answer(widget: *mut TgwWidget, id: i64, failure: i32, result: TgwBytes) {
    let widget = unsafe { &*widget };
    let outcome = match failure {
        0 => SandboxRemoteOutcome::Answer(unsafe { result.optional() }),
        1 => SandboxRemoteOutcome::Failure(WidgetRequestFailure::Timeout),
        2 => SandboxRemoteOutcome::Failure(WidgetRequestFailure::RateLimited),
        4 => SandboxRemoteOutcome::Failure(WidgetRequestFailure::Rejected),
        5 => SandboxRemoteOutcome::Failure(WidgetRequestFailure::BadRequest),
        _ => SandboxRemoteOutcome::Failure(WidgetRequestFailure::Failed),
    };
    guard((), || widget.runtime.answer(id, &outcome));
}
