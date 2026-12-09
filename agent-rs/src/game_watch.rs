use crate::AppState;
use std::sync::atomic::Ordering;
use std::sync::{Arc, OnceLock};
use windows::Win32::Foundation::HWND;
use windows::Win32::UI::Accessibility::{SetWinEventHook, UnhookWinEvent, HWINEVENTHOOK};
use windows::Win32::UI::WindowsAndMessaging::{
    DispatchMessageW, GetMessageW, GetWindowThreadProcessId, TranslateMessage,
    EVENT_SYSTEM_FOREGROUND, MSG, WINEVENT_OUTOFCONTEXT,
};

static WATCH_STATE: OnceLock<Arc<AppState>> = OnceLock::new();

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

    let mut msg = MSG::default();
    while !state.shutdown.load(Ordering::Relaxed) && GetMessageW(&mut msg, None, 0, 0).into() {
        let _ = TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    if !hook.is_invalid() {
        let _ = UnhookWinEvent(hook);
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
        if let Some(state) = WATCH_STATE.get() {
            state.foreground_pid.store(pid, Ordering::Relaxed);
        }
    }
}
