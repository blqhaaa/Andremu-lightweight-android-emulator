//! Folder sizes and removal of a device's fast start save.

use std::fs;
use std::io::{Error, ErrorKind, Result};
use std::os::windows::ffi::OsStrExt;
use std::os::windows::fs::MetadataExt;
use std::path::{Path, PathBuf};

const SPARSE: u32 = 0x200;
const REPARSE: u32 = 0x400;
const COMPRESSED: u32 = 0x800;
const DIRECTORY: u32 = 0x10;
const NOT_A_DIRECTORY: i32 = 267;
const LEFTOVER: &str = ".andremu-cleared-";

#[link(name = "kernel32")]
extern "system" {
    fn GetCompressedFileSizeW(name: *const u16, high: *mut u32) -> u32;
    fn SetLastError(code: u32);
}

#[derive(Debug, PartialEq)]
pub struct Usage {
    pub logical: u64,
    pub physical: Option<u64>,
}

/// `\\?\` lifts the 260 character limit for local paths.
fn long(path: &Path) -> PathBuf {
    let text = path.as_os_str().to_string_lossy();
    if text.as_bytes().get(1) == Some(&b':') && !text.contains('/') {
        let mut full = std::ffi::OsString::from(r"\\?\");
        full.push(path.as_os_str());
        return full.into();
    }
    path.into()
}

fn allocated(path: &Path) -> Option<u64> {
    let name: Vec<u16> = path.as_os_str().encode_wide().chain([0]).collect();
    let mut high = 0;
    unsafe {
        SetLastError(0);
        let low = GetCompressedFileSizeW(name.as_ptr(), &mut high);
        if low == u32::MAX && Error::last_os_error().raw_os_error() != Some(0) {
            return None;
        }
        Some((high as u64) << 32 | low as u64)
    }
}

/// Links are skipped, so a folder is never counted twice or followed elsewhere.
pub fn usage(folder: &Path) -> Result<Usage> {
    let mut total = Usage { logical: 0, physical: Some(0) };
    let mut folders = vec![long(folder)];
    while let Some(current) = folders.pop() {
        for entry in fs::read_dir(current)? {
            let entry = entry?;
            let listed = entry.metadata()?;
            let kind = listed.file_attributes();
            if kind & REPARSE != 0 {
                continue;
            }
            let path = entry.path();
            if kind & DIRECTORY != 0 {
                folders.push(path);
                continue;
            }
            let physical = allocated(&path);
            // Ordinary files use what they contain. A listing can lag behind an open file,
            // so ask the file itself when the two numbers may differ.
            total.logical += match physical {
                Some(size) if kind & (SPARSE | COMPRESSED) == 0 => size,
                _ => fs::symlink_metadata(&path).map_or(listed.len(), |m| m.len()),
            };
            total.physical = total.physical.zip(physical).map(|(a, b)| a + b);
        }
    }
    Ok(total)
}

/// None when the folder does not exist. A link or file in its place is an error.
fn real_folder(path: &Path) -> Result<Option<()>> {
    match fs::symlink_metadata(path) {
        Ok(m) if m.file_attributes() & (DIRECTORY | REPARSE) == DIRECTORY => Ok(Some(())),
        Ok(_) => Err(Error::from_raw_os_error(NOT_A_DIRECTORY)),
        Err(e) if e.kind() == ErrorKind::NotFound => Ok(None),
        Err(e) => Err(e),
    }
}

/// The save is renamed first. If Windows refuses because a file is open, nothing has changed.
pub fn clear_save(device: &Path) -> Result<u64> {
    let device = long(device);
    real_folder(&device)?.ok_or_else(|| Error::from_raw_os_error(3))?;
    let saves = device.join("snapshots");
    if real_folder(&saves)?.is_some() {
        let save = saves.join("default_boot");
        if real_folder(&save)?.is_some() {
            let mut number = 0;
            let mut target = device.join(format!("{LEFTOVER}{number}"));
            while fs::symlink_metadata(&target).is_ok() {
                number += 1;
                target = device.join(format!("{LEFTOVER}{number}"));
            }
            fs::rename(&save, &target)?;
        }
    }
    // This also finishes a removal that was interrupted earlier.
    let mut freed = 0;
    for entry in fs::read_dir(&device)? {
        let entry = entry?;
        let ours = entry.file_name().to_str().and_then(|n| n.strip_prefix(LEFTOVER)).is_some_and(|n| n.parse::<u32>().is_ok());
        if !ours || real_folder(&entry.path())?.is_none() {
            continue;
        }
        let size = usage(&entry.path())?;
        fs::remove_dir_all(entry.path())?;
        freed += size.physical.unwrap_or(size.logical);
    }
    Ok(freed)
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Folder(PathBuf);
    impl Folder {
        fn new(name: &str) -> Self {
            let path = std::env::temp_dir().join(format!("andremu-core-{}-{name}", std::process::id()));
            fs::create_dir_all(&path).unwrap();
            Self(path)
        }
        fn file(&self, name: &str, size: usize) -> PathBuf {
            let path = self.0.join(name);
            fs::create_dir_all(path.parent().unwrap()).unwrap();
            fs::write(&path, vec![1; size]).unwrap();
            path
        }
    }
    impl Drop for Folder {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn counts_nested_files() {
        let f = Folder::new("usage");
        f.file("a.bin", 10_000);
        f.file(r"one\two\b.bin", 5_000);
        f.file("empty", 0);
        assert_eq!(usage(&f.0).unwrap(), Usage { logical: 15_000, physical: Some(15_000) });
        assert!(usage(&f.0.join("missing")).is_err());
    }

    #[test]
    fn clears_only_the_fast_start_save() {
        let f = Folder::new("clear");
        f.file(r"snapshots\default_boot\ram.bin", 7_000);
        f.file(r".andremu-cleared-0\ram.bin", 1_000);
        let named = f.file(r"snapshots\mine\ram.bin", 100);
        let data = f.file("userdata-qemu.img", 100);
        assert_eq!(clear_save(&f.0).unwrap(), 8_000);
        assert!(named.exists() && data.exists());
        assert!(!f.0.join(r"snapshots\default_boot").exists());
        assert_eq!(fs::read_dir(&f.0).unwrap().count(), 2);
        assert_eq!(clear_save(&f.0).unwrap(), 0);
        assert!(clear_save(&f.0.join("missing")).is_err());
    }

    #[test]
    fn a_save_in_use_is_left_alone() {
        let f = Folder::new("busy");
        let ram = f.file(r"snapshots\default_boot\ram.bin", 100);
        let _open = fs::File::open(&ram).unwrap();
        assert!(clear_save(&f.0).is_err());
        assert!(ram.exists());
    }

    #[test]
    fn links_are_refused() {
        let f = Folder::new("link");
        let kept = f.file(r"elsewhere\ram.bin", 100);
        fs::create_dir_all(f.0.join(r"device\snapshots")).unwrap();
        let link = f.0.join(r"device\snapshots\default_boot");
        // Junctions need no administrator rights, unlike symbolic links.
        let made = std::process::Command::new("cmd").args(["/c", "mklink", "/J"]).arg(&link).arg(f.0.join("elsewhere")).output().unwrap();
        assert!(made.status.success());
        assert!(clear_save(&f.0.join("device")).is_err());
        assert!(kept.exists());
        assert_eq!(usage(&f.0.join("device")).unwrap().logical, 0);
        fs::remove_dir(link).unwrap();
    }
}
