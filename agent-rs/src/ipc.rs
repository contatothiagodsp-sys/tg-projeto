use crate::{nvme, overlay, tweaks, AppState};
use serde::{Deserialize, Serialize};
use std::collections::HashMap;
use std::ffi::c_void;
use std::sync::atomic::Ordering;
use std::sync::Arc;
use std::time::{Duration, Instant};
use windows::core::{PCWSTR, PWSTR};
use windows::Win32::Foundation::{
    CloseHandle, GetLastError, LocalFree, ERROR_BROKEN_PIPE, ERROR_IO_PENDING,
    ERROR_PIPE_CONNECTED, HANDLE, HLOCAL, WAIT_OBJECT_0,
};
use windows::Win32::Security::Authorization::{
    ConvertStringSecurityDescriptorToSecurityDescriptorW, SDDL_REVISION_1,
};
use windows::Win32::Security::{
    GetTokenInformation, TokenElevation, TokenUser, PSECURITY_DESCRIPTOR, SECURITY_ATTRIBUTES,
    TOKEN_ELEVATION, TOKEN_QUERY, TOKEN_USER,
};
use windows::Win32::Storage::FileSystem::{
    ReadFile, WriteFile, FILE_FLAG_FIRST_PIPE_INSTANCE, FILE_FLAG_OVERLAPPED,
    PIPE_ACCESS_DUPLEX,
};
use windows::Win32::System::IO::{CancelIoEx, GetOverlappedResult, OVERLAPPED};
use windows::Win32::System::Pipes::{
    ConnectNamedPipe, CreateNamedPipeW, DisconnectNamedPipe, PIPE_READMODE_BYTE,
    PIPE_REJECT_REMOTE_CLIENTS, PIPE_TYPE_BYTE, PIPE_WAIT,
};
use windows::Win32::System::ProcessStatus::{GetProcessMemoryInfo, PROCESS_MEMORY_COUNTERS};
use windows::Win32::System::SystemInformation::{GlobalMemoryStatusEx, MEMORYSTATUSEX};
use windows::Win32::System::Threading::{
    CreateEventW, GetCurrentProcess, OpenProcessToken, ResetEvent, WaitForSingleObject,
};

pub const DEFAULT_PIPE_NAME: &str = "tHgOptimization.Agent.v2";
pub const MAX_MESSAGE_BYTES: usize = 16 * 1024;
const PIPE_IO_TIMEOUT_MS: u32 = 3000;
const REJECTED_CLIENT_DRAIN_MS: u32 = 200;
/// Instâncias do pipe atendidas ao mesmo tempo (a UI faz no máximo umas poucas chamadas simultâneas).
const PIPE_INSTANCES: u32 = 4;
/// Capacidades anunciadas no status. Campo aditivo: clientes e agentes 3.2.1 continuam funcionando sem ele.
pub const CAPABILITIES: &[&str] = &[
    "overlay-hotkey-owner",
    "overlay-metrics",
    "game-boost",
    "nvme-health",
    "purge-ram",
];

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AgentRequest {
    pub command: String,
    #[serde(default)]
    pub args: Option<HashMap<String, String>>,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AgentStatusPayload {
    pub pid: u32,
    pub working_set_mb: u64,
    pub private_mb: u64,
    pub uptime_seconds: u64,
    pub total_ram_mb: u64,
    pub avail_ram_mb: u64,
    pub version: &'static str,
    /// Rodando como administrador (tarefa agendada)? Sem isso NVMe e limpeza de RAM não funcionam.
    pub elevated: bool,
    pub capabilities: Vec<&'static str>,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AgentResponse {
    pub ok: bool,
    pub message: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub status: Option<AgentStatusPayload>,
    #[serde(default)]
    pub freed_bytes: u64,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub data: Option<String>,
}

impl AgentResponse {
    pub fn ok(msg: impl Into<String>) -> Self {
        Self {
            ok: true,
            message: msg.into(),
            status: None,
            freed_bytes: 0,
            data: None,
        }
    }

    pub fn err(msg: impl Into<String>) -> Self {
        Self {
            ok: false,
            message: msg.into(),
            status: None,
            freed_bytes: 0,
            data: None,
        }
    }
}

fn is_valid_sid(sid: &str) -> bool {
    sid.starts_with("S-1-")
        && sid.len() >= 6
        && sid.len() <= 128
        && sid[4..].bytes().all(|b| b.is_ascii_digit() || b == b'-')
}

pub fn build_sddl_for_current_user(user_sid: Option<&str>) -> String {
    match user_sid {
        Some(sid) if is_valid_sid(sid) => {
            // Least privilege for the user client: Read/Write/Sync without WRITE_DAC/WRITE_OWNER/FILE_CREATE_PIPE_INSTANCE.
            format!("D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x0012019b;;;{sid})")
        }
        _ => "D:P(A;;GA;;;SY)(A;;GA;;;BA)".to_string(),
    }
}

fn is_elevated() -> bool {
    unsafe {
        let mut token = HANDLE::default();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token).is_err() {
            return false;
        }
        let mut elevation = TOKEN_ELEVATION::default();
        let mut len = 0u32;
        let ok = GetTokenInformation(
            token,
            TokenElevation,
            Some(&mut elevation as *mut TOKEN_ELEVATION as *mut c_void),
            std::mem::size_of::<TOKEN_ELEVATION>() as u32,
            &mut len,
        )
        .is_ok();
        let _ = CloseHandle(token);
        ok && elevation.TokenIsElevated != 0
    }
}

