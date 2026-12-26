//! C interface used by `Native/Core.cs`. Bump `VERSION` in both files when a signature changes.
//! Every export returns a Win32 error code (0 is success) unless its comment says otherwise.
#![cfg(windows)]
#![allow(clippy::missing_safety_doc)]

mod disk;
mod frames;
mod power;
mod system;

use std::ffi::{c_void, OsString};
use std::os::windows::ffi::OsStringExt;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::path::PathBuf;

pub use system::Sample;

const VERSION: u32 = 1;
const INVALID_PARAMETER: u32 = 87;
const INTERNAL_ERROR: u32 = 1359;

/// A Rust panic must never cross into .NET.
fn guard(work: impl FnOnce() -> std::io::Result<()>) -> u32 {
    match catch_unwind(AssertUnwindSafe(work)) {
        Ok(Ok(())) => 0,
        Ok(Err(e)) => match e.raw_os_error() {
            Some(code) if code > 0 => code as u32,
            _ => INTERNAL_ERROR,
        },
        Err(_) => INTERNAL_ERROR,
    }
}

unsafe fn path(text: *const u16, length: usize) -> Option<PathBuf> {
    if text.is_null() || length == 0 || length > 32_000 {
        return None;
    }
    let path = PathBuf::from(OsString::from_wide(std::slice::from_raw_parts(text, length)));
    path.is_absolute().then_some(path)
}

unsafe fn bytes<'a>(data: *const u8, length: usize) -> Option<&'a [u8]> {
    (!data.is_null() && length <= 64 << 20).then(|| std::slice::from_raw_parts(data, length))
}

#[no_mangle]
pub extern "C" fn andremu_version() -> u32 {
    VERSION
}

/// Total and free memory in bytes.
#[no_mangle]
pub unsafe extern "C" fn andremu_ram(total: *mut u64, free: *mut u64) -> u32 {
    if total.is_null() || free.is_null() {
        return INVALID_PARAMETER;
    }
    guard(|| {
        let (all, available) = system::ram()?;
        *total = all;
        *free = available;
        Ok(())
    })
}

/// One reading of a process, taken from its handle.
#[no_mangle]
pub unsafe extern "C" fn andremu_sample(process: *mut c_void, sample: *mut Sample) -> u32 {
    if process.is_null() || sample.is_null() {
        return INVALID_PARAMETER;
    }
    guard(|| {
        *sample = system::sample(process)?;
        Ok(())
    })
}

/// File bytes and real disk bytes of a folder. `physical` is -1 when Windows cannot tell.
#[no_mangle]
pub unsafe extern "C" fn andremu_usage(text: *const u16, length: usize, logical: *mut i64, physical: *mut i64) -> u32 {
    let Some(folder) = path(text, length) else { return INVALID_PARAMETER };
    if logical.is_null() || physical.is_null() {
        return INVALID_PARAMETER;
    }
    guard(|| {
        let usage = disk::usage(&folder)?;
        *logical = usage.logical as i64;
        *physical = usage.physical.map_or(-1, |n| n as i64);
        Ok(())
    })
}

/// Removes the fast start save of a stopped device. Apps and files are stored elsewhere.
#[no_mangle]
pub unsafe extern "C" fn andremu_clear_save(text: *const u16, length: usize, freed: *mut i64) -> u32 {
    let Some(folder) = path(text, length) else { return INVALID_PARAMETER };
    if freed.is_null() {
        return INVALID_PARAMETER;
    }
    guard(|| {
        *freed = disk::clear_save(&folder)? as i64;
        Ok(())
    })
}

/// Copies the focused package name and returns its length. 0 means none was found.
#[no_mangle]
pub unsafe extern "C" fn andremu_focus(data: *const u8, length: usize, name: *mut u8, capacity: usize) -> usize {
    let Some(text) = bytes(data, length) else { return 0 };
    if name.is_null() {
        return 0;
    }
    catch_unwind(|| match frames::focused(text) {
        Some(package) if package.len() <= capacity => {
            std::ptr::copy_nonoverlapping(package.as_ptr(), name, package.len());
            package.len()
        }
        _ => 0,
    })
    .unwrap_or(0)
}

/// Returns the frame rate, or -1 when it is unknown. `last` receives the newest frame time.
#[no_mangle]
pub unsafe extern "C" fn andremu_frames(data: *const u8, length: usize, previous: i64, last: *mut i64) -> f64 {
    let Some(text) = bytes(data, length) else { return -1.0 };
    if last.is_null() {
        return -1.0;
    }
    let (fps, end) = catch_unwind(|| frames::rate(text, previous)).unwrap_or((None, 0));
    *last = end;
    fps.unwrap_or(-1.0)
}

/// 0 no window, 1 in front, 2 visible, 3 minimized or hidden.
#[no_mangle]
pub extern "C" fn andremu_window(pid: u32) -> u32 {
    catch_unwind(|| system::window(pid) as u32).unwrap_or(0)
}

/// 0 change nothing, 1 turn the guest screen off, 2 turn it on.
#[no_mangle]
pub extern "C" fn andremu_rest(mode: u32, window: u32, asleep: u32, hidden_ms: u64, away_ms: u64) -> u32 {
    power::decide(mode, window, asleep != 0, hidden_ms, away_ms) as u32
}
