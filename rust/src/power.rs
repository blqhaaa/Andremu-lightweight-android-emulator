//! Decides when an unused Android screen may rest.

#[derive(Debug, PartialEq, Clone, Copy)]
pub enum Action {
    Stay = 0,
    Sleep = 1,
    Wake = 2,
}

const HIDDEN_MS: u64 = 60_000;
const AWAY_MS: u64 = 600_000;

/// Modes: 0 never, 1 while minimized, 2 also when another window was in front for ten minutes.
/// The device is only woken here when ANDREMU put it to sleep, so the caller passes its own flag.
pub fn decide(mode: u32, window: u32, asleep: bool, hidden_ms: u64, away_ms: u64) -> Action {
    let rest = match (mode, window) {
        (1 | 2, 3) => hidden_ms >= HIDDEN_MS,
        (2, 2) => away_ms >= AWAY_MS,
        // No window: starting, closing or unknown. Keep the current state.
        (1 | 2, 0) => asleep,
        _ => false,
    };
    match (rest, asleep) {
        (true, false) => Action::Sleep,
        (false, true) => Action::Wake,
        _ => Action::Stay,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn follows_the_window() {
        assert_eq!(decide(1, 3, false, 59_999, 0), Action::Stay);
        assert_eq!(decide(1, 3, false, 60_000, 0), Action::Sleep);
        assert_eq!(decide(1, 3, true, 90_000, 0), Action::Stay);
        assert_eq!(decide(1, 1, true, 0, 0), Action::Wake);
        assert_eq!(decide(1, 2, true, 0, 5), Action::Wake);
        assert_eq!(decide(1, 2, false, 0, u64::MAX), Action::Stay);
        assert_eq!(decide(2, 2, false, 0, 600_000), Action::Sleep);
        assert_eq!(decide(2, 2, true, 0, 700_000), Action::Stay);
        assert_eq!(decide(2, 1, true, 0, 0), Action::Wake);
    }

    #[test]
    fn off_never_sleeps_and_restores_the_screen() {
        assert_eq!(decide(0, 3, false, u64::MAX, u64::MAX), Action::Stay);
        assert_eq!(decide(0, 3, true, u64::MAX, u64::MAX), Action::Wake);
    }

    #[test]
    fn missing_window_changes_nothing() {
        assert_eq!(decide(1, 0, true, 0, 0), Action::Stay);
        assert_eq!(decide(1, 0, false, u64::MAX, u64::MAX), Action::Stay);
    }
}