fn current_user_sid_string() -> Option<String> {
    use windows::Win32::Security::Authorization::ConvertSidToStringSidW;
    unsafe {
        let mut token = HANDLE::default();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token).is_err() {
            return None;
        }
        let mut len = 0u32;
        let _ = GetTokenInformation(token, TokenUser, None, 0, &mut len);
        if len == 0 {
            let _ = CloseHandle(token);
            return None;
        }
        let mut buf = vec![0u8; len as usize];
        let ok = GetTokenInformation(
            token,
            TokenUser,
            Some(buf.as_mut_ptr() as *mut c_void),
            len,
            &mut len,
        )
        .is_ok();
        let _ = CloseHandle(token);
        if !ok {
            return None;
        }
        let user = &*(buf.as_ptr() as *const TOKEN_USER);
        let mut sid_pwstr = PWSTR::null();
        if ConvertSidToStringSidW(user.User.Sid, &mut sid_pwstr).is_err() || sid_pwstr.is_null() {
            return None;
        }
        let sid_str = sid_pwstr.to_string().ok();
        let _ = LocalFree(Some(HLOCAL(sid_pwstr.0 as *mut c_void)));
        sid_str
    }
}

/// O cliente do pipe padrão precisa ser o tHgOptimization.exe da mesma pasta do agente. A ACL já restringe ao usuário, mas
/// qualquer programa desse usuário passaria por ela; este é o portão de quem pode mandar no agente elevado.
/// Limite conhecido: conferir o caminho do cliente não protege contra injeção em um tHgOptimization.exe sem elevação;
/// por isso a lista de comandos do agente deve continuar fechada e sem efeito perigoso.
pub fn is_expected_client(client_image: &std::path::Path, agent_exe: &std::path::Path) -> bool {
    let Some(dir) = agent_exe.parent() else {
        return false;
    };
    let expected = dir.join("tHgOptimization.exe");
    client_image.to_string_lossy().to_lowercase() == expected.to_string_lossy().to_lowercase()
}

fn client_image(pipe: HANDLE) -> Option<std::path::PathBuf> {
    use windows::Win32::System::Pipes::GetNamedPipeClientProcessId;
    use windows::Win32::System::Threading::{
        OpenProcess, QueryFullProcessImageNameW, PROCESS_NAME_WIN32, PROCESS_QUERY_LIMITED_INFORMATION,
    };
    unsafe {
        let mut pid = 0u32;
        GetNamedPipeClientProcessId(pipe, &mut pid).ok()?;
        if pid == 0 {
            return None;
        }
        let process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid).ok()?;
        let mut buf = vec![0u16; 1024];
        let mut len = buf.len() as u32;
        let ok = QueryFullProcessImageNameW(process, PROCESS_NAME_WIN32, PWSTR(buf.as_mut_ptr()), &mut len).is_ok();
        let _ = CloseHandle(process);
        if !ok || len == 0 || len as usize > buf.len() {
            return None;
        }
        Some(std::path::PathBuf::from(String::from_utf16_lossy(&buf[..len as usize])))
    }
}

fn client_allowed(pipe: HANDLE) -> bool {
    let Ok(agent) = std::env::current_exe() else {
        return false;
    };
    client_image(pipe).is_some_and(|img| is_expected_client(&img, &agent))
}

