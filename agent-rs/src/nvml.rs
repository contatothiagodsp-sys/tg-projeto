use serde::Serialize;
use std::ffi::{c_char, c_void, CStr, CString};
use windows::core::{s, w};
use windows::Win32::Foundation::{FreeLibrary, HMODULE};
use windows::Win32::System::LibraryLoader::{
    GetProcAddress, LoadLibraryExW, LOAD_LIBRARY_SEARCH_SYSTEM32,
};

const NVML_SUCCESS: i32 = 0;
const NVML_ERROR_NOT_FOUND: i32 = 6;
const NVML_ERROR_GPU_IS_LOST: i32 = 15;
const NVML_ERROR_RESET_REQUIRED: i32 = 16;
const NVML_DEVICE_UUID_BUFFER_SIZE: usize = 96;

#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct NvmlGpuSample {
    pub temp_c: Option<u32>,
    pub gpu_util_pct: Option<u32>,
    pub mem_util_pct: Option<u32>,
    pub graphics_clock_mhz: Option<u32>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NvmlSampleError {
    Transient,
    DeviceLost,
}

pub trait NvmlSession {
    fn device_identities(&self) -> Vec<String>;
    fn sample(&self, device_id: &str) -> Result<NvmlGpuSample, NvmlSampleError>;
}

pub trait NvmlProvider {
    type Session: NvmlSession;
    fn open(&mut self) -> Option<Self::Session>;
}

#[repr(C)]
struct NvmlUtil {
    gpu: u32,
    memory: u32,
}

type FnInit = unsafe extern "C" fn() -> i32;
type FnShutdown = unsafe extern "C" fn() -> i32;
type FnGetCount = unsafe extern "C" fn(*mut u32) -> i32;
type FnGetHandle = unsafe extern "C" fn(u32, *mut *mut c_void) -> i32;
type FnGetHandleByUuid = unsafe extern "C" fn(*const c_char, *mut *mut c_void) -> i32;
type FnGetUuid = unsafe extern "C" fn(*mut c_void, *mut c_char, u32) -> i32;
type FnGetTemp = unsafe extern "C" fn(*mut c_void, u32, *mut u32) -> i32;
type FnGetUtil = unsafe extern "C" fn(*mut c_void, *mut NvmlUtil) -> i32;
type FnGetClock = unsafe extern "C" fn(*mut c_void, u32, *mut u32) -> i32;

unsafe fn proc_fn(h: HMODULE, name: *const c_char) -> Option<*const ()> {
    let p = GetProcAddress(h, windows::core::PCSTR(name as *const u8))?;
    Some(p as *const ())
}

fn is_device_lost_code(code: i32) -> bool {
    matches!(
        code,
        NVML_ERROR_GPU_IS_LOST | NVML_ERROR_RESET_REQUIRED | NVML_ERROR_NOT_FOUND
    )
}

pub(crate) fn classify_nvml_error(code: i32) -> NvmlSampleError {
    if is_device_lost_code(code) {
        NvmlSampleError::DeviceLost
    } else {
        NvmlSampleError::Transient
    }
}

pub struct SystemNvml;

impl NvmlProvider for SystemNvml {
    type Session = SystemNvmlSession;

    fn open(&mut self) -> Option<Self::Session> {
        unsafe { SystemNvmlSession::open() }
    }
}

pub struct SystemNvmlSession {
    lib: HMODULE,
    shutdown: FnShutdown,
    get_count: FnGetCount,
    get_handle_by_index: FnGetHandle,
    get_handle_by_uuid: FnGetHandleByUuid,
    get_uuid: FnGetUuid,
    get_temp: Option<FnGetTemp>,
    get_util: Option<FnGetUtil>,
    get_clock: Option<FnGetClock>,
}

