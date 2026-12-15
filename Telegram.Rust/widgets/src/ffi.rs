//! The types of include/telegram_widgets.h, and what reads and calls them.

use std::ffi::c_void;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::OnceLock;

/// A panic ends what it is in, never unwinding into C++.
pub(crate) fn guard<R>(fallback: R, body: impl FnOnce() -> R) -> R {
    catch_unwind(AssertUnwindSafe(body)).unwrap_or(fallback)
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct TgwBytes {
    pub data: *const u8,
    pub size: usize,
}

impl TgwBytes {
    pub(crate) fn of(bytes: &[u8]) -> TgwBytes {
        TgwBytes { data: bytes.as_ptr(), size: bytes.len() }
    }

    /// # Safety
    /// `data` is null or `size` readable bytes, for as long as the slice lives.
    pub(crate) unsafe fn slice<'a>(self) -> &'a [u8] {
        if self.data.is_null() { &[] } else { unsafe { std::slice::from_raw_parts(self.data, self.size) } }
    }

    /// # Safety
    /// As `slice`, for the call.
    pub(crate) unsafe fn optional(self) -> Option<Vec<u8>> {
        if self.data.is_null() { None } else { Some(unsafe { self.slice() }.to_vec()) }
    }
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct TgwPair {
    pub key: TgwBytes,
    pub value: TgwBytes,
}

/// # Safety
/// `pairs` is null or `count` pairs of readable bytes, for the call.
pub(crate) unsafe fn pairs(pairs: *const TgwPair, count: usize) -> std::collections::BTreeMap<Vec<u8>, Vec<u8>> {
    if pairs.is_null() {
        return Default::default();
    }
    let pairs = unsafe { std::slice::from_raw_parts(pairs, count) };
    pairs.iter().map(|p| unsafe { (p.key.slice().to_vec(), p.value.slice().to_vec()) }).collect()
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct TgwSink {
    pub context: *mut c_void,
    pub put: unsafe extern "C" fn(context: *mut c_void, bytes: TgwBytes),
}

impl TgwSink {
    pub(crate) fn put(&self, bytes: &[u8]) {
        unsafe { (self.put)(self.context, TgwBytes::of(bytes)) }
    }

    /// What `call` puts into the sink it is given.
    pub(crate) fn collect<R>(call: impl FnOnce(TgwSink) -> R) -> (R, Vec<u8>) {
        unsafe extern "C" fn put(context: *mut c_void, bytes: TgwBytes) {
            unsafe { (*context.cast::<Vec<u8>>()).extend_from_slice(bytes.slice()) }
        }
        let mut out = Vec::new();
        let result = call(TgwSink { context: (&raw mut out).cast(), put });
        (result, out)
    }
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct TgwPlatform {
    pub thread_cpu_seconds: unsafe extern "C" fn() -> f64,
    pub time_zone_offset: unsafe extern "C" fn(epoch_seconds: i64) -> i32,
    pub random: unsafe extern "C" fn(out: *mut u8, size: usize),
}

pub(crate) static PLATFORM: OnceLock<TgwPlatform> = OnceLock::new();

impl twidget_js::Platform for TgwPlatform {
    fn thread_cpu_seconds(&self) -> f64 {
        unsafe { (self.thread_cpu_seconds)() }
    }
    fn time_zone_offset(&self, epoch_seconds: i64) -> i32 {
        unsafe { (self.time_zone_offset)(epoch_seconds) }
    }
    fn random(&self, bytes: &mut [u8]) {
        unsafe { (self.random)(bytes.as_mut_ptr(), bytes.len()) }
    }
}