pub fn serve(pipe_name: &str, state: &Arc<AppState>, verify_client: bool) -> std::io::Result<()> {
    if !crate::is_valid_pipe_name(pipe_name) {
        return Err(std::io::Error::new(
            std::io::ErrorKind::InvalidInput,
            "Nome de pipe inválido.",
        ));
    }
    let full_pipe = format!(r"\\.\pipe\{pipe_name}");
    let pipe_wide: Vec<u16> = full_pipe.encode_utf16().chain(std::iter::once(0)).collect();
    let sddl = build_sddl_for_current_user(current_user_sid_string().as_deref());
    let sddl_wide: Vec<u16> = sddl.encode_utf16().chain(std::iter::once(0)).collect();

    let mut sd = PSECURITY_DESCRIPTOR::default();
    unsafe {
        ConvertStringSecurityDescriptorToSecurityDescriptorW(
            PCWSTR(sddl_wide.as_ptr()),
            SDDL_REVISION_1,
            &mut sd,
            None,
        )
        .map_err(|e| std::io::Error::new(std::io::ErrorKind::PermissionDenied, e.to_string()))?;
    }

    let sa = SECURITY_ATTRIBUTES {
        nLength: std::mem::size_of::<SECURITY_ATTRIBUTES>() as u32,
        lpSecurityDescriptor: sd.0,
        bInheritHandle: false.into(),
    };

    // Uma instância anterior pode estar fechando (o nome ainda existe por um instante): tenta por até ~10 s antes de desistir.
    // A primeira instância leva FILE_FLAG_FIRST_PIPE_INSTANCE (ninguém mais pode ter criado o nome antes); as outras, não.
    let create = |first: bool| unsafe {
        let open_mode = if first {
            PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE | FILE_FLAG_OVERLAPPED
        } else {
            PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED
        };
        CreateNamedPipeW(
            PCWSTR(pipe_wide.as_ptr()),
            open_mode,
            PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
            PIPE_INSTANCES,
            MAX_MESSAGE_BYTES as u32,
            MAX_MESSAGE_BYTES as u32,
            PIPE_IO_TIMEOUT_MS,
            Some(&sa),
        )
    };
    let mut attempt = 0;
    let first = loop {
        let p = create(true);
        attempt += 1;
        if !p.is_invalid() || state.shutdown.load(Ordering::Relaxed) || attempt >= 20 {
            break p;
        }
        std::thread::sleep(Duration::from_millis(500));
    };
    let mut pipes = Vec::with_capacity(PIPE_INSTANCES as usize);
    if !first.is_invalid() {
        pipes.push(first);
        for _ in 1..PIPE_INSTANCES {
            let p = create(false);
            if !p.is_invalid() {
                pipes.push(p);
            }
        }
    }

    unsafe {
        if !sd.0.is_null() {
            let _ = LocalFree(Some(HLOCAL(sd.0)));
        }
    }

    if pipes.is_empty() {
        return Err(std::io::Error::last_os_error());
    }

    // Uma thread por instância: um comando lento (nvme-health, purge-ram) ocupa só a dele, e a UI continua sendo atendida
    // pelas outras em vez de estourar o prazo e tentar subir um segundo agente.
    std::thread::scope(|scope| {
        for pipe in &pipes {
            let raw = pipe.0 as usize; // HANDLE não é Send; o valor cru é, e cada thread usa só o seu.
            scope.spawn(move || serve_instance(HANDLE(raw as *mut c_void), state, verify_client));
        }
    });

    for pipe in pipes {
        unsafe {
            let _ = CloseHandle(pipe);
        }
    }
    Ok(())
}

fn serve_instance(pipe: HANDLE, state: &Arc<AppState>, verify_client: bool) {
    while !state.shutdown.load(Ordering::Relaxed) {
        let connected = wait_connect(pipe, PIPE_IO_TIMEOUT_MS, state);
        if connected {
            if verify_client && !client_allowed(pipe) {
                if let Ok(mut out) = serde_json::to_vec(&AgentResponse::err("Cliente não autorizado.")) {
                    out.push(b'\n');
                    write_all_overlapped(pipe, &out);
                }
                wait_client_close(pipe, REJECTED_CLIENT_DRAIN_MS);
            } else {
                handle_connection(pipe, state);
                wait_client_close(pipe, PIPE_IO_TIMEOUT_MS);
            }
            unsafe {
                let _ = DisconnectNamedPipe(pipe);
            }
        }
    }
}

fn wait_client_close(pipe: HANDLE, timeout_ms: u32) {
    let deadline = Instant::now() + Duration::from_millis(timeout_ms as u64);
    unsafe {
        let Ok(ev) = CreateEventW(None, true, false, None) else {
            return;
        };
        let mut buf = [0u8; 64];
        loop {
            let remaining = deadline.saturating_duration_since(Instant::now());
            if remaining.is_zero() {
                break;
            }
            let wait_ms = remaining.as_millis().min(timeout_ms as u128) as u32;
            let _ = ResetEvent(ev);
            let mut ov = OVERLAPPED {
                hEvent: ev,
                ..Default::default()
            };
            let mut n = 0u32;
            let call = ReadFile(pipe, Some(&mut buf), Some(&mut n), Some(&mut ov));
            if call.is_err() {
                let err = GetLastError();
                if err == ERROR_IO_PENDING {
                    if WaitForSingleObject(ev, wait_ms) != WAIT_OBJECT_0 {
                        let _ = CancelIoEx(pipe, Some(&ov));
                        let mut dummy = 0u32;
                        let _ = GetOverlappedResult(pipe, &ov, &mut dummy, true);
                        break;
                    }
                    if GetOverlappedResult(pipe, &ov, &mut n, false).is_err() {
                        break;
                    }
                } else {
                    break;
                }
            }
            if n == 0 {
                break;
            }
        }
        let _ = CloseHandle(ev);
    }
}

