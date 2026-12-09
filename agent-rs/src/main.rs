#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod game_watch;
mod ipc;
mod nvme;
mod nvml;
mod overlay;
mod tweaks;

use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Instant;
use windows::core::w;
use windows::Win32::Foundation::{CloseHandle, GetLastError, ERROR_ALREADY_EXISTS, HANDLE};
use windows::Win32::System::Threading::{
    CreateMutexW, OpenProcess, WaitForSingleObject, INFINITE, PROCESS_SYNCHRONIZE,
};

pub struct AppState {
    pub started_at: Instant,
    pub shutdown: AtomicBool,
    pub game_boost_active: AtomicBool,
    pub overlay: Mutex<overlay::OverlayMetrics>,
    pub foreground_pid: std::sync::atomic::AtomicU32,
    pub overlay_hwnd: std::sync::atomic::AtomicIsize,
}

impl AppState {
    pub fn new() -> Arc<Self> {
        Arc::new(Self {
            started_at: Instant::now(),
            shutdown: AtomicBool::new(false),
            game_boost_active: AtomicBool::new(false),
            overlay: Mutex::new(overlay::OverlayMetrics::default()),
            foreground_pid: std::sync::atomic::AtomicU32::new(0),
            overlay_hwnd: std::sync::atomic::AtomicIsize::new(0),
        })
    }
}

fn acquire_single_instance() -> Option<HANDLE> {
    unsafe {
        let h = CreateMutexW(None, true, w!("Local\\ThgOptimization.Agent.v2")).ok()?;
        if GetLastError() == ERROR_ALREADY_EXISTS {
            let _ = CloseHandle(h);
            return None;
        }
        Some(h)
    }
}

fn main() {
    let args: Vec<String> = std::env::args().collect();
    let mut pipe_name = ipc::DEFAULT_PIPE_NAME.to_string();
    let mut custom_pipe = false;
    let mut enable_overlay = true;
    let mut enable_watch = true;
    let mut parent_pid: Option<u32> = None;

    let mut i = 1;
    while i < args.len() {
        match args[i].as_str() {
            "--pipe" if i + 1 < args.len() => {
                pipe_name = args[i + 1].clone();
                custom_pipe = true;
                i += 1;
            }
            "--parent-pid" if i + 1 < args.len() => {
                parent_pid = args[i + 1].parse::<u32>().ok().filter(|&p| p > 4);
                i += 1;
            }
            "--no-overlay" => enable_overlay = false,
            "--no-watch" => enable_watch = false,
            _ => {}
        }
        i += 1;
    }

    let _mutex_guard = if !custom_pipe {
        match acquire_single_instance() {
            Some(h) => Some(h),
            None => return,
        }
    } else {
        None
    };

    let state = AppState::new();

    if let Some(pid) = parent_pid {
        spawn_parent_watch(pid, Arc::clone(&state));
    }

    if enable_watch {
        game_watch::spawn(Arc::clone(&state));
    }
    if enable_overlay {
        overlay::spawn(Arc::clone(&state));
    }

    let _ = ipc::serve(&pipe_name, &state);
    state.shutdown.store(true, Ordering::SeqCst);

    if let Some(h) = _mutex_guard {
        unsafe {
            let _ = CloseHandle(h);
        }
    }
}

fn spawn_parent_watch(pid: u32, state: Arc<AppState>) {
    std::thread::Builder::new()
        .name("thg-parent-watch".into())
        .spawn(move || unsafe {
            let Ok(h) = OpenProcess(PROCESS_SYNCHRONIZE, false, pid) else {
                state.shutdown.store(true, Ordering::SeqCst);
                overlay::request_close(&state);
                return;
            };
            let _ = WaitForSingleObject(h, INFINITE);
            let _ = CloseHandle(h);
            state.shutdown.store(true, Ordering::SeqCst);
            overlay::request_close(&state);
        })
        .ok();
}
