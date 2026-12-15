#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod game_watch;
mod ipc;
mod nvme;
mod nvml;
mod overlay;
mod tweaks;

use std::ffi::c_void;
use std::io::Write as _;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Instant;
use windows::core::{s, w};
use windows::Win32::Foundation::{CloseHandle, GetLastError, ERROR_ALREADY_EXISTS, HANDLE};
use windows::Win32::System::LibraryLoader::{
    GetModuleHandleW, GetProcAddress, SetDefaultDllDirectories, SetDllDirectoryW,
    LOAD_LIBRARY_SEARCH_SYSTEM32,
};
use windows::Win32::System::Threading::{
    CreateMutexW, OpenProcess, WaitForSingleObject, INFINITE, PROCESS_SYNCHRONIZE,
};

pub fn is_valid_pipe_name(name: &str) -> bool {
    !name.is_empty()
        && name.len() <= 128
        && name
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'.' | b'_' | b'-'))
}

fn harden_process() {
    unsafe {
        let _ = SetDllDirectoryW(w!(""));
        let _ = SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);

        if let Ok(k32) = GetModuleHandleW(w!("kernel32.dll")) {
            if let Some(proc_addr) = GetProcAddress(k32, s!("SetProcessMitigationPolicy")) {
                type FnSetMitigation = unsafe extern "system" fn(i32, *const c_void, usize) -> i32;
                let set_policy: FnSetMitigation = std::mem::transmute(proc_addr);
                // ProcessExtensionPointDisablePolicy = 6, DisableExtensionPoints = 1
                let ext_flags: u32 = 1;
                let _ = set_policy(
                    6,
                    &ext_flags as *const u32 as *const c_void,
                    std::mem::size_of::<u32>(),
                );
                // ProcessImageLoadPolicy = 10, NoRemoteImages | NoLowMandatoryLabelImages | PreferSystem32Images = 0b111
                let img_flags: u32 = 0b111;
                let _ = set_policy(
                    10,
                    &img_flags as *const u32 as *const c_void,
                    std::mem::size_of::<u32>(),
                );
            }
        }
    }
}

pub struct AppState {
    pub started_at: Instant,
    pub shutdown: AtomicBool,
    pub game_boost_active: AtomicBool,
    pub overlay: Mutex<overlay::OverlayMetrics>,
    pub foreground_pid: std::sync::atomic::AtomicU32,
    pub overlay_hwnd: std::sync::atomic::AtomicIsize,
    /// Dono único do atalho do overlay: enquanto a UI está viva, ela registra o atalho (remapável); o agente só
    /// registra o Ctrl+Shift+O fixo com a interface fechada. True = a UI é a dona e o agente não registra.
    pub ui_owns_overlay_hotkey: AtomicBool,
    /// Se o RegisterHotKey do agente (interface fechada) deu certo. Guardado para não engolir o erro de registro.
    pub overlay_hotkey_registered: AtomicBool,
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
            ui_owns_overlay_hotkey: AtomicBool::new(false),
            overlay_hotkey_registered: AtomicBool::new(false),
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

/// Saída usada quando o serviço IPC não sobe; a interface separa essa falha de um início recusado.
const AGENT_SERVICE_FAILURE_EXIT_CODE: u8 = 2;

fn exit_code_for_serve(result: &std::io::Result<()>) -> u8 {
    if result.is_ok() {
        0
    } else {
        AGENT_SERVICE_FAILURE_EXIT_CODE
    }
}

fn main() -> std::process::ExitCode {
    harden_process();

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

    if !is_valid_pipe_name(&pipe_name) {
        return std::process::ExitCode::SUCCESS;
    }

    let _mutex_guard = if !custom_pipe {
        match acquire_single_instance() {
            Some(h) => Some(h),
            None => return std::process::ExitCode::SUCCESS,
        }
    } else {
        None
    };

    let state = AppState::new();

    if let Some(pid) = parent_pid {
        // Com --parent-pid a UI está viva: o atalho do overlay é dela, o agente não registra o seu.
        state.ui_owns_overlay_hotkey.store(true, Ordering::SeqCst);
        spawn_parent_watch(pid, Arc::clone(&state));
    }

    if enable_watch {
        game_watch::spawn(Arc::clone(&state));
    }
    if enable_overlay {
        overlay::spawn(Arc::clone(&state));
    }

    // No pipe padrão, só o tHgOptimization.exe da mesma pasta manda no agente. O --pipe existe só para os testes, com um nome
    // próprio que o agente instalado nunca usa: lá a checagem fica de fora.
    let serve_result = ipc::serve(&pipe_name, &state, !custom_pipe);
    if let Err(err) = &serve_result {
        state.shutdown.store(true, Ordering::SeqCst);
        overlay::request_close(&state);
        // Sem console no subsistema gráfico: o diagnóstico vai para stderr quando houver, e o código de saída avisa o pai.
        let mut stderr = std::io::stderr();
        let _ = writeln!(stderr, "ThgAgent: falha no servico IPC: {err}");
    }
    state.shutdown.store(true, Ordering::SeqCst);

    if let Some(h) = _mutex_guard {
        unsafe {
            let _ = CloseHandle(h);
        }
    }

    std::process::ExitCode::from(exit_code_for_serve(&serve_result))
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

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn validates_pipe_names() {
        assert!(is_valid_pipe_name("tHgOptimization.Agent.v2"));
        assert!(is_valid_pipe_name("thg-m5-rs-123"));
        assert!(!is_valid_pipe_name(""));
        assert!(!is_valid_pipe_name("../foo"));
        assert!(!is_valid_pipe_name(r"a\b"));
        assert!(!is_valid_pipe_name("pipe name"));
        assert!(!is_valid_pipe_name(&"a".repeat(129)));
    }

    #[test]
    fn failed_serve_result_uses_service_failure_exit_code() {
        let ok: std::io::Result<()> = Ok(());
        let failed: std::io::Result<()> =
            Err(std::io::Error::new(std::io::ErrorKind::PermissionDenied, "pipe negado"));
        assert_eq!(exit_code_for_serve(&ok), 0);
        assert_eq!(exit_code_for_serve(&failed), AGENT_SERVICE_FAILURE_EXIT_CODE);
        assert_ne!(AGENT_SERVICE_FAILURE_EXIT_CODE, 0);
    }
}
