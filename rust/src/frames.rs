//! Reads Android's `dumpsys` text without copying it.

/// The package in front, from `mCurrentFocus=Window{hash user package/activity}`.
pub fn focused(text: &[u8]) -> Option<&[u8]> {
    const KEY: &[u8] = b"mCurrentFocus=Window{";
    let mut from = 0;
    while let Some(at) = find(&text[from..], KEY) {
        let start = from + at + KEY.len();
        let rest = &text[start..];
        let end = rest.iter().position(|b| matches!(b, b'}' | b'\r' | b'\n')).unwrap_or(rest.len());
        let line = &rest[..end];
        // The name sits between the last space and the slash before the activity.
        for slash in (0..line.len()).filter(|&i| line[i] == b'/') {
            let begin = line[..slash].iter().rposition(|b| b.is_ascii_whitespace());
            if let Some(space) = begin {
                let name = &line[space + 1..slash];
                if valid(name) {
                    return Some(name);
                }
            }
        }
        from = start;
    }
    None
}

fn valid(name: &[u8]) -> bool {
    name.len() <= 255
        && name.first().is_some_and(u8::is_ascii_alphabetic)
        && name.iter().all(|b| b.is_ascii_alphanumeric() || matches!(b, b'_' | b'.'))
}

/// Frames per second of the newest window. Separate windows use separate clocks, so they are not mixed.
pub fn rate(text: &[u8], previous: i64) -> (Option<f64>, i64) {
    const MARK: &[u8] = b"---PROFILEDATA---";
    let mut latest: Vec<i64> = Vec::new();
    let mut frames: Vec<i64> = Vec::new();
    let mut rest = text;
    let Some(first) = find(rest, MARK) else { return (None, 0) };
    rest = &rest[first + MARK.len()..];
    loop {
        let next = find(rest, MARK);
        block(&rest[..next.unwrap_or(rest.len())], &mut frames);
        if frames.last() > latest.last() {
            std::mem::swap(&mut frames, &mut latest);
        }
        match next {
            Some(at) => rest = &rest[at + MARK.len()..],
            None => break,
        }
    }
    let Some(&end) = latest.last() else { return (None, 0) };
    if previous == 0 || end <= previous {
        return (None, end);
    }
    let start = latest.partition_point(|&ns| ns < previous.max(end - 1_000_000_000));
    let span = end - latest[start];
    if latest.len() - start < 3 || span < 100_000_000 {
        return (None, end);
    }
    (Some((latest.len() - 1 - start) as f64 * 1e9 / span as f64), end)
}

fn block(text: &[u8], frames: &mut Vec<i64>) {
    frames.clear();
    let mut rows = text.split(|&b| b == b'\n').map(<[u8]>::trim_ascii).filter(|r| !r.is_empty());
    let Some(header) = rows.next().filter(|r| r.starts_with(b"Flags,")) else { return };
    let Some(column) = header.split(|&b| b == b',').position(|c| c == b"FrameCompleted") else { return };
    for row in rows {
        let mut fields = row.split(|&b| b == b',');
        if fields.next() != Some(b"0") {
            continue;
        }
        let value = fields.nth(column - 1).and_then(|f| std::str::from_utf8(f).ok()).and_then(|f| f.parse::<i64>().ok());
        if let Some(ns) = value.filter(|&n| n > 0 && n < i64::MAX && frames.last().is_none_or(|&l| n > l)) {
            frames.push(ns);
        }
    }
}

fn find(text: &[u8], key: &[u8]) -> Option<usize> {
    let mut from = 0;
    while let Some(at) = text[from..].iter().position(|&b| b == key[0]) {
        if text[from + at..].starts_with(key) {
            return Some(from + at);
        }
        from += at + 1;
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    const SAMPLE: &[u8] = b"---PROFILEDATA---\nFlags,IntendedVsync,FrameCompleted,\n0,1,100000000,\n1,2,140000000,\n0,3,150000000,\n0,4,200000000,\n---PROFILEDATA---";

    #[test]
    fn finds_only_clean_package_names() {
        assert_eq!(focused(b" mCurrentFocus=Window{7aa u0 com.example.app/.Main}"), Some(&b"com.example.app"[..]));
        assert_eq!(focused(b"mCurrentFocus=Window{0 u0 com.test;quit/.Main}"), None);
        assert_eq!(focused(b"mCurrentFocus=null\n mCurrentFocus=Window{1 u0 a.b/c}"), Some(&b"a.b"[..]));
        assert_eq!(focused(b"mCurrentFocus=Window{1 u0 NotificationShade}\n x a.b/c}"), None);
        assert_eq!(focused(b"mCurrentFocus=Window{"), None);
        assert_eq!(focused(b""), None);
    }

    #[test]
    fn measures_recent_frames() {
        assert_eq!(rate(SAMPLE, 100_000_000), (Some(20.0), 200_000_000));
        assert_eq!(rate(SAMPLE, 0), (None, 200_000_000));
        assert_eq!(rate(SAMPLE, 200_000_000), (None, 200_000_000));
        assert_eq!(rate(b"unknown format", 1), (None, 0));
        assert_eq!(rate(b"---PROFILEDATA---\nFlags,FrameCompleted\n0\n0,x\n0,-4\n\xff\xfe", 1), (None, 0));
    }
}