fn wait_connect(pipe: HANDLE, poll_ms: u32, state: &Arc<AppState>) -> bool {
    unsafe {
        let Ok(ev) = CreateEventW(None, true, false, None) else {
            return false;
        };
        let mut ov = OVERLAPPED {
            hEvent: ev,
            ..Default::default()
        };
        let res = ConnectNamedPipe(pipe, Some(&mut ov));
        if res.is_ok() {
            let _ = CloseHandle(ev);
            return true;
        }
        let err = GetLastError();
        if err == ERROR_PIPE_CONNECTED {
            let _ = CloseHandle(ev);
            return true;
        }
        if err != ERROR_IO_PENDING {
            let _ = CloseHandle(ev);
            return false;
        }
        loop {
            if state.shutdown.load(Ordering::Relaxed) {
                let _ = CancelIoEx(pipe, Some(&ov));
                let mut dummy = 0u32;
                let _ = GetOverlappedResult(pipe, &ov, &mut dummy, true);
                let _ = CloseHandle(ev);
                return false;
            }
            if WaitForSingleObject(ev, poll_ms.min(250)) == WAIT_OBJECT_0 {
                let mut dummy = 0u32;
                let ok = GetOverlappedResult(pipe, &ov, &mut dummy, false).is_ok();
                let _ = CloseHandle(ev);
                return ok;
            }
        }
    }
}

fn read_bounded_line(pipe: HANDLE) -> Result<Vec<u8>, &'static str> {
    let mut buf = [0u8; MAX_MESSAGE_BYTES + 1];
    let mut filled = 0usize;
    let deadline = Instant::now() + Duration::from_millis(PIPE_IO_TIMEOUT_MS as u64);
    unsafe {
        let Ok(ev) = CreateEventW(None, true, false, None) else {
            return Err("Falha de evento no pipe.");
        };
        let result = loop {
            if filled >= MAX_MESSAGE_BYTES {
                break Err("Requisição excedeu 16 KB.");
            }
            let remaining = deadline.saturating_duration_since(Instant::now());
            if remaining.is_zero() {
                break Err("Timeout lendo do pipe.");
            }
            let wait_ms = remaining.as_millis().min(PIPE_IO_TIMEOUT_MS as u128) as u32;
            let _ = ResetEvent(ev);
            let mut ov = OVERLAPPED {
                hEvent: ev,
                ..Default::default()
            };
            let mut n = 0u32;
            let chunk_start = filled;
            let slice = &mut buf[chunk_start..=MAX_MESSAGE_BYTES];
            let call = ReadFile(pipe, Some(slice), Some(&mut n), Some(&mut ov));
            if call.is_err() {
                let err = GetLastError();
                if err == ERROR_IO_PENDING {
                    if WaitForSingleObject(ev, wait_ms) != WAIT_OBJECT_0 {
                        let _ = CancelIoEx(pipe, Some(&ov));
                        let mut dummy = 0u32;
                        let _ = GetOverlappedResult(pipe, &ov, &mut dummy, true);
                        break Err("Timeout lendo do pipe.");
                    }
                    if GetOverlappedResult(pipe, &ov, &mut n, false).is_err() {
                        break Err("Cliente desconectou.");
                    }
                } else if err == ERROR_BROKEN_PIPE {
                    break Err("Cliente desconectou.");
                } else {
                    break Err("Erro de leitura no pipe.");
                }
            }
            if n == 0 {
                break Err("Requisição vazia.");
            }
            let end = filled + n as usize;
            if let Some(rel) = buf[filled..end].iter().position(|&b| b == b'\n') {
                let line_end = filled + rel;
                if line_end > MAX_MESSAGE_BYTES {
                    break Err("Requisição excedeu 16 KB.");
                }
                break Ok(buf[..line_end].to_vec());
            }
            filled = end;
        };
        let _ = CloseHandle(ev);
        result
    }
}

fn write_all_overlapped(pipe: HANDLE, bytes: &[u8]) {
    let deadline = Instant::now() + Duration::from_millis(PIPE_IO_TIMEOUT_MS as u64);
    unsafe {
        let Ok(ev) = CreateEventW(None, true, false, None) else {
            return;
        };
        let mut offset = 0usize;
        while offset < bytes.len() {
            let remaining = deadline.saturating_duration_since(Instant::now());
            if remaining.is_zero() {
                break;
            }
            let wait_ms = remaining.as_millis().min(PIPE_IO_TIMEOUT_MS as u128) as u32;
            let _ = ResetEvent(ev);
            let mut ov = OVERLAPPED {
                hEvent: ev,
                ..Default::default()
            };
            let mut written = 0u32;
            let res = WriteFile(pipe, Some(&bytes[offset..]), Some(&mut written), Some(&mut ov));
            if res.is_err() {
                if GetLastError() == ERROR_IO_PENDING {
                    if WaitForSingleObject(ev, wait_ms) == WAIT_OBJECT_0 {
                        if GetOverlappedResult(pipe, &ov, &mut written, false).is_err() {
                            break;
                        }
                    } else {
                        let _ = CancelIoEx(pipe, Some(&ov));
                        let mut dummy = 0u32;
                        let _ = GetOverlappedResult(pipe, &ov, &mut dummy, true);
                        break;
                    }
                } else {
                    break;
                }
            }
            if written == 0 {
                break;
            }
            offset += written as usize;
        }
        let _ = CloseHandle(ev);
    }
}

