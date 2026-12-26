//! Process, memory and window readings straight from Windows.

use std::ffi::c_void;
use std::io::{Error, Result};
use std::mem::{size_of, zeroed};

#[repr(C)]
struct MemoryStatus {
    size: u32,
    load: u32,
    total: u64,
    free: u64,
    rest: [u64; 5],
}

#[repr(C)]
struct Counters {
    size: u32,
    faults: u32,
    peak: usize,
    resident: usize,
    pools: [usize; 4],
    pagefile: usize,
    peak_pagefile: usize,
    private: usize,
    private_resident: usize,
    shared_commit: u64,
}

/// Fields are -1 when Windows does not report them. Times are in 100 ns units.
#[repr(C)]
#[derive(Debug, Clone, Copy)]
pub struct Sample {
    pub working_set: i64,
    pub private_bytes: i64,
    pub private_working_set: i64,
    pub cpu: i64,
    pub read_bytes: i64,
    pub write_bytes: i64,
    pub idle: i64,
    pub total: i64,
    pub free: i64,
}

type Handle = *mut c_void;

#[link(name = "kernel32")]
extern "system" {
    fn GlobalMemoryStatusEx(status: *mut MemoryStatus) -> i32;
    fn K32GetProcessMemoryInfo(process: Handle, counters: *mut Counters, size: u32) -> i32;
    fn GetProcessTimes(process: Handle, created: *mut i64, exited: *mut i64, kernel: *mut i64, user: *mut i64) -> i32;
    fn GetProcessIoCounters(process: Handle, counters: *mut [u64; 6]) -> i32;
    fn GetSystemTimes(idle: *mut i64, kernel: *mut i64, user: *mut i64) -> i32;
}

#[link(name = "user32")]
extern "system" {
    fn GetForegroundWindow() -> Handle;
    fn GetWindowThreadProcessId(window: Handle, pid: *mut u32) -> u32;
    fn EnumWindows(callback: unsafe extern "system" fn(Handle, isize) -> i32, state: isize) -> i32;
    fn IsWindowVisible(window: Handle) -> i32;
    fn IsIconic(window: Handle) -> i32;
    fn GetWindow(window: Handle, command: u32) -> Handle;
}

fn check(result: i32) -> Result<()> {
    if result == 0 { Err(Error::last_os_error()) } else { Ok(()) }
}

pub fn ram() -> Result<(u64, u64)> {
    unsafe {
        let mut status: MemoryStatus = zeroed();
        status.size = size_of::<MemoryStatus>() as u32;
        check(GlobalMemoryStatusEx(&mut status))?;
        Ok((status.total, status.free))
    }
}

pub fn sample(process: Handle) -> Result<Sample> {
    const SHORT: usize = std::mem::offset_of!(Counters, private_resident);
    unsafe {
        let mut memory: Counters = zeroed();
        let full = K32GetProcessMemoryInfo(process, &mut memory, size_of::<Counters>() as u32) != 0;
        if !full {
            // Older Windows 10 builds only know the shorter structure.
            check(K32GetProcessMemoryInfo(process, &mut memory, SHORT as u32))?;
        }
        let (mut created, mut exited, mut kernel, mut user) = (0, 0, 0, 0);
        check(GetProcessTimes(process, &mut created, &mut exited, &mut kernel, &mut user))?;
        let mut io = [0u64; 6];
        let has_io = GetProcessIoCounters(process, &mut io) != 0;
        let (mut idle, mut host_kernel, mut host_user) = (0, 0, 0);
        let has_host = GetSystemTimes(&mut idle, &mut host_kernel, &mut host_user) != 0;
        Ok(Sample {
            working_set: memory.resident as i64,
            private_bytes: memory.private as i64,
            private_working_set: if full && memory.private_resident > 0 { memory.private_resident as i64 } else { -1 },
            cpu: kernel + user,
            read_bytes: if has_io { io[3] as i64 } else { -1 },
            write_bytes: if has_io { io[4] as i64 } else { -1 },
            idle: if has_host { idle } else { -1 },
            total: if has_host { host_kernel + host_user } else { -1 },
            free: ram()?.1 as i64,
        })
    }
}

#[derive(Debug, PartialEq, Clone, Copy)]
pub enum Window {
    None = 0,
    Front = 1,
    Visible = 2,
    Hidden = 3,
}

struct Search {
    pid: u32,
    found: Window,
}

unsafe extern "system" fn visit(window: Handle, state: isize) -> i32 {
    const OWNER: u32 = 4;
    let search = &mut *(state as *mut Search);
    let mut pid = 0;
    GetWindowThreadProcessId(window, &mut pid);
    // Minimized windows keep the visible flag. Helper windows have an owner or stay invisible.
    if pid != search.pid || IsWindowVisible(window) == 0 || !GetWindow(window, OWNER).is_null() {
        return 1;
    }
    if IsIconic(window) != 0 {
        search.found = Window::Hidden;
        return 1;
    }
    search.found = Window::Visible;
    0
}

pub fn window(pid: u32) -> Window {
    if pid == 0 {
        return Window::None;
    }
    unsafe {
        let front = GetForegroundWindow();
        let mut owner = 0;
        if !front.is_null() {
            GetWindowThreadProcessId(front, &mut owner);
        }
        if owner == pid && IsIconic(front) == 0 {
            return Window::Front;
        }
        let mut search = Search { pid, found: Window::None };
        EnumWindows(visit, &mut search as *mut Search as isize);
        search.found
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[link(name = "kernel32")]
    extern "system" {
        fn GetCurrentProcess() -> Handle;
    }

    #[test]
    fn reads_this_process() {
        let (total, free) = ram().unwrap();
        assert!(free > 0 && free < total);
        let first = sample(unsafe { GetCurrentProcess() }).unwrap();
        assert!(first.working_set > 0 && first.private_bytes > 0 && first.cpu >= 0);
        assert!(first.total > first.idle && first.free > 0);
        let second = sample(unsafe { GetCurrentProcess() }).unwrap();
        assert!(second.cpu >= first.cpu && second.total >= first.total);
        assert!(sample(std::ptr::null_mut()).is_err());
    }

    #[test]
    fn a_process_without_windows_has_none() {
        assert_eq!(window(0), Window::None);
        assert_eq!(window(u32::MAX), Window::None);
    }
}
