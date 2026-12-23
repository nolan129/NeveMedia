//! The part of the libmpv client API this app uses, loaded at run time from libmpv-2.dll.
use std::ffi::{c_char, c_int, c_void};
use std::path::Path;

pub type Handle = *mut c_void;

pub const EVENT_NONE: c_int = 0;
pub const EVENT_SHUTDOWN: c_int = 1;
pub const EVENT_END_FILE: c_int = 7;
pub const EVENT_FILE_LOADED: c_int = 8;
pub const EVENT_PLAYBACK_RESTART: c_int = 21;
pub const EVENT_PROPERTY_CHANGE: c_int = 22;
pub const FORMAT_NONE: c_int = 0;
pub const FORMAT_STRING: c_int = 1;
pub const FORMAT_FLAG: c_int = 3;
pub const FORMAT_DOUBLE: c_int = 5;

#[repr(C)]
pub struct Event {
    pub id: c_int,
    pub error: c_int,
    pub userdata: u64,
    pub data: *mut c_void,
}
#[repr(C)]
pub struct EndFile {
    pub reason: c_int,
    pub error: c_int,
}
#[repr(C)]
pub struct Property {
    pub name: *const c_char,
    pub format: c_int,
    pub data: *mut c_void,
}

macro_rules! api {
    ($($field:ident = $symbol:literal : fn($($arg:ty),*) $(-> $ret:ty)?;)*) => {
        pub struct Api { $(pub $field: unsafe extern "C" fn($($arg),*) $(-> $ret)?,)* _library: libloading::Library }
        impl Api {
            pub fn load(path: &Path) -> Result<Self, libloading::Error> {
                // SAFETY: the symbols below have the signatures documented in mpv/client.h (client API v2), and the library is
                // stored next to the function pointers so it outlives them.
                unsafe {
                    let library = libloading::Library::new(path)?;
                    $(let $field = *library.get::<unsafe extern "C" fn($($arg),*) $(-> $ret)?>(concat!($symbol, "\0").as_bytes())?;)*
                    Ok(Self { $($field,)* _library: library })
                }
            }
        }
    };
}
api! {
    create = "mpv_create": fn() -> Handle;
    initialize = "mpv_initialize": fn(Handle) -> c_int;
    terminate_destroy = "mpv_terminate_destroy": fn(Handle);
    set_option_string = "mpv_set_option_string": fn(Handle, *const c_char, *const c_char) -> c_int;
    set_property_string = "mpv_set_property_string": fn(Handle, *const c_char, *const c_char) -> c_int;
    get_property_string = "mpv_get_property_string": fn(Handle, *const c_char) -> *mut c_char;
    observe_property = "mpv_observe_property": fn(Handle, u64, *const c_char, c_int) -> c_int;
    command = "mpv_command": fn(Handle, *const *const c_char) -> c_int;
    wait_event = "mpv_wait_event": fn(Handle, f64) -> *const Event;
    wakeup = "mpv_wakeup": fn(Handle);
    error_string = "mpv_error_string": fn(c_int) -> *const c_char;
    free = "mpv_free": fn(*mut c_void);
}
