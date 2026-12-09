use serde::Serialize;
use std::ffi::{c_char, c_void};
use windows::core::{s, w};
use windows::Win32::Foundation::{FreeLibrary, HANDLE};
use windows::Win32::System::LibraryLoader::{
    GetProcAddress, LoadLibraryExW, LOAD_LIBRARY_SEARCH_SYSTEM32,
};

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct NvmlGpuSample {
    pub temp_c: Option<u32>,
    pub gpu_util_pct: Option<u32>,
    pub mem_util_pct: Option<u32>,
    pub graphics_clock_mhz: Option<u32>,
}

#[repr(C)]
struct NvmlUtil {
    gpu: u32,
    memory: u32,
}

type FnInit = unsafe extern "C" fn() -> i32;
type FnShutdown = unsafe extern "C" fn() -> i32;
type FnGetHandle = unsafe extern "C" fn(u32, *mut *mut c_void) -> i32;
type FnGetTemp = unsafe extern "C" fn(*mut c_void, u32, *mut u32) -> i32;
type FnGetUtil = unsafe extern "C" fn(*mut c_void, *mut NvmlUtil) -> i32;
type FnGetClock = unsafe extern "C" fn(*mut c_void, u32, *mut u32) -> i32;

unsafe fn proc_fn(h: windows::Win32::Foundation::HMODULE, name: *const c_char) -> Option<*const ()> {
    let p = GetProcAddress(h, windows::core::PCSTR(name as *const u8))?;
    Some(p as *const ())
}

pub fn sample_gpu() -> Option<NvmlGpuSample> {
    unsafe {
        let lib = LoadLibraryExW(w!("nvml.dll"), HANDLE::default(), LOAD_LIBRARY_SEARCH_SYSTEM32).ok()?;
        let res = (|| {
            let init: FnInit = std::mem::transmute(proc_fn(lib, s!("nvmlInit_v2").as_ptr() as *const c_char)?);
            let shutdown: FnShutdown = std::mem::transmute(proc_fn(lib, s!("nvmlShutdown").as_ptr() as *const c_char)?);
            let get_handle: FnGetHandle = std::mem::transmute(proc_fn(lib, s!("nvmlDeviceGetHandleByIndex_v2").as_ptr() as *const c_char)?);
            if init() != 0 {
                return None;
            }
            let mut dev: *mut c_void = std::ptr::null_mut();
            let got = get_handle(0, &mut dev) == 0 && !dev.is_null();
            let sample = if got {
                let temp_c = proc_fn(lib, s!("nvmlDeviceGetTemperature").as_ptr() as *const c_char).and_then(|f| {
                    let g: FnGetTemp = std::mem::transmute(f);
                    let mut v = 0u32;
                    (g(dev, 0, &mut v) == 0).then_some(v)
                });
                let util = proc_fn(lib, s!("nvmlDeviceGetUtilizationRates").as_ptr() as *const c_char).and_then(|f| {
                    let g: FnGetUtil = std::mem::transmute(f);
                    let mut u = NvmlUtil { gpu: 0, memory: 0 };
                    (g(dev, &mut u) == 0).then_some(u)
                });
                let clock = proc_fn(lib, s!("nvmlDeviceGetClockInfo").as_ptr() as *const c_char).and_then(|f| {
                    let g: FnGetClock = std::mem::transmute(f);
                    let mut c = 0u32;
                    (g(dev, 0, &mut c) == 0).then_some(c)
                });
                Some(NvmlGpuSample {
                    temp_c,
                    gpu_util_pct: util.as_ref().map(|u| u.gpu),
                    mem_util_pct: util.as_ref().map(|u| u.memory),
                    graphics_clock_mhz: clock,
                })
            } else {
                None
            };
            let _ = shutdown();
            sample
        })();
        let _ = FreeLibrary(lib);
        res
    }
}
