use serde::Serialize;
use std::ffi::c_void;
use windows::core::PCWSTR;
use windows::Win32::Foundation::CloseHandle;
use windows::Win32::Storage::FileSystem::{
    CreateFileW, FILE_SHARE_READ, FILE_SHARE_WRITE, OPEN_EXISTING,
};
use windows::Win32::System::IO::DeviceIoControl;

const IOCTL_STORAGE_QUERY_PROPERTY: u32 = 0x002D1400;

#[derive(Serialize, Debug, PartialEq)]
#[serde(rename_all = "camelCase")]
pub struct NvmeSmartInfo {
    pub drive_index: u32,
    pub critical_warning: u8,
    pub temp_c: Option<f64>,
    pub available_spare_pct: u8,
    pub percentage_used: u8,
    pub read_gb: f64,
    pub written_gb: f64,
    pub power_on_hours: u64,
    pub unsafe_shutdowns: u64,
    pub media_errors: u64,
}

fn read_u128_le(slice: &[u8]) -> u128 {
    let mut b = [0u8; 16];
    b.copy_from_slice(&slice[..16]);
    u128::from_le_bytes(b)
}

pub fn parse_nvme_health_log(drive_index: u32, log: &[u8]) -> Option<NvmeSmartInfo> {
    if log.len() < 176 {
        return None;
    }
    let critical_warning = log[0];
    let kelvin = u16::from_le_bytes([log[1], log[2]]);
    let temp_c = (200..=450)
        .contains(&kelvin)
        .then(|| ((kelvin as f64 - 273.15) * 10.0).round() / 10.0);
    let available_spare_pct = log[3];
    let percentage_used = log[5];
    const UNIT_GB: f64 = 512_000.0 / 1_000_000_000.0;
    let read_gb = (read_u128_le(&log[32..48]) as f64) * UNIT_GB;
    let written_gb = (read_u128_le(&log[48..64]) as f64) * UNIT_GB;
    let power_on_hours = read_u128_le(&log[128..144]).min(u64::MAX as u128) as u64;
    let unsafe_shutdowns = read_u128_le(&log[144..160]).min(u64::MAX as u128) as u64;
    let media_errors = read_u128_le(&log[160..176]).min(u64::MAX as u128) as u64;

    Some(NvmeSmartInfo {
        drive_index,
        critical_warning,
        temp_c,
        available_spare_pct,
        percentage_used,
        read_gb,
        written_gb,
        power_on_hours,
        unsafe_shutdowns,
        media_errors,
    })
}

pub fn read_nvme_drive(drive_index: u32) -> Option<NvmeSmartInfo> {
    let path = format!(r"\\.\PhysicalDrive{drive_index}");
    let wide: Vec<u16> = path.encode_utf16().chain(std::iter::once(0)).collect();
    unsafe {
        let h = CreateFileW(
            PCWSTR(wide.as_ptr()),
            0, // IOCTL_STORAGE_QUERY_PROPERTY requires no read/write access
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            None,
            OPEN_EXISTING,
            Default::default(),
            None,
        )
        .ok()?;

        const HEADER: usize = 48;
        const LOG_LEN: usize = 512;
        #[repr(C, align(8))]
        struct AlignedBuf([u8; HEADER + LOG_LEN]);
        let mut buf = AlignedBuf([0u8; HEADER + LOG_LEN]);
        buf.0[0..4].copy_from_slice(&49u32.to_le_bytes()); // StorageDeviceProtocolSpecificProperty
        buf.0[4..8].copy_from_slice(&0u32.to_le_bytes());  // PropertyStandardQuery
        buf.0[8..12].copy_from_slice(&3u32.to_le_bytes()); // ProtocolTypeNvme
        buf.0[12..16].copy_from_slice(&2u32.to_le_bytes()); // NVMeDataTypeLogPage
        buf.0[16..20].copy_from_slice(&2u32.to_le_bytes()); // SMART Log Page 0x02
        buf.0[20..24].copy_from_slice(&0u32.to_le_bytes());
        buf.0[24..28].copy_from_slice(&40u32.to_le_bytes()); // ProtocolDataOffset
        buf.0[28..32].copy_from_slice(&(LOG_LEN as u32).to_le_bytes());

        let mut returned = 0u32;
        let buf_len = buf.0.len() as u32;
        let ptr = buf.0.as_mut_ptr() as *mut c_void;
        let ok = DeviceIoControl(
            h,
            IOCTL_STORAGE_QUERY_PROPERTY,
            Some(ptr as *const c_void),
            buf_len,
            Some(ptr),
            buf_len,
            Some(&mut returned),
            None,
        )
        .is_ok();
        let _ = CloseHandle(h);
        if !ok || (returned as usize) < HEADER + 176 {
            return None;
        }
        let off = u32::from_le_bytes([buf.0[24], buf.0[25], buf.0[26], buf.0[27]]) as usize;
        let len = u32::from_le_bytes([buf.0[28], buf.0[29], buf.0[30], buf.0[31]]) as usize;
        let start = 8usize.saturating_add(off);
        let valid_end = (returned as usize).min(buf.0.len());
        if len < 176 || start.saturating_add(len) > valid_end {
            return None;
        }
        parse_nvme_health_log(drive_index, &buf.0[start..start + len])
    }
}

pub fn read_all_nvme_health() -> Vec<NvmeSmartInfo> {
    (0..16).filter_map(read_nvme_drive).collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parse_nvme_page_02_decodes_counters() {
        let mut page = [0u8; 512];
        page[0] = 0x01;
        page[1..3].copy_from_slice(&310u16.to_le_bytes());
        page[3] = 100;
        page[5] = 7;
        page[32..48].copy_from_slice(&1_000_000u128.to_le_bytes());
        page[48..64].copy_from_slice(&2_000_000u128.to_le_bytes());
        page[128..144].copy_from_slice(&123u128.to_le_bytes());
        page[160..176].copy_from_slice(&2u128.to_le_bytes());

        let parsed = parse_nvme_health_log(0, &page).unwrap();
        assert_eq!(parsed.critical_warning, 0x01);
        assert_eq!(parsed.temp_c, Some(36.9));
        assert_eq!(parsed.percentage_used, 7);
        assert_eq!(parsed.power_on_hours, 123);
        assert_eq!(parsed.media_errors, 2);
        assert!((parsed.written_gb - 1024.0).abs() < 0.1);
    }
}
