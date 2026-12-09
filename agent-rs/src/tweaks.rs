use std::ffi::c_void;
use std::os::windows::process::CommandExt;
use std::path::PathBuf;
use std::process::Command;
use windows::core::{s, w};
use windows::Win32::Foundation::{CloseHandle, GetLastError, ERROR_NOT_ALL_ASSIGNED, LUID};
use windows::Win32::Security::{
    AdjustTokenPrivileges, LookupPrivilegeValueW, SE_PRIVILEGE_ENABLED, TOKEN_ADJUST_PRIVILEGES,
    TOKEN_PRIVILEGES, TOKEN_QUERY,
};
use windows::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress};
use windows::Win32::System::SystemInformation::{
    GetSystemDirectoryW, GlobalMemoryStatusEx, MEMORYSTATUSEX,
};
use windows::Win32::System::Threading::{GetCurrentProcess, OpenProcessToken};

#[derive(Copy, Clone, Debug, PartialEq, Eq)]
pub enum AllowlistedTweak {
    StandbyPurge,
    FlushDns,
}

impl AllowlistedTweak {
    pub fn parse(id: &str) -> Option<Self> {
        match id {
            "standby_purge" => Some(Self::StandbyPurge),
            "flush_dns" => Some(Self::FlushDns),
            _ => None,
        }
    }
}

pub fn apply_allowlisted(id: &str) -> (bool, String) {
    match AllowlistedTweak::parse(id) {
        Some(AllowlistedTweak::StandbyPurge) => {
            let (ok, freed, msg) = purge_standby_ram();
            (ok, format!("{msg} ({} MB liberados)", freed >> 20))
        }
        Some(AllowlistedTweak::FlushDns) => {
            run_system_tool("ipconfig.exe", &["/flushdns"], "Cache DNS limpo.")
        }
        None => (false, format!("Ajuste '{id}' não está na allowlist segura.")),
    }
}

fn system32_dir() -> PathBuf {
    let mut buf = [0u16; 260];
    let len = unsafe { GetSystemDirectoryW(Some(&mut buf)) };
    if len > 0 && (len as usize) < buf.len() {
        PathBuf::from(String::from_utf16_lossy(&buf[..len as usize]))
    } else {
        PathBuf::from(r"C:\Windows\System32")
    }
}

fn run_system_tool(exe: &str, args: &[&str], ok_msg: &str) -> (bool, String) {
    const CREATE_NO_WINDOW: u32 = 0x0800_0000;
    let full = system32_dir().join(exe);
    match Command::new(&full)
        .args(args)
        .creation_flags(CREATE_NO_WINDOW)
        .output()
    {
        Ok(out) if out.status.success() => (true, ok_msg.to_string()),
        Ok(out) => (
            false,
            format!("{exe} retornou código {}.", out.status.code().unwrap_or(-1)),
        ),
        Err(e) => (false, format!("Falha ao executar {exe}: {e}")),
    }
}

fn set_profile_privilege(enable: bool) -> bool {
    unsafe {
        let mut token = windows::Win32::Foundation::HANDLE::default();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, &mut token).is_err() {
            return false;
        }
        let mut luid = LUID::default();
        let ok = if LookupPrivilegeValueW(None, w!("SeProfileSingleProcessPrivilege"), &mut luid).is_ok() {
            let mut tp = TOKEN_PRIVILEGES {
                PrivilegeCount: 1,
                ..Default::default()
            };
            tp.Privileges[0].Luid = luid;
            tp.Privileges[0].Attributes = if enable {
                SE_PRIVILEGE_ENABLED
            } else {
                Default::default()
            };
            AdjustTokenPrivileges(token, false, Some(&tp), 0, None, None).is_ok()
                && GetLastError() != ERROR_NOT_ALL_ASSIGNED
        } else {
            false
        };
        let _ = CloseHandle(token);
        ok
    }
}

fn avail_ram_bytes() -> u64 {
    unsafe {
        let mut ms = MEMORYSTATUSEX {
            dwLength: std::mem::size_of::<MEMORYSTATUSEX>() as u32,
            ..Default::default()
        };
        if GlobalMemoryStatusEx(&mut ms).is_ok() {
            ms.ullAvailPhys
        } else {
            0
        }
    }
}

pub fn purge_standby_ram() -> (bool, u64, String) {
    const SYSTEM_MEMORY_LIST_INFORMATION: i32 = 80;
    const MEMORY_PURGE_STANDBY_LIST: u32 = 4;

    let priv_enabled = set_profile_privilege(true);
    let before = avail_ram_bytes();
    let status = unsafe {
        let Ok(ntdll) = GetModuleHandleW(w!("ntdll.dll")) else {
            if priv_enabled {
                let _ = set_profile_privilege(false);
            }
            return (false, 0, "ntdll.dll indisponível.".to_string());
        };
        match GetProcAddress(ntdll, s!("NtSetSystemInformation")) {
            Some(proc_addr) => {
                type FnNtSetSys = unsafe extern "system" fn(i32, *const c_void, u32) -> i32;
                let func: FnNtSetSys = std::mem::transmute(proc_addr);
                let cmd = MEMORY_PURGE_STANDBY_LIST;
                func(
                    SYSTEM_MEMORY_LIST_INFORMATION,
                    &cmd as *const u32 as *const c_void,
                    std::mem::size_of::<u32>() as u32,
                )
            }
            None => -1,
        }
    };
    if priv_enabled {
        let _ = set_profile_privilege(false);
    }
    let after = avail_ram_bytes();
    let freed = after.saturating_sub(before);
    if status == 0 {
        (true, freed, "Lista de espera da RAM limpa.".to_string())
    } else {
        (
            false,
            0,
            format!("Sem privilégio para limpar standby list (NTSTATUS 0x{status:08X})."),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn allowlist_blocks_arbitrary_ids() {
        assert_eq!(AllowlistedTweak::parse("standby_purge"), Some(AllowlistedTweak::StandbyPurge));
        // Removidos na 3.1: o timer não valia para o jogo e os planos de energia não voltavam ao plano de antes.
        assert_eq!(AllowlistedTweak::parse("timer_half_ms"), None);
        assert_eq!(AllowlistedTweak::parse("power_balanced"), None);
        assert_eq!(AllowlistedTweak::parse("flush_dns"), Some(AllowlistedTweak::FlushDns));
        assert_eq!(AllowlistedTweak::parse("cmd_exec"), None);
        assert_eq!(AllowlistedTweak::parse("flush_dns && calc"), None);
        let (ok, _) = apply_allowlisted("arbitrary_script");
        assert!(!ok);
    }
}
