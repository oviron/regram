//! The widget engine behind the C interface in include/telegram_widgets.h.

#![deny(unsafe_op_in_unsafe_fn)]

mod document;
mod ffi;
mod widget;

// The engine counts a widget's memory on this allocator.
#[global_allocator]
static METERED: nova_meter::Metered = nova_meter::Metered;