fn handle_connection(pipe: HANDLE, state: &Arc<AppState>) {
    let resp = match read_bounded_line(pipe) {
        Err(msg) => AgentResponse::err(msg),
        Ok(bytes) => match parse_and_dispatch(&bytes, state) {
            Ok(r) => r,
            Err(msg) => AgentResponse::err(msg),
        },
    };

    if let Ok(mut out) = serde_json::to_vec(&resp) {
        out.push(b'\n');
        write_all_overlapped(pipe, &out);
    }
}

pub fn parse_and_dispatch(bytes: &[u8], state: &Arc<AppState>) -> Result<AgentResponse, &'static str> {
    if bytes.len() > MAX_MESSAGE_BYTES {
        return Err("Requisição excedeu 16 KB.");
    }
    let req: AgentRequest = serde_json::from_slice(bytes).map_err(|_| "JSON inválido.")?;
    validate_request(&req)?;
    Ok(dispatch(req, state))
}

pub const MAX_COMMAND_CHARS: usize = 32;
pub const MAX_ARGS: usize = 16;
pub const MAX_ARG_KEY_CHARS: usize = 32;
pub const MAX_ARG_VALUE_CHARS: usize = 256;

/// Formato de cada parte antes de qualquer comando rodar no agente elevado: nome do comando e chaves só com
/// letras, números e hífen; poucos argumentos; valores curtos e sem caracteres de controle.
pub fn validate_request(req: &AgentRequest) -> Result<(), &'static str> {
    let simple = |s: &str, max: usize| {
        !s.is_empty() && s.chars().count() <= max && s.chars().all(|c| c.is_ascii_alphanumeric() || c == '-' || c == '_')
    };
    if !simple(req.command.trim(), MAX_COMMAND_CHARS) {
        return Err("Nome de comando inválido.");
    }
    if let Some(args) = &req.args {
        if args.len() > MAX_ARGS {
            return Err("Argumentos demais.");
        }
        for (k, v) in args {
            if !simple(k, MAX_ARG_KEY_CHARS) {
                return Err("Nome de argumento inválido.");
            }
            if v.chars().count() > MAX_ARG_VALUE_CHARS || v.chars().any(char::is_control) {
                return Err("Valor de argumento inválido.");
            }
        }
    }
    Ok(())
}

fn dispatch(req: AgentRequest, state: &Arc<AppState>) -> AgentResponse {
    match req.command.trim().to_ascii_lowercase().as_str() {
        "ping" => AgentResponse::ok("pong"),
        "status" => AgentResponse {
            ok: true,
            message: "ok".to_string(),
            status: Some(collect_status(state)),
            freed_bytes: 0,
            data: None,
        },
        "purge-ram" => {
            let (ok, freed, msg) = tweaks::purge_standby_ram();
            AgentResponse {
                ok,
                message: msg,
                status: None,
                freed_bytes: freed,
                data: None,
            }
        }
        "overlay-show" => {
            // Sem renderizador (overlay desligado, Direct2D indisponível) a resposta é erro: a UI mostra o overlay dela.
            if !overlay::is_ready() {
                return AgentResponse::err("Overlay do agente indisponível.");
            }
            overlay::set_visible(state, true);
            AgentResponse::ok("overlay-visible")
        }
        "overlay-hide" => {
            overlay::set_visible(state, false);
            AgentResponse::ok("overlay-hidden")
        }
        "overlay-update" => {
            if let Some(args) = &req.args {
                overlay::update_metrics(state, args);
            }
            AgentResponse::ok("overlay-updated")
        }
        "overlay-hotkey-owner" => {
            // Dono único do atalho do overlay: a UI manda quando abre (dona) e quando fecha (devolve ao agente).
            match req
                .args
                .as_ref()
                .and_then(|a| a.get("owner"))
                .map(String::as_str)
            {
                Some("ui") => {
                    overlay::set_hotkey_owner(state, true);
                    AgentResponse::ok("overlay-hotkey-ui")
                }
                Some("agent") => {
                    overlay::set_hotkey_owner(state, false);
                    AgentResponse::ok("overlay-hotkey-agent")
                }
                _ => AgentResponse::err("Dono do atalho inválido (use \"ui\" ou \"agent\")."),
            }
        }
        "overlay-hotkey-status" => {
            // Expõe o dono e se o registro do agente deu certo (não engole o erro de RegisterHotKey).
            let owner = if state.ui_owns_overlay_hotkey.load(Ordering::Acquire) {
                "ui"
            } else {
                "agent"
            };
            let registered = state.overlay_hotkey_registered.load(Ordering::Acquire);
            AgentResponse {
                ok: true,
                message: format!("overlay-hotkey owner={owner} registered={registered}"),
                status: None,
                freed_bytes: 0,
                data: None,
            }
        }
        "game-boost-start" => {
            // Sem timer de 0,5 ms aqui: NtSetTimerResolution vale para o processo que pede (o agente), não para o jogo.
            state.game_boost_active.store(true, Ordering::SeqCst);
            AgentResponse::ok("game-boost-active")
        }
        "game-boost-stop" => {
            state.game_boost_active.store(false, Ordering::SeqCst);
            AgentResponse::ok("game-boost-stopped")
        }
        "nvme-health" => {
            let logs = nvme::read_all_nvme_health();
            let json = serde_json::to_string(&logs).unwrap_or_else(|_| "[]".to_string());
            AgentResponse {
                ok: true,
                message: format!("{} unidade(s) NVMe lida(s).", logs.len()),
                status: None,
                freed_bytes: 0,
                data: Some(json),
            }
        }
        "apply-tweak" => {
            let id = req
                .args
                .as_ref()
                .and_then(|a| a.get("id"))
                .map(String::as_str)
                .unwrap_or("");
            let (ok, msg) = tweaks::apply_allowlisted(id);
            AgentResponse {
                ok,
                message: msg,
                status: None,
                freed_bytes: 0,
                data: None,
            }
        }
        "shutdown" => {
            state.shutdown.store(true, Ordering::SeqCst);
            overlay::request_close(state);
            AgentResponse::ok("encerrando")
        }
        _ => AgentResponse::err("Comando desconhecido."),
    }
}