impl SystemNvmlSession {
    unsafe fn open() -> Option<Self> {
        let lib = LoadLibraryExW(w!("nvml.dll"), None, LOAD_LIBRARY_SEARCH_SYSTEM32).ok()?;
        let resolve_required = |name: *const c_char| -> Option<*const ()> {
            match proc_fn(lib, name) {
                Some(p) => Some(p),
                None => {
                    let _ = FreeLibrary(lib);
                    None
                }
            }
        };
        let Some(init_addr) = resolve_required(s!("nvmlInit_v2").as_ptr() as *const c_char) else {
            return None;
        };
        let Some(shutdown_addr) =
            resolve_required(s!("nvmlShutdown").as_ptr() as *const c_char)
        else {
            return None;
        };
        let Some(get_count_addr) =
            resolve_required(s!("nvmlDeviceGetCount_v2").as_ptr() as *const c_char)
        else {
            return None;
        };
        let Some(get_handle_by_index_addr) =
            resolve_required(s!("nvmlDeviceGetHandleByIndex_v2").as_ptr() as *const c_char)
        else {
            return None;
        };
        let Some(get_uuid_addr) =
            resolve_required(s!("nvmlDeviceGetUUID").as_ptr() as *const c_char)
        else {
            return None;
        };
        let Some(get_handle_by_uuid_addr) =
            resolve_required(s!("nvmlDeviceGetHandleByUUID").as_ptr() as *const c_char)
        else {
            return None;
        };

        let init: FnInit = std::mem::transmute(init_addr);
        if init() != 0 {
            let _ = FreeLibrary(lib);
            return None;
        }

        let get_temp = proc_fn(lib, s!("nvmlDeviceGetTemperature").as_ptr() as *const c_char)
            .map(|p| std::mem::transmute::<*const (), FnGetTemp>(p));
        let get_util =
            proc_fn(lib, s!("nvmlDeviceGetUtilizationRates").as_ptr() as *const c_char)
                .map(|p| std::mem::transmute::<*const (), FnGetUtil>(p));
        let get_clock = proc_fn(lib, s!("nvmlDeviceGetClockInfo").as_ptr() as *const c_char)
            .map(|p| std::mem::transmute::<*const (), FnGetClock>(p));

        Some(Self {
            lib,
            shutdown: std::mem::transmute::<*const (), FnShutdown>(shutdown_addr),
            get_count: std::mem::transmute::<*const (), FnGetCount>(get_count_addr),
            get_handle_by_index: std::mem::transmute::<*const (), FnGetHandle>(
                get_handle_by_index_addr,
            ),
            get_handle_by_uuid: std::mem::transmute::<*const (), FnGetHandleByUuid>(
                get_handle_by_uuid_addr,
            ),
            get_uuid: std::mem::transmute::<*const (), FnGetUuid>(get_uuid_addr),
            get_temp,
            get_util,
            get_clock,
        })
    }

    unsafe fn device_uuid(&self, dev: *mut c_void) -> Option<String> {
        let mut buf = [0; NVML_DEVICE_UUID_BUFFER_SIZE];
        let rc = (self.get_uuid)(dev, buf.as_mut_ptr(), buf.len() as u32);
        if rc != NVML_SUCCESS {
            return None;
        }
        let text = CStr::from_ptr(buf.as_ptr()).to_str().ok()?;
        let text = text.trim();
        if text.is_empty() {
            None
        } else {
            Some(text.to_string())
        }
    }
}

impl NvmlSession for SystemNvmlSession {
    fn device_identities(&self) -> Vec<String> {
        unsafe {
            let mut count = 0u32;
            if (self.get_count)(&mut count) != NVML_SUCCESS {
                return Vec::new();
            }
            let mut ids = Vec::with_capacity(count as usize);
            for index in 0..count {
                let mut dev: *mut c_void = std::ptr::null_mut();
                let rc = (self.get_handle_by_index)(index, &mut dev);
                if rc != NVML_SUCCESS || dev.is_null() {
                    continue;
                }
                if let Some(id) = self.device_uuid(dev) {
                    ids.push(id);
                }
            }
            ids
        }
    }

    fn sample(&self, device_id: &str) -> Result<NvmlGpuSample, NvmlSampleError> {
        let c_id = CString::new(device_id).map_err(|_| NvmlSampleError::Transient)?;
        unsafe {
            let mut dev: *mut c_void = std::ptr::null_mut();
            let rc = (self.get_handle_by_uuid)(c_id.as_ptr(), &mut dev);
            if rc != NVML_SUCCESS || dev.is_null() {
                return Err(classify_nvml_error(rc));
            }
            match self.device_uuid(dev) {
                Some(actual) if actual.eq_ignore_ascii_case(device_id) => {}
                _ => return Err(NvmlSampleError::DeviceLost),
            }

            let get_temp = self.get_temp.ok_or(NvmlSampleError::Transient)?;
            let mut temp = 0u32;
            let rc = get_temp(dev, 0, &mut temp);
            if rc != NVML_SUCCESS {
                return Err(classify_nvml_error(rc));
            }

            let util = self.get_util.and_then(|f| {
                let mut u = NvmlUtil { gpu: 0, memory: 0 };
                (f(dev, &mut u) == NVML_SUCCESS).then_some(u)
            });
            let clock = self.get_clock.and_then(|f| {
                let mut c = 0u32;
                (f(dev, 0, &mut c) == NVML_SUCCESS).then_some(c)
            });

            Ok(NvmlGpuSample {
                temp_c: Some(temp),
                gpu_util_pct: util.as_ref().map(|u| u.gpu),
                mem_util_pct: util.as_ref().map(|u| u.memory),
                graphics_clock_mhz: clock,
            })
        }
    }
}

impl Drop for SystemNvmlSession {
    fn drop(&mut self) {
        unsafe {
            let _ = (self.shutdown)();
            let _ = FreeLibrary(self.lib);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn classifies_device_loss_separately_from_transient_errors() {
        assert_eq!(
            classify_nvml_error(NVML_ERROR_GPU_IS_LOST),
            NvmlSampleError::DeviceLost
        );
        assert_eq!(
            classify_nvml_error(NVML_ERROR_RESET_REQUIRED),
            NvmlSampleError::DeviceLost
        );
        assert_eq!(
            classify_nvml_error(NVML_ERROR_NOT_FOUND),
            NvmlSampleError::DeviceLost
        );
        assert_eq!(classify_nvml_error(10), NvmlSampleError::Transient);
        assert_eq!(classify_nvml_error(19), NvmlSampleError::Transient);
    }
}
