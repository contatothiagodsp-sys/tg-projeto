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
    TimerHalfMs,
    TimerRestore,
    PowerHighPerf,
    PowerBalanced,
    FlushDns,
}

impl AllowlistedTweak {
    pub fn parse(id: &str) -> Option<Self> {
        match id {
            "standby_purge" => Some(Self::StandbyPurge),
            "timer_half_ms" => Some(Self::TimerHalfMs),
            "timer_restore" => Some(Self::TimerRestore),
            "power_high_perf" => Some(Self::PowerHighPerf),
            "power_balanced" => Some(Self::PowerBalanced),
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
        Some(AllowlistedTweak::TimerHalfMs) => set_timer_resolution(5_000, true),
        Some(AllowlistedTweak::TimerRestore) => set_timer_resolution(0, false),
        Some(AllowlistedTweak::PowerHighPerf) => run_system_tool(
            "powercfg.exe",
            &["/setactive", "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"],
            "Plano Alto Desempenho ativado.",
        ),
        Some(AllowlistedTweak::PowerBalanced) => run_system_tool(
            "powercfg.exe",
            &["/setactive", "381b4222-f694-41f0-9685-ff5bb260df2e"],
            "Plano Equilibrado restaurado.",
        ),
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

fn set_timer_resolution(hundred_ns: u32, set: bool) -> (bool, String) {
    unsafe {
        let Ok(ntdll) = GetModuleHandleW(w!("ntdll.dll")) else {
            return (false, "ntdll.dll indisponível.".to_string());
        };
        let ok = match GetProcAddress(ntdll, s!("NtSetTimerResolution")) {
            Some(proc_addr) => {
                type FnNtSetTimer = unsafe extern "system" fn(u32, u8, *mut u32) -> i32;
                let func: FnNtSetTimer = std::mem::transmute(proc_addr);
                let mut current = 0u32;
                func(hundred_ns, u8::from(set), &mut current) == 0
            }
            None => false,
        };
        if ok {
            (
                true,
                if set {
                    "Timer em 0,5 ms ativo.".to_string()
                } else {
                    "Timer padrão restaurado.".to_string()
                },
            )
        } else {
            (false, "Falha ao ajustar resolução do timer.".to_string())
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn allowlist_blocks_arbitrary_ids() {
        assert_eq!(AllowlistedTweak::parse("standby_purge"), Some(AllowlistedTweak::StandbyPurge));
        assert_eq!(AllowlistedTweak::parse("timer_half_ms"), Some(AllowlistedTweak::TimerHalfMs));
        assert_eq!(AllowlistedTweak::parse("timer_restore"), Some(AllowlistedTweak::TimerRestore));
        assert_eq!(AllowlistedTweak::parse("power_high_perf"), Some(AllowlistedTweak::PowerHighPerf));
        assert_eq!(AllowlistedTweak::parse("power_balanced"), Some(AllowlistedTweak::PowerBalanced));
        assert_eq!(AllowlistedTweak::parse("flush_dns"), Some(AllowlistedTweak::FlushDns));
        assert_eq!(AllowlistedTweak::parse("cmd_exec"), None);
        assert_eq!(AllowlistedTweak::parse("flush_dns && calc"), None);
        let (ok, _) = apply_allowlisted("arbitrary_script");
        assert!(!ok);
    }
}