fn collect_status(state: &Arc<AppState>) -> AgentStatusPayload {
    let pid = std::process::id();
    let (mut ws_mb, mut priv_mb) = (0u64, 0u64);
    let (mut total_mb, mut avail_mb) = (0u64, 0u64);
    unsafe {
        let mut pmc = PROCESS_MEMORY_COUNTERS {
            cb: std::mem::size_of::<PROCESS_MEMORY_COUNTERS>() as u32,
            ..Default::default()
        };
        if GetProcessMemoryInfo(GetCurrentProcess(), &mut pmc, pmc.cb).is_ok() {
            ws_mb = (pmc.WorkingSetSize as u64) >> 20;
            priv_mb = (pmc.PagefileUsage as u64) >> 20;
        }
        let mut ms = MEMORYSTATUSEX {
            dwLength: std::mem::size_of::<MEMORYSTATUSEX>() as u32,
            ..Default::default()
        };
        if GlobalMemoryStatusEx(&mut ms).is_ok() {
            total_mb = ms.ullTotalPhys >> 20;
            avail_mb = ms.ullAvailPhys >> 20;
        }
    }
    AgentStatusPayload {
        pid,
        working_set_mb: ws_mb,
        private_mb: priv_mb,
        uptime_seconds: state.started_at.elapsed().as_secs(),
        total_ram_mb: total_mb,
        avail_ram_mb: avail_mb,
        version: env!("CARGO_PKG_VERSION"),
        elevated: is_elevated(),
        capabilities: CAPABILITIES.to_vec(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reject_oversized_request_without_parsing() {
        let state = AppState::new();
        let huge = vec![b'a'; MAX_MESSAGE_BYTES + 1];
        let err = parse_and_dispatch(&huge, &state).unwrap_err();
        assert!(err.contains("16 KB"));
    }

    #[test]
    fn reject_unknown_command_and_disallowed_tweak() {
        let state = AppState::new();
        let unknown = parse_and_dispatch(br#"{"command":"exec-shell"}"#, &state).unwrap();
        assert!(!unknown.ok);

        let bad_tweak =
            parse_and_dispatch(br#"{"command":"apply-tweak","args":{"id":"reg_delete_all"}}"#, &state).unwrap();
        assert!(!bad_tweak.ok);
    }

    #[test]
    fn reject_malformed_command_and_arguments() {
        let state = AppState::new();
        for bad in [
            br#"{"command":""}"#.as_slice(),
            br#"{"command":"ping;calc"}"#,
            br#"{"command":"ping\u0000"}"#,
            br#"{"command":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}"#,
            br#"{"command":"apply-tweak","args":{"i d":"flush-dns"}}"#,
            br#"{"command":"overlay-update","args":{"game":"linha\nnova"}}"#,
        ] {
            let err = parse_and_dispatch(bad, &state).unwrap_err();
            assert!(err.contains("inválido"), "{err}");
        }

        let long_value = format!(r#"{{"command":"overlay-update","args":{{"game":"{}"}}}}"#, "x".repeat(MAX_ARG_VALUE_CHARS + 1));
        assert!(parse_and_dispatch(long_value.as_bytes(), &state).is_err());

        let many: Vec<String> = (0..=MAX_ARGS).map(|i| format!(r#""k{i}":"v""#)).collect();
        let too_many = format!(r#"{{"command":"overlay-update","args":{{{}}}}}"#, many.join(","));
        assert_eq!(parse_and_dispatch(too_many.as_bytes(), &state).unwrap_err(), "Argumentos demais.");

        // O que o app manda de verdade continua passando: nome de jogo com acento e espaço, temperatura vazia.
        let real = r#"{"command":"overlay-update","args":{"fps":"144","gpuTemp":"","game":"Counter-Strike 2: Ação"}}"#;
        assert!(parse_and_dispatch(real.as_bytes(), &state).unwrap().ok);
    }

    #[test]
    fn sddl_never_grants_everyone() {
        let sddl = build_sddl_for_current_user(Some("S-1-5-21-1000"));
        assert!(!sddl.contains("WD"));
        assert!(sddl.contains("SY") && sddl.contains("BA") && sddl.contains("S-1-5-21-1000"));
    }

    #[test]
    fn sddl_never_grants_iu_or_ga_to_user() {
        let none_sddl = build_sddl_for_current_user(None);
        assert!(!none_sddl.contains("IU"));
        assert!(!none_sddl.contains("WD"));
        assert_eq!(none_sddl, "D:P(A;;GA;;;SY)(A;;GA;;;BA)");

        let bad_sddl = build_sddl_for_current_user(Some("S-1-5-21)(A;;GA;;;WD"));
        assert_eq!(bad_sddl, "D:P(A;;GA;;;SY)(A;;GA;;;BA)");

        let user_sddl = build_sddl_for_current_user(Some("S-1-5-21-1000"));
        assert!(user_sddl.contains("(A;;0x0012019b;;;S-1-5-21-1000)"));
        assert!(!user_sddl.contains("(A;;GA;;;S-1-5-21-1000)"));
    }

    #[test]
    fn only_the_app_next_to_the_agent_is_an_accepted_client() {
        use std::path::Path;
        let agent = Path::new(r"C:\Program Files\tHg Optimization\ThgAgent.exe");
        assert!(is_expected_client(Path::new(r"C:\Program Files\tHg Optimization\tHgOptimization.exe"), agent));
        assert!(is_expected_client(Path::new(r"c:\program files\thg optimization\THGOPTIMIZATION.EXE"), agent));
        assert!(!is_expected_client(Path::new(r"C:\Users\x\AppData\Local\Temp\tHgOptimization.exe"), agent));
        assert!(!is_expected_client(Path::new(r"C:\Program Files\tHg Optimization\powershell.exe"), agent));
    }

    #[test]
    fn ping_and_status_succeed() {
        let state = AppState::new();
        let ping = parse_and_dispatch(br#"{"command":"ping"}"#, &state).unwrap();
        assert!(ping.ok);
        assert_eq!(ping.message, "pong");

        let status = parse_and_dispatch(br#"{"command":"status"}"#, &state).unwrap();
        assert!(status.ok);
        assert_eq!(status.status.unwrap().version, env!("CARGO_PKG_VERSION"));
    }

    #[test]
    fn status_advertises_capabilities_additively() {
        let state = AppState::new();
        let status = parse_and_dispatch(br#"{"command":"status"}"#, &state).unwrap();
        let payload = status.status.unwrap();
        assert!(payload.capabilities.contains(&"overlay-hotkey-owner"));
        assert_eq!(payload.capabilities, CAPABILITIES.to_vec());
        let json = serde_json::to_string(&payload).unwrap();
        assert!(json.contains("\"capabilities\":["));
        assert!(json.contains("\"version\":"));
        assert!(json.contains("\"elevated\":"));
    }

    #[test]
    fn overlay_hotkey_owner_command_transfers_ownership_to_ui_and_back() {
        let state = AppState::new();
        // Agente da tarefa agendada no logon, sem UI: registra o Ctrl+Shift+O.
        assert!(!state.ui_owns_overlay_hotkey.load(Ordering::SeqCst));

        // A UI abre e assume: o agente para de registrar.
        let claimed = parse_and_dispatch(
            br#"{"command":"overlay-hotkey-owner","args":{"owner":"ui"}}"#,
            &state,
        )
        .unwrap();
        assert!(claimed.ok);
        assert!(state.ui_owns_overlay_hotkey.load(Ordering::SeqCst));

        // A UI fecha e devolve: o atalho volta a ser do agente.
        let released = parse_and_dispatch(
            br#"{"command":"overlay-hotkey-owner","args":{"owner":"agent"}}"#,
            &state,
        )
        .unwrap();
        assert!(released.ok);
        assert!(!state.ui_owns_overlay_hotkey.load(Ordering::SeqCst));
    }

    #[test]
    fn overlay_hotkey_owner_rejects_invalid_owner() {
        let state = AppState::new();
        for bad in [
            br#"{"command":"overlay-hotkey-owner"}"#.as_slice(),
            br#"{"command":"overlay-hotkey-owner","args":{"owner":"outro"}}"#,
            br#"{"command":"overlay-hotkey-owner","args":{}}"#,
        ] {
            let resp = parse_and_dispatch(bad, &state).unwrap();
            assert!(!resp.ok, "dono inválido deve ser recusado: {resp:?}");
        }
    }

    #[test]
    fn overlay_hotkey_status_reports_owner_and_registration() {
        let state = AppState::new();
        let closed = parse_and_dispatch(br#"{"command":"overlay-hotkey-status"}"#, &state).unwrap();
        assert!(closed.ok);
        assert!(closed.message.contains("owner=agent"));
        assert!(closed.message.contains("registered=false"));

        parse_and_dispatch(
            br#"{"command":"overlay-hotkey-owner","args":{"owner":"ui"}}"#,
            &state,
        )
        .unwrap();
        let owned = parse_and_dispatch(br#"{"command":"overlay-hotkey-status"}"#, &state).unwrap();
        assert!(owned.message.contains("owner=ui"));
    }

    fn create_single_test_pipe(pipe_name: &str) -> HANDLE {
        let full_pipe = format!(r"\\.\pipe\{pipe_name}");
        let pipe_wide: Vec<u16> = full_pipe.encode_utf16().chain(std::iter::once(0)).collect();
        unsafe {
            CreateNamedPipeW(
                PCWSTR(pipe_wide.as_ptr()),
                PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE | FILE_FLAG_OVERLAPPED,
                PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
                1,
                MAX_MESSAGE_BYTES as u32,
                MAX_MESSAGE_BYTES as u32,
                PIPE_IO_TIMEOUT_MS,
                None,
            )
        }
    }

    fn connect_test_pipe_client(pipe_name: &str, timeout: Duration) -> std::fs::File {
        let full_pipe = format!(r"\\.\pipe\{pipe_name}");
        let deadline = Instant::now() + timeout;
        loop {
            match std::fs::OpenOptions::new().read(true).write(true).open(&full_pipe) {
                Ok(f) => return f,
                Err(err) => {
                    assert!(
                        Instant::now() < deadline,
                        "Falha ao conectar no pipe de teste {full_pipe}: {err}"
                    );
                    std::thread::sleep(Duration::from_millis(50));
                }
            }
        }
    }

    #[test]
    fn non_reading_client_does_not_block_pipe_beyond_timeout() {
        use std::io::{BufRead, BufReader, Write};

        let pipe_name = format!("thg-test-ipc-drain-{}", std::process::id());
        let pipe = create_single_test_pipe(&pipe_name);
        assert!(!pipe.is_invalid());

        let state = AppState::new();
        let server_state = Arc::clone(&state);
        let raw = pipe.0 as usize;
        let server = std::thread::spawn(move || {
            serve_instance(HANDLE(raw as *mut c_void), &server_state, false);
        });

        let mut client1 = connect_test_pipe_client(&pipe_name, Duration::from_secs(2));
        client1.write_all(br#"{"command":"ping"}"#).unwrap();
        client1.write_all(b"\n").unwrap();
        client1.flush().unwrap();

        let start = Instant::now();
        let mut client2 = connect_test_pipe_client(&pipe_name, Duration::from_secs(6));
        assert!(
            start.elapsed() < Duration::from_secs(5),
            "Servidor ficou preso além do prazo: {:?}",
            start.elapsed()
        );

        client2.write_all(br#"{"command":"shutdown"}"#).unwrap();
        client2.write_all(b"\n").unwrap();
        client2.flush().unwrap();

        let mut line = String::new();
        let mut reader = BufReader::new(&mut client2);
        reader.read_line(&mut line).unwrap();
        assert!(line.contains("encerrando"), "Resposta inesperada: {line}");
        drop(reader);
        drop(client2);
        drop(client1);

        server.join().unwrap();
        unsafe {
            let _ = CloseHandle(pipe);
        }
    }

    #[test]
    fn rejected_client_that_never_reads_does_not_hold_instance() {
        use std::io::{BufRead, BufReader};

        let pipe_name = format!("thg-test-ipc-reject-{}", std::process::id());
        let pipe = create_single_test_pipe(&pipe_name);
        assert!(!pipe.is_invalid());

        let state = AppState::new();
        let server_state = Arc::clone(&state);
        let raw = pipe.0 as usize;
        let server = std::thread::spawn(move || {
            serve_instance(HANDLE(raw as *mut c_void), &server_state, true);
        });

        let client1 = connect_test_pipe_client(&pipe_name, Duration::from_secs(2));

        let start = Instant::now();
        let mut client2 = connect_test_pipe_client(&pipe_name, Duration::from_secs(3));
        assert!(
            start.elapsed() < Duration::from_secs(2),
            "Cliente recusado segurou a instância por {:?}",
            start.elapsed()
        );

        let mut line = String::new();
        let mut reader = BufReader::new(&mut client2);
        reader.read_line(&mut line).unwrap();
        assert!(line.contains("não autorizado"), "Resposta inesperada: {line}");

        state.shutdown.store(true, Ordering::SeqCst);
        drop(reader);
        drop(client2);
        drop(client1);

        server.join().unwrap();
        unsafe {
            let _ = CloseHandle(pipe);
        }
    }
}
