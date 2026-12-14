use crate::AppState;
use std::sync::atomic::{AtomicIsize, Ordering};
use std::sync::{Arc, OnceLock};
use windows::Win32::Foundation::HWND;
use windows::Win32::UI::Accessibility::{SetWinEventHook, UnhookWinEvent, HWINEVENTHOOK};
use windows::Win32::UI::WindowsAndMessaging::{
    DispatchMessageW, GetMessageW, GetWindowThreadProcessId, TranslateMessage,
    EVENT_OBJECT_LOCATIONCHANGE, EVENT_SYSTEM_FOREGROUND, MSG, WINEVENT_OUTOFCONTEXT,
    WINEVENT_SKIPOWNPROCESS,
};

static WATCH_STATE: OnceLock<Arc<AppState>> = OnceLock::new();
static FOREGROUND_HWND: AtomicIsize = AtomicIsize::new(0);

pub fn foreground_hwnd_raw() -> isize {
    FOREGROUND_HWND.load(Ordering::Acquire)
}

fn is_tracked_foreground(hwnd_raw: isize, tracked_foreground_raw: isize) -> bool {
    hwnd_raw != 0 && hwnd_raw == tracked_foreground_raw
}

pub fn spawn(state: Arc<AppState>) {
    let _ = WATCH_STATE.set(Arc::clone(&state));
    std::thread::Builder::new()
        .name("thg-fg-watch".into())
        .spawn(move || unsafe { run_loop(state) })
        .ok();
}

unsafe fn run_loop(state: Arc<AppState>) {
    let hook = SetWinEventHook(
        EVENT_SYSTEM_FOREGROUND,
        EVENT_SYSTEM_FOREGROUND,
        None,
        Some(on_foreground),
        0,
        0,
        WINEVENT_OUTOFCONTEXT,
    );
    let location_hook = SetWinEventHook(
        EVENT_OBJECT_LOCATIONCHANGE,
        EVENT_OBJECT_LOCATIONCHANGE,
        None,
        Some(on_location_change),
        0,
        0,
        WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS,
    );

    let mut msg = MSG::default();
    while !state.shutdown.load(Ordering::Relaxed) && GetMessageW(&mut msg, None, 0, 0).0 > 0 {
        let _ = TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    if !hook.is_invalid() {
        let _ = UnhookWinEvent(hook);
    }
    if !location_hook.is_invalid() {
        let _ = UnhookWinEvent(location_hook);
    }
}

unsafe extern "system" fn on_foreground(
    _hook: HWINEVENTHOOK,
    _event: u32,
    hwnd: HWND,
    _id_object: i32,
    _id_child: i32,
    _event_thread: u32,
    _event_time: u32,
) {
    if hwnd.0.is_null() {
        return;
    }
    let mut pid = 0u32;
    GetWindowThreadProcessId(hwnd, Some(&mut pid));
    if pid > 4 {
        FOREGROUND_HWND.store(hwnd.0 as isize, Ordering::Release);
        if let Some(state) = WATCH_STATE.get() {
            state.foreground_pid.store(pid, Ordering::Relaxed);
            crate::overlay::request_reposition(state);
        }
    }
}

unsafe extern "system" fn on_location_change(
    _hook: HWINEVENTHOOK,
    _event: u32,
    hwnd: HWND,
    _id_object: i32,
    _id_child: i32,
    _event_thread: u32,
    _event_time: u32,
) {
    if hwnd.0.is_null() {
        return;
    }
    if !is_tracked_foreground(hwnd.0 as isize, foreground_hwnd_raw()) {
        return;
    }
    if let Some(state) = WATCH_STATE.get() {
        crate::overlay::request_reposition(state);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_the_tracked_foreground_window_triggers_reposition() {
        assert!(is_tracked_foreground(0x200, 0x200));
        assert!(!is_tracked_foreground(0x300, 0x200));
        assert!(!is_tracked_foreground(0, 0));
        assert!(!is_tracked_foreground(0x200, 0));
    }
}
