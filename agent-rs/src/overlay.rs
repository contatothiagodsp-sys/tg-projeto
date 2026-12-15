use crate::nvml::NvmlSession;
use crate::{nvml, AppState};
use std::collections::HashMap;
use std::ptr::null_mut;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, OnceLock};
use std::time::{Duration, Instant};
use windows::core::{s, w, Interface};
use windows::Win32::Foundation::{COLORREF, HMODULE, HWND, LPARAM, LRESULT, WPARAM};
use windows::Win32::Graphics::Direct2D::Common::{
    D2D1_ALPHA_MODE_PREMULTIPLIED, D2D1_COLOR_F, D2D1_PIXEL_FORMAT, D2D_RECT_F,
};
use windows::Win32::Graphics::Direct2D::{
    D2D1CreateFactory, ID2D1Bitmap1, ID2D1Device, ID2D1DeviceContext, ID2D1Factory1,
    ID2D1RenderTarget, D2D1_BITMAP_OPTIONS_CANNOT_DRAW, D2D1_BITMAP_OPTIONS_TARGET,
    D2D1_BITMAP_PROPERTIES1, D2D1_DEVICE_CONTEXT_OPTIONS_NONE, D2D1_FACTORY_TYPE_SINGLE_THREADED,
    D2D1_ROUNDED_RECT,
};
use windows::Win32::Graphics::Direct3D::D3D_DRIVER_TYPE_HARDWARE;
use windows::Win32::Graphics::Direct3D11::{
    D3D11CreateDevice, ID3D11Device, D3D11_CREATE_DEVICE_BGRA_SUPPORT, D3D11_SDK_VERSION,
};
use windows::Win32::Graphics::DirectComposition::{
    DCompositionCreateDevice, IDCompositionDevice, IDCompositionTarget, IDCompositionVisual,
};
use windows::Win32::Graphics::DirectWrite::{
    DWriteCreateFactory, IDWriteFactory, IDWriteTextFormat, DWRITE_FACTORY_TYPE_SHARED,
    DWRITE_FONT_STRETCH_NORMAL, DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_WEIGHT_SEMI_BOLD,
    DWRITE_MEASURING_MODE_NATURAL,
};
use windows::Win32::Graphics::Dxgi::Common::{
    DXGI_ALPHA_MODE_PREMULTIPLIED, DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_SAMPLE_DESC,
};
use windows::Win32::Graphics::Dxgi::{
    IDXGIDevice, IDXGISurface, IDXGISwapChain1, DXGI_SCALING_STRETCH, DXGI_SWAP_CHAIN_DESC1,
    DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL, DXGI_USAGE_RENDER_TARGET_OUTPUT,
};
use windows::Win32::Graphics::Gdi::{
    GetMonitorInfoW, MonitorFromWindow, HBRUSH, HMONITOR, MONITORINFO, MONITOR_DEFAULTTOPRIMARY,
};
use windows::Win32::System::Com::{CoInitializeEx, CoUninitialize, COINIT_APARTMENTTHREADED};
use windows::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress, LoadLibraryW};
use windows::Win32::UI::Input::KeyboardAndMouse::{
    RegisterHotKey, UnregisterHotKey, MOD_CONTROL, MOD_NOREPEAT, MOD_SHIFT,
};
use windows::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DestroyWindow, DispatchMessageW, GetMessageW,
    GetWindowLongPtrW, IsWindow, KillTimer, PostMessageW, PostQuitMessage, RegisterClassExW,
    SetLayeredWindowAttributes, SetTimer, SetWindowLongPtrW, SetWindowPos, ShowWindow,
    TranslateMessage, GWLP_USERDATA, LWA_ALPHA,
    HWND_TOPMOST, MSG, SWP_NOACTIVATE, SWP_NOMOVE, SWP_NOSIZE, SW_HIDE, SW_SHOWNOACTIVATE,
    WM_APP, WM_DESTROY, WM_DISPLAYCHANGE, WM_DPICHANGED, WM_HOTKEY, WM_SETTINGCHANGE, WM_TIMER,
    WNDCLASSEXW, WS_EX_LAYERED, WS_EX_NOACTIVATE,
    WS_EX_NOREDIRECTIONBITMAP, WS_EX_TOOLWINDOW, WS_EX_TOPMOST, WS_EX_TRANSPARENT, WS_POPUP,
};

const WM_APP_UPDATE: u32 = WM_APP + 1;
const WM_APP_CLOSE: u32 = WM_APP + 2;
const WM_APP_HOTKEY: u32 = WM_APP + 3;
const WM_APP_REPOSITION: u32 = WM_APP + 4;
const HOTKEY_TOGGLE_ID: i32 = 1;
const TIMER_REFRESH_ID: usize = 1;
const HUD_WIDTH: u32 = 340;
const HUD_HEIGHT: u32 = 86;
const HUD_MARGIN_LOGICAL: i32 = 20;
const DEFAULT_DPI: u32 = 96;
const POSITION_FLAGS_RAW: u32 = SWP_NOSIZE.0 | SWP_NOACTIVATE.0;

#[derive(Clone, Default)]
pub struct OverlayMetrics {
    pub visible: bool,
    pub fps: f64,
    pub low_1_fps: f64,
    pub frametime_ms: f64,
    pub gpu_temp_c: Option<f64>,
    pub cpu_temp_c: Option<f64>,
    pub game_name: String,
    pub gpu_temp_ui_c: Option<f64>,
    pub gpu_temp_ui_at: Option<Instant>,
    pub gpu_identity: Option<String>,
}

static GLOBAL_STATE: OnceLock<Arc<AppState>> = OnceLock::new();

/// Há janela e renderizador Direct2D funcionando? Sem isso o overlay-show responde erro e a UI usa o overlay dela.
static RENDERER_READY: AtomicBool = AtomicBool::new(false);

pub fn is_ready() -> bool {
    RENDERER_READY.load(Ordering::Acquire)
}

/// Valor de temperatura vindo da UI: número válido, ou vazio para limpar (a UI manda vazio quando o sensor sumiu).
fn temp_arg(args: &HashMap<String, String>, key: &str, slot: &mut Option<f64>) {
    if let Some(raw) = args.get(key) {
        *slot = raw
            .parse::<f64>()
            .ok()
            .filter(|v| v.is_finite())
            .map(|v| v.clamp(-50.0, 200.0));
    }
}

const UI_GPU_SAMPLE_MAX_AGE: Duration = Duration::from_secs(3);
const NVML_RETRY_BACKOFF: Duration = Duration::from_secs(60);
const GPU_TEMP_MIN_C: f64 = -50.0;
const GPU_TEMP_MAX_C: f64 = 200.0;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum GpuSampleOrigin {
    Ui,
    Nvml,
}

#[derive(Clone, Debug, PartialEq)]
struct GpuSample {
    temp_c: f64,
    origin: GpuSampleOrigin,
    #[allow(dead_code)]
    device_id: Option<String>,
}

#[derive(Clone, Debug, Default)]
struct UiGpuSample {
    temp_c: Option<f64>,
    at: Option<Instant>,
    device_id: Option<String>,
}

fn choose_nvml_device(identities: &[String], preferred: Option<&str>) -> Option<String> {
    if let Some(preferred) = preferred.map(str::trim).filter(|id| !id.is_empty()) {
        return identities
            .iter()
            .find(|id| id.eq_ignore_ascii_case(preferred))
            .cloned();
    }
    match identities {
        [only] => Some(only.clone()),
        _ => None,
    }
}

struct GpuSampleArbiter<P: nvml::NvmlProvider> {
    provider: P,
    session: Option<P::Session>,
    device_id: Option<String>,
    retry_after: Option<Instant>,
}

impl<P: nvml::NvmlProvider> GpuSampleArbiter<P> {
    fn new(provider: P) -> Self {
        Self {
            provider,
            session: None,
            device_id: None,
            retry_after: None,
        }
    }

    fn close_session(&mut self) {
        self.session = None;
        self.device_id = None;
    }

    fn on_tick(
        &mut self,
        now: Instant,
        visible: bool,
        ui: &UiGpuSample,
    ) -> Option<GpuSample> {
        if !visible {
            self.close_session();
            return None;
        }

        let ui_is_fresh =
            ui.at
                .is_some_and(|at| now.saturating_duration_since(at) <= UI_GPU_SAMPLE_MAX_AGE);
        if ui_is_fresh {
            self.close_session();
            return ui
                .temp_c
                .filter(|t| t.is_finite())
                .map(|temp_c| GpuSample {
                    temp_c,
                    origin: GpuSampleOrigin::Ui,
                    device_id: ui.device_id.clone(),
                });
        }

        if self.retry_after.is_some_and(|until| now < until) {
            return None;
        }

        if self.session.is_none() {
            let Some(session) = self.provider.open() else {
                self.retry_after = Some(now + NVML_RETRY_BACKOFF);
                return None;
            };
            self.session = Some(session);
            self.device_id = None;
            self.retry_after = None;
        }

        if self.device_id.is_none() {
            let identities = self
                .session
                .as_ref()
                .map(|session| session.device_identities())
                .unwrap_or_default();
            let Some(device_id) = choose_nvml_device(&identities, ui.device_id.as_deref()) else {
                self.close_session();
                self.retry_after = Some(now + NVML_RETRY_BACKOFF);
                return None;
            };
            self.device_id = Some(device_id);
        }

        let device_id = self.device_id.clone()?;
        match self.session.as_ref()?.sample(&device_id) {
            Ok(sample) => {
                let temp_c = sample
                    .temp_c
                    .map(|temp| temp as f64)
                    .filter(|temp| {
                        temp.is_finite()
                            && (GPU_TEMP_MIN_C..=GPU_TEMP_MAX_C).contains(temp)
                    })?;
                Some(GpuSample {
                    temp_c,
                    origin: GpuSampleOrigin::Nvml,
                    device_id: Some(device_id),
                })
            }
            Err(nvml::NvmlSampleError::Transient) => None,
            Err(nvml::NvmlSampleError::DeviceLost) => {
                self.close_session();
                self.retry_after = Some(now + NVML_RETRY_BACKOFF);
                None
            }
        }
    }
}

pub fn spawn(state: Arc<AppState>) {
    let _ = GLOBAL_STATE.set(Arc::clone(&state));
    std::thread::Builder::new()
        .name("thg-overlay".into())
        .spawn(move || unsafe { run_overlay_thread(state) })
        .ok();
}

pub fn set_visible(state: &Arc<AppState>, visible: bool) {
    if let Ok(mut m) = state.overlay.lock() {
        m.visible = visible;
    }
    notify_redraw(state);
}

pub fn update_metrics(state: &Arc<AppState>, args: &HashMap<String, String>) {
    if let Ok(mut m) = state.overlay.lock() {
        if let Some(v) = args
            .get("fps")
            .and_then(|s| s.parse::<f64>().ok())
            .filter(|v| v.is_finite())
        {
            m.fps = v.clamp(0.0, 10_000.0);
        }
        if let Some(v) = args
            .get("low1")
            .and_then(|s| s.parse::<f64>().ok())
            .filter(|v| v.is_finite())
        {
            m.low_1_fps = v.clamp(0.0, 10_000.0);
        }
        if let Some(v) = args
            .get("frametime")
            .and_then(|s| s.parse::<f64>().ok())
            .filter(|v| v.is_finite())
        {
            m.frametime_ms = v.clamp(0.0, 10_000.0);
        }
        let had_gpu_temp = args.contains_key("gpuTemp");
        temp_arg(args, "gpuTemp", &mut m.gpu_temp_c);
        if had_gpu_temp {
            m.gpu_temp_ui_c = m.gpu_temp_c;
            m.gpu_temp_ui_at = Some(Instant::now());
        }
        if let Some(id) = args.get("gpuId") {
            let cleaned: String = id
                .chars()
                .filter(|c| !c.is_control())
                .take(96)
                .collect();
            let cleaned = cleaned.trim();
            m.gpu_identity = if cleaned.is_empty() {
                None
            } else {
                Some(cleaned.to_string())
            };
        }
        temp_arg(args, "cpuTemp", &mut m.cpu_temp_c);
        if let Some(v) = args.get("game") {
            m.game_name = v
                .chars()
                .filter(|c| !c.is_control())
                .take(64)
                .collect();
        }
    }
    notify_redraw(state);
}

pub fn request_close(state: &Arc<AppState>) {
    let raw = state.overlay_hwnd.load(Ordering::Acquire);
    if raw != 0 {
        unsafe {
            let _ = PostMessageW(Some(HWND(raw as *mut _)), WM_APP_CLOSE, WPARAM(0), LPARAM(0));
        }
    }
}

/// Pede à thread do overlay para recalcular a posição (jogo mudou de janela, de monitor ou de área útil).
pub fn request_reposition(state: &Arc<AppState>) {
    let raw = state.overlay_hwnd.load(Ordering::Acquire);
    if raw != 0 {
        unsafe {
            let _ = PostMessageW(
                Some(HWND(raw as *mut _)),
                WM_APP_REPOSITION,
                WPARAM(0),
                LPARAM(0),
            );
        }
    }
}

/// A UI diz quem é o dono do atalho do overlay. True = a UI é a dona (o agente desregistra); false = a UI fechou
/// (o agente registra o Ctrl+Shift+O). A mudança é aplicada na thread do overlay, dona da janela e do WM_HOTKEY.
pub fn set_hotkey_owner(state: &Arc<AppState>, ui_owns: bool) {
    state.ui_owns_overlay_hotkey.store(ui_owns, Ordering::Release);
    let raw = state.overlay_hwnd.load(Ordering::Acquire);
    if raw != 0 {
        unsafe {
            let _ = PostMessageW(Some(HWND(raw as *mut _)), WM_APP_HOTKEY, WPARAM(0), LPARAM(0));
        }
    }
}

/// Decide se o agente deve registrar o atalho agora. Puro, para os testes: só a interface viva desliga o atalho do agente.
fn should_register_hotkey(state: &Arc<AppState>) -> bool {
    !state.ui_owns_overlay_hotkey.load(Ordering::Acquire)
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
struct WorkArea {
    left: i32,
    top: i32,
    right: i32,
    bottom: i32,
}

trait PlacementEnvironment {
    fn monitor_from_window(&self, hwnd: isize) -> Option<isize>;
    fn primary_monitor(&self) -> Option<isize>;
    fn work_area(&self, monitor: isize) -> Option<WorkArea>;
    fn dpi_for(&self, monitor: isize, hwnd: isize) -> u32;
}

fn scale_logical_margin(logical_px: i32, dpi: u32) -> i32 {
    let dpi = if dpi == 0 { DEFAULT_DPI } else { dpi };
    let rounding = (DEFAULT_DPI / 2) as i64;
    ((logical_px as i64 * dpi as i64 + rounding) / DEFAULT_DPI as i64) as i32
}

fn overlay_origin_for(work: WorkArea, dpi: u32) -> (i32, i32) {
    let margin = scale_logical_margin(HUD_MARGIN_LOGICAL, dpi);
    (work.left + margin, work.top + margin)
}

fn target_window(overlay_hwnd: isize, foreground_hwnd: isize) -> isize {
    if foreground_hwnd != 0 && foreground_hwnd != overlay_hwnd {
        foreground_hwnd
    } else {
        overlay_hwnd
    }
}

fn resolve_overlay_origin(
    target_hwnd: isize,
    env: &impl PlacementEnvironment,
) -> Option<(i32, i32)> {
    let monitor = env
        .monitor_from_window(target_hwnd)
        .filter(|monitor| env.work_area(*monitor).is_some())
        .or_else(|| {
            env.primary_monitor()
                .filter(|monitor| env.work_area(*monitor).is_some())
        })?;
    let work = env.work_area(monitor)?;
    let dpi = env.dpi_for(monitor, target_hwnd);
    Some(overlay_origin_for(work, dpi))
}

type GetDpiForWindowFn = unsafe extern "system" fn(HWND) -> u32;
type GetDpiForMonitorFn =
    unsafe extern "system" fn(HMONITOR, i32, *mut u32, *mut u32) -> i32;
type SetThreadDpiAwarenessContextFn = unsafe extern "system" fn(isize) -> isize;

static GET_DPI_FOR_WINDOW: OnceLock<Option<GetDpiForWindowFn>> = OnceLock::new();
static GET_DPI_FOR_MONITOR: OnceLock<Option<GetDpiForMonitorFn>> = OnceLock::new();
static SET_THREAD_DPI_AWARENESS: OnceLock<Option<SetThreadDpiAwarenessContextFn>> =
    OnceLock::new();

fn dpi_for_window(hwnd: HWND) -> u32 {
    let resolved = GET_DPI_FOR_WINDOW.get_or_init(|| unsafe {
        let user32 = GetModuleHandleW(w!("user32.dll")).ok()?;
        let addr = GetProcAddress(user32, s!("GetDpiForWindow"))?;
        Some(std::mem::transmute::<
            unsafe extern "system" fn() -> isize,
            GetDpiForWindowFn,
        >(addr))
    });
    match *resolved {
        Some(func) => unsafe { func(hwnd) },
        None => 0,
    }
}

fn dpi_for_monitor(monitor: HMONITOR) -> u32 {
    let resolved = GET_DPI_FOR_MONITOR.get_or_init(|| unsafe {
        let shcore = LoadLibraryW(w!("shcore.dll")).ok()?;
        let addr = GetProcAddress(shcore, s!("GetDpiForMonitor"))?;
        Some(std::mem::transmute::<
            unsafe extern "system" fn() -> isize,
            GetDpiForMonitorFn,
        >(addr))
    });
    match *resolved {
        Some(func) => {
            let mut dx = 0u32;
            let mut dy = 0u32;
            let hr = unsafe { func(monitor, 0, &mut dx, &mut dy) };
            if hr == 0 && dx > 0 {
                dx
            } else {
                0
            }
        }
        None => 0,
    }
}

/// O overlay precisa de coordenadas físicas por monitor para a margem lógica acompanhar a escala do monitor do jogo.
unsafe fn enable_per_monitor_dpi() {
    let resolved = SET_THREAD_DPI_AWARENESS.get_or_init(|| unsafe {
        let user32 = GetModuleHandleW(w!("user32.dll")).ok()?;
        let addr = GetProcAddress(user32, s!("SetThreadDpiAwarenessContext"))?;
        Some(std::mem::transmute::<
            unsafe extern "system" fn() -> isize,
            SetThreadDpiAwarenessContextFn,
        >(addr))
    });
    if let Some(func) = *resolved {
        let _ = unsafe { func(-4) };
    }
}

struct WindowsPlacement;

impl PlacementEnvironment for WindowsPlacement {
    fn monitor_from_window(&self, hwnd: isize) -> Option<isize> {
        let monitor = unsafe { MonitorFromWindow(HWND(hwnd as *mut _), MONITOR_DEFAULTTOPRIMARY) };
        if monitor.0.is_null() {
            None
        } else {
            Some(monitor.0 as isize)
        }
    }

    fn primary_monitor(&self) -> Option<isize> {
        let monitor = unsafe { MonitorFromWindow(HWND::default(), MONITOR_DEFAULTTOPRIMARY) };
        if monitor.0.is_null() {
            None
        } else {
            Some(monitor.0 as isize)
        }
    }

    fn work_area(&self, monitor: isize) -> Option<WorkArea> {
        let mut info = MONITORINFO {
            cbSize: std::mem::size_of::<MONITORINFO>() as u32,
            ..Default::default()
        };
        if unsafe { GetMonitorInfoW(HMONITOR(monitor as *mut _), &mut info).into() } {
            Some(WorkArea {
                left: info.rcWork.left,
                top: info.rcWork.top,
                right: info.rcWork.right,
                bottom: info.rcWork.bottom,
            })
        } else {
            None
        }
    }

    fn dpi_for(&self, monitor: isize, hwnd: isize) -> u32 {
        let dpi = dpi_for_monitor(HMONITOR(monitor as *mut _));
        if dpi > 0 {
            return dpi;
        }
        if hwnd != 0 {
            let dpi = dpi_for_window(HWND(hwnd as *mut _));
            if dpi > 0 {
                return dpi;
            }
        }
        DEFAULT_DPI
    }
}

/// Aplica a decisão de dono do atalho na janela do overlay, guardando o resultado do registro (sem engolir o erro).
unsafe fn apply_hotkey(hwnd: HWND, state: &Arc<AppState>) {
    if should_register_hotkey(state) {
        let ok = RegisterHotKey(
            Some(hwnd),
            HOTKEY_TOGGLE_ID,
            MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT,
            b'O' as u32,
        )
        .is_ok();
        state.overlay_hotkey_registered.store(ok, Ordering::Release);
    } else {
        let _ = UnregisterHotKey(Some(hwnd), HOTKEY_TOGGLE_ID);
        state.overlay_hotkey_registered.store(false, Ordering::Release);
    }
}

fn notify_redraw(state: &Arc<AppState>) {
    let raw = state.overlay_hwnd.load(Ordering::Acquire);
    if raw != 0 {
        unsafe {
            let _ = PostMessageW(Some(HWND(raw as *mut _)), WM_APP_UPDATE, WPARAM(0), LPARAM(0));
        }
    }
}

struct DCompRenderer {
    _d3d: ID3D11Device,
    swap_chain: IDXGISwapChain1,
    _d2d_device: ID2D1Device,
    d2d_ctx: ID2D1DeviceContext,
    rt: ID2D1RenderTarget,
    _target_bmp: ID2D1Bitmap1,
    _dcomp_dev: IDCompositionDevice,
    _dcomp_target: IDCompositionTarget,
    text_fmt: IDWriteTextFormat,
}

impl DCompRenderer {
    unsafe fn init(hwnd: HWND) -> windows::core::Result<Self> {
        let mut d3d = None;
        D3D11CreateDevice(
            None,
            D3D_DRIVER_TYPE_HARDWARE,
            HMODULE::default(),
            D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            None,
            D3D11_SDK_VERSION,
            Some(&mut d3d),
            None,
            None,
        )?;
        let d3d = d3d.ok_or_else(windows::core::Error::from_thread)?;
        let dxgi_dev: IDXGIDevice = d3d.cast()?;
        let adapter = dxgi_dev.GetAdapter()?;
        let dxgi_factory: windows::Win32::Graphics::Dxgi::IDXGIFactory2 = adapter.GetParent()?;

        let sc_desc = DXGI_SWAP_CHAIN_DESC1 {
            Width: HUD_WIDTH,
            Height: HUD_HEIGHT,
            Format: DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            BufferUsage: DXGI_USAGE_RENDER_TARGET_OUTPUT,
            BufferCount: 2,
            Scaling: DXGI_SCALING_STRETCH,
            SwapEffect: DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
            AlphaMode: DXGI_ALPHA_MODE_PREMULTIPLIED,
            ..Default::default()
        };
        let swap_chain = dxgi_factory.CreateSwapChainForComposition(&dxgi_dev, &sc_desc, None)?;

        let d2d_factory: ID2D1Factory1 =
            D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, None)?;
        let d2d_device = d2d_factory.CreateDevice(&dxgi_dev)?;
        let d2d_ctx = d2d_device.CreateDeviceContext(D2D1_DEVICE_CONTEXT_OPTIONS_NONE)?;

        let surface: IDXGISurface = swap_chain.GetBuffer(0)?;
        let props = D2D1_BITMAP_PROPERTIES1 {
            pixelFormat: D2D1_PIXEL_FORMAT {
                format: DXGI_FORMAT_B8G8R8A8_UNORM,
                alphaMode: D2D1_ALPHA_MODE_PREMULTIPLIED,
            },
            bitmapOptions: D2D1_BITMAP_OPTIONS_TARGET | D2D1_BITMAP_OPTIONS_CANNOT_DRAW,
            ..Default::default()
        };
        let target_bmp = d2d_ctx.CreateBitmapFromDxgiSurface(&surface, Some(&props))?;
        d2d_ctx.SetTarget(&target_bmp);
        let rt: ID2D1RenderTarget = d2d_ctx.cast()?;

        let dcomp_dev: IDCompositionDevice = DCompositionCreateDevice(&dxgi_dev)?;
        let dcomp_target = dcomp_dev.CreateTargetForHwnd(hwnd, true)?;
        let visual: IDCompositionVisual = dcomp_dev.CreateVisual()?;
        visual.SetContent(&swap_chain)?;
        dcomp_target.SetRoot(&visual)?;
        dcomp_dev.Commit()?;

        let dwrite: IDWriteFactory = DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED)?;
        let text_fmt = dwrite.CreateTextFormat(
            w!("Segoe UI"),
            None,
            DWRITE_FONT_WEIGHT_SEMI_BOLD,
            DWRITE_FONT_STYLE_NORMAL,
            DWRITE_FONT_STRETCH_NORMAL,
            13.0,
            w!("pt-BR"),
        )?;

        Ok(Self {
            _d3d: d3d,
            swap_chain,
            _d2d_device: d2d_device,
            d2d_ctx,
            rt,
            _target_bmp: target_bmp,
            _dcomp_dev: dcomp_dev,
            _dcomp_target: dcomp_target,
            text_fmt,
        })
    }

    /// Desenha e apresenta. False quando o Direct2D ou a cadeia de troca falharam (dispositivo perdido, driver reiniciado).
    unsafe fn render(&self, m: &OverlayMetrics) -> bool {
        self.d2d_ctx.BeginDraw();
        self.d2d_ctx.Clear(Some(&D2D1_COLOR_F {
            r: 0.0,
            g: 0.0,
            b: 0.0,
            a: 0.0,
        }));

        if let Ok(bg_brush) = self.rt.CreateSolidColorBrush(
            &D2D1_COLOR_F {
                r: 0.07,
                g: 0.09,
                b: 0.13,
                a: 0.86,
            },
            None,
        ) {
            let rr = D2D1_ROUNDED_RECT {
                rect: D2D_RECT_F {
                    left: 4.0,
                    top: 4.0,
                    right: (HUD_WIDTH - 4) as f32,
                    bottom: (HUD_HEIGHT - 4) as f32,
                },
                radiusX: 10.0,
                radiusY: 10.0,
            };
            self.rt.FillRoundedRectangle(&rr, &bg_brush);
        }

        if let Ok(fg_brush) = self.rt.CreateSolidColorBrush(
            &D2D1_COLOR_F {
                r: 0.94,
                g: 0.97,
                b: 1.0,
                a: 1.0,
            },
            None,
        ) {
            let cpu_s = m
                .cpu_temp_c
                .map(|t| format!(" · CPU {t:.0}°C"))
                .unwrap_or_default();
            let gpu_s = m
                .gpu_temp_c
                .map(|t| format!(" · GPU {t:.0}°C"))
                .unwrap_or_default();
            let title = if m.game_name.is_empty() {
                "tHg HUD"
            } else {
                m.game_name.as_str()
            };
            let text = format!(
                "{title}\nFPS {:.0} · 1% Low {:.0} · {:.1} ms{cpu_s}{gpu_s}",
                m.fps, m.low_1_fps, m.frametime_ms
            );
            let wide: Vec<u16> = text.encode_utf16().collect();
            let layout_rect = D2D_RECT_F {
                left: 16.0,
                top: 14.0,
                right: (HUD_WIDTH - 16) as f32,
                bottom: (HUD_HEIGHT - 12) as f32,
            };
            self.rt.DrawText(
                &wide,
                &self.text_fmt,
                &layout_rect,
                &fg_brush,
                windows::Win32::Graphics::Direct2D::D2D1_DRAW_TEXT_OPTIONS_NONE,
                DWRITE_MEASURING_MODE_NATURAL,
            );
        }

        let drawn = self.d2d_ctx.EndDraw(None, None).is_ok();
        let presented = self
            .swap_chain
            .Present(0, windows::Win32::Graphics::Dxgi::DXGI_PRESENT(0))
            .is_ok();
        drawn && presented
    }
}

struct WindowCtx {
    state: Arc<AppState>,
    renderer: Option<DCompRenderer>,
    gpu: GpuSampleArbiter<nvml::SystemNvml>,
}

/// Desenha; se o dispositivo se perdeu, recria o renderizador uma vez e tenta de novo.
unsafe fn draw(hwnd: HWND, ctx: &mut WindowCtx, m: &OverlayMetrics) {
    let ok = ctx.renderer.as_ref().map(|r| r.render(m)).unwrap_or(false);
    if !ok {
        ctx.renderer = DCompRenderer::init(hwnd).ok();
        let ready = ctx.renderer.as_ref().map(|r| r.render(m)).unwrap_or(false);
        RENDERER_READY.store(ready, Ordering::Release);
    }
}

unsafe fn run_overlay_thread(state: Arc<AppState>) {
    let _ = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
    enable_per_monitor_dpi();
    let hinst = GetModuleHandleW(None).unwrap_or_default();
    let cls_name = w!("tHgOverlayDCompClass");

    let wc = WNDCLASSEXW {
        cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32,
        lpfnWndProc: Some(wnd_proc),
        hInstance: hinst.into(),
        hbrBackground: HBRUSH(null_mut()),
        lpszClassName: cls_name,
        ..Default::default()
    };
    RegisterClassExW(&wc);

    // NOREDIRECTIONBITMAP: o conteúdo vem só da DirectComposition. LAYERED + TRANSPARENT deixam o clique passar para o jogo;
    // uma janela LAYERED só aparece depois de SetLayeredWindowAttributes (antes ela ficava invisível).
    let ex_style = WS_EX_NOREDIRECTIONBITMAP
        | WS_EX_LAYERED
        | WS_EX_TRANSPARENT
        | WS_EX_TOPMOST
        | WS_EX_TOOLWINDOW
        | WS_EX_NOACTIVATE;
    let Ok(hwnd) = CreateWindowExW(
        ex_style,
        cls_name,
        w!("tHg HUD"),
        WS_POPUP,
        24,
        24,
        HUD_WIDTH as i32,
        HUD_HEIGHT as i32,
        None,
        None,
        Some(hinst.into()),
        None,
    ) else {
        CoUninitialize();
        return;
    };

    let _ = SetLayeredWindowAttributes(hwnd, COLORREF(0), 255, LWA_ALPHA);
    position_on_active_monitor(hwnd);
    let renderer = DCompRenderer::init(hwnd).ok();
    RENDERER_READY.store(renderer.is_some(), Ordering::Release);
    let ctx = Box::into_raw(Box::new(WindowCtx {
        state: Arc::clone(&state),
        renderer,
        gpu: GpuSampleArbiter::new(nvml::SystemNvml),
    }));
    SetWindowLongPtrW(hwnd, GWLP_USERDATA, ctx as isize);
    state.overlay_hwnd.store(hwnd.0 as isize, Ordering::Release);

    apply_hotkey(hwnd, &state);
    let _ = SetTimer(Some(hwnd), TIMER_REFRESH_ID, 1000, None);

    let mut msg = MSG::default();
    while GetMessageW(&mut msg, None, 0, 0).0 > 0 {
        let _ = TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    let _ = KillTimer(Some(hwnd), TIMER_REFRESH_ID);
    let _ = UnregisterHotKey(Some(hwnd), HOTKEY_TOGGLE_ID);
    state.overlay_hwnd.store(0, Ordering::Release);
    RENDERER_READY.store(false, Ordering::Release);
    SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
    let _ = Box::from_raw(ctx);
    CoUninitialize();
}

unsafe fn position_on_active_monitor(hwnd: HWND) {
    let overlay_raw = hwnd.0 as isize;
    let foreground_raw = crate::game_watch::foreground_hwnd_raw();
    let candidate = target_window(overlay_raw, foreground_raw);
    let candidate_hwnd = HWND(candidate as *mut _);
    let target = if IsWindow(Some(candidate_hwnd)).as_bool() {
        candidate
    } else {
        overlay_raw
    };
    if let Some((x, y)) = resolve_overlay_origin(target, &WindowsPlacement) {
        let _ = SetWindowPos(
            hwnd,
            Some(HWND_TOPMOST),
            x,
            y,
            0,
            0,
            windows::Win32::UI::WindowsAndMessaging::SET_WINDOW_POS_FLAGS(POSITION_FLAGS_RAW),
        );
    }
}

unsafe extern "system" fn wnd_proc(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    match msg {
        WM_HOTKEY if wparam.0 as i32 == HOTKEY_TOGGLE_ID => {
            let ptr = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *mut WindowCtx;
            if !ptr.is_null() {
                let ctx = &*ptr;
                if let Ok(mut m) = ctx.state.overlay.lock() {
                    m.visible = !m.visible;
                }
                let _ = PostMessageW(Some(hwnd), WM_APP_UPDATE, WPARAM(0), LPARAM(0));
            }
            LRESULT(0)
        }
        WM_APP_UPDATE => {
            let ptr = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *mut WindowCtx;
            if !ptr.is_null() {
                let ctx = &mut *ptr;
                // Cópia solta antes de desenhar: draw() precisa do ctx mutável (pode recriar o renderizador).
                let snapshot = ctx.state.overlay.lock().ok().map(|g| g.clone());
                if let Some(m) = snapshot {
                    if m.visible {
                        position_on_active_monitor(hwnd);
                        let _ = SetWindowPos(
                            hwnd,
                            Some(HWND_TOPMOST),
                            0,
                            0,
                            0,
                            0,
                            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE,
                        );
                        let _ = ShowWindow(hwnd, SW_SHOWNOACTIVATE);
                        draw(hwnd, ctx, &m);
                    } else {
                        ctx.gpu.close_session();
                        let _ = ShowWindow(hwnd, SW_HIDE);
                    }
                }
            }
            LRESULT(0)
        }
        WM_TIMER if wparam.0 == TIMER_REFRESH_ID => {
            let ptr = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *mut WindowCtx;
            if !ptr.is_null() {
                let ctx = &mut *ptr;
                let snapshot = ctx.state.overlay.lock().ok().map(|g| g.clone());
                if let Some(m) = snapshot {
                    if m.visible {
                        position_on_active_monitor(hwnd);
                        let ui = UiGpuSample {
                            temp_c: m.gpu_temp_ui_c,
                            at: m.gpu_temp_ui_at,
                            device_id: m.gpu_identity.clone(),
                        };
                        if let Some(sample) = ctx.gpu.on_tick(Instant::now(), true, &ui) {
                            if sample.origin == GpuSampleOrigin::Nvml {
                                if let Ok(mut guard) = ctx.state.overlay.lock() {
                                    guard.gpu_temp_c = Some(sample.temp_c);
                                }
                                let snapshot = ctx.state.overlay.lock().ok().map(|g| g.clone());
                                if let Some(updated) = snapshot {
                                    draw(hwnd, ctx, &updated);
                                }
                            }
                        }
                    } else {
                        ctx.gpu.close_session();
                    }
                }
            }
            LRESULT(0)
        }
        WM_APP_HOTKEY => {
            let ptr = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *mut WindowCtx;
            if !ptr.is_null() {
                let ctx = &*ptr;
                apply_hotkey(hwnd, &ctx.state);
            }
            LRESULT(0)
        }
        WM_APP_REPOSITION => {
            position_on_active_monitor(hwnd);
            LRESULT(0)
        }
        WM_DISPLAYCHANGE | WM_SETTINGCHANGE => {
            position_on_active_monitor(hwnd);
            DefWindowProcW(hwnd, msg, wparam, lparam)
        }
        WM_DPICHANGED => {
            position_on_active_monitor(hwnd);
            LRESULT(0)
        }
        WM_APP_CLOSE => {
            let _ = DestroyWindow(hwnd);
            LRESULT(0)
        }
        WM_DESTROY => {
            let _ = KillTimer(Some(hwnd), TIMER_REFRESH_ID);
            let _ = UnregisterHotKey(Some(hwnd), HOTKEY_TOGGLE_ID);
            let ptr = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *mut WindowCtx;
            if !ptr.is_null() {
                let ctx = &*ptr;
                ctx.state.overlay_hwnd.store(0, Ordering::Release);
            }
            SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
            PostQuitMessage(0);
            LRESULT(0)
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn empty_temperature_clears_the_previous_value() {
        let mut slot = Some(70.0);
        let mut args = HashMap::new();
        temp_arg(&args, "gpuTemp", &mut slot);
        assert_eq!(slot, Some(70.0), "sem a chave, o valor fica");
        args.insert("gpuTemp".to_string(), String::new());
        temp_arg(&args, "gpuTemp", &mut slot);
        assert_eq!(slot, None, "vazio limpa");
        args.insert("gpuTemp".to_string(), "999".to_string());
        temp_arg(&args, "gpuTemp", &mut slot);
        assert_eq!(slot, Some(200.0));
    }

    #[test]
    fn show_is_refused_without_a_renderer() {
        assert!(!is_ready());
    }

    #[test]
    fn hotkey_belongs_to_the_agent_while_the_ui_is_closed() {
        let state = AppState::new();
        // Sem a UI (agente da tarefa agendada no logon), o agente registra o próprio Ctrl+Shift+O.
        assert!(should_register_hotkey(&state));
        assert!(
            !state.overlay_hotkey_registered.load(Ordering::Acquire),
            "sem janela, nada foi registrado ainda"
        );
    }

    #[test]
    fn hotkey_owner_transfers_to_the_ui_and_back_via_ipc_command() {
        let state = AppState::new();

        // A UI abre e vira dona: o agente desiste de registrar.
        set_hotkey_owner(&state, true);
        assert!(!should_register_hotkey(&state));

        // A UI fecha: o atalho volta a ser do agente.
        set_hotkey_owner(&state, false);
        assert!(should_register_hotkey(&state));
    }

    struct FakeMonitor {
        work: Option<WorkArea>,
        dpi: u32,
    }

    struct FakeEnvironment {
        monitors: HashMap<isize, FakeMonitor>,
        window_monitor: HashMap<isize, isize>,
        primary: isize,
    }

    impl FakeEnvironment {
        fn new(primary: isize, monitors: &[(isize, WorkArea, u32)]) -> Self {
            Self {
                monitors: monitors
                    .iter()
                    .map(|&(id, work, dpi)| (id, FakeMonitor { work: Some(work), dpi }))
                    .collect(),
                window_monitor: HashMap::new(),
                primary,
            }
        }
    }

    impl PlacementEnvironment for FakeEnvironment {
        fn monitor_from_window(&self, hwnd: isize) -> Option<isize> {
            self.window_monitor.get(&hwnd).copied()
        }

        fn primary_monitor(&self) -> Option<isize> {
            Some(self.primary)
        }

        fn work_area(&self, monitor: isize) -> Option<WorkArea> {
            self.monitors.get(&monitor).and_then(|m| m.work)
        }

        fn dpi_for(&self, monitor: isize, _hwnd: isize) -> u32 {
            self.monitors.get(&monitor).map(|m| m.dpi).unwrap_or(96)
        }
    }

    #[test]
    fn game_on_secondary_monitor_with_negative_origin_at_150_percent() {
        let primary = WorkArea {
            left: 0,
            top: 0,
            right: 1920,
            bottom: 1040,
        };
        let secondary = WorkArea {
            left: -1920,
            top: -180,
            right: 0,
            bottom: 900,
        };
        let mut env = FakeEnvironment::new(1, &[(1, primary, 96), (2, secondary, 144)]);
        env.window_monitor.insert(0x100, 1); // overlay criado no primário
        env.window_monitor.insert(0x200, 1); // jogo também no primário
        assert_eq!(resolve_overlay_origin(0x200, &env), Some((20, 20)));

        // O jogo muda para o monitor secundário: origem negativa e margem lógica de 20 vira 30 px.
        env.window_monitor.insert(0x200, 2);
        assert_eq!(
            resolve_overlay_origin(0x200, &env),
            Some((-1890, -150))
        );
    }

    #[test]
    fn disconnected_monitor_falls_back_to_primary() {
        let primary = WorkArea {
            left: 0,
            top: 0,
            right: 1920,
            bottom: 1040,
        };
        let secondary = WorkArea {
            left: 1920,
            top: 0,
            right: 3840,
            bottom: 1080,
        };
        let mut env = FakeEnvironment::new(1, &[(1, primary, 96), (2, secondary, 144)]);
        env.window_monitor.insert(0x200, 2);
        assert_eq!(resolve_overlay_origin(0x200, &env), Some((1950, 30)));

        // Monitor desconectado: sem área útil, o overlay volta para o primário.
        if let Some(monitor) = env.monitors.get_mut(&2) {
            monitor.work = None;
        }
        assert_eq!(resolve_overlay_origin(0x200, &env), Some((20, 20)));
    }

    #[test]
    fn work_area_and_dpi_change_reposition_the_overlay() {
        let work = WorkArea {
            left: 0,
            top: 0,
            right: 1920,
            bottom: 1040,
        };
        let mut env = FakeEnvironment::new(1, &[(1, work, 96)]);
        env.window_monitor.insert(0x200, 1);
        assert_eq!(resolve_overlay_origin(0x200, &env), Some((20, 20)));

        // Barra de tarefas desloca a área útil e o monitor passa a 125%.
        if let Some(monitor) = env.monitors.get_mut(&1) {
            monitor.work = Some(WorkArea {
                left: 0,
                top: 40,
                right: 1920,
                bottom: 1000,
            });
            monitor.dpi = 120;
        }
        assert_eq!(resolve_overlay_origin(0x200, &env), Some((25, 65)));
    }

    #[test]
    fn overlay_follows_foreground_window_not_its_own() {
        assert_eq!(target_window(0x100, 0x200), 0x200);
        assert_eq!(target_window(0x100, 0), 0x100);
        assert_eq!(target_window(0x100, 0x100), 0x100);
    }

    #[test]
    fn logical_margin_rounds_per_monitor_dpi() {
        assert_eq!(scale_logical_margin(20, 0), 20);
        assert_eq!(scale_logical_margin(20, 96), 20);
        assert_eq!(scale_logical_margin(20, 120), 25);
        assert_eq!(scale_logical_margin(20, 144), 30);
        assert_eq!(scale_logical_margin(20, 168), 35);
        assert_eq!(scale_logical_margin(20, 192), 40);
    }

    #[test]
    fn positioning_does_not_activate_or_show_the_window() {
        assert_ne!(POSITION_FLAGS_RAW & SWP_NOACTIVATE.0, 0);
        assert_ne!(POSITION_FLAGS_RAW & SWP_NOSIZE.0, 0);
        assert_eq!(POSITION_FLAGS_RAW & SWP_NOMOVE.0, 0);
        assert_eq!(
            POSITION_FLAGS_RAW & windows::Win32::UI::WindowsAndMessaging::SWP_SHOWWINDOW.0,
            0
        );
    }

    #[test]
    fn overlay_update_marks_ui_gpu_sample_and_identity() {
        let state = AppState::new();
        let mut args = HashMap::new();
        args.insert("gpuTemp".to_string(), "68.5".to_string());
        args.insert("gpuId".to_string(), "GPU-1".to_string());
        update_metrics(&state, &args);
        let m = state.overlay.lock().unwrap().clone();
        assert_eq!(m.gpu_temp_c, Some(68.5));
        assert_eq!(m.gpu_temp_ui_c, Some(68.5));
        assert!(m.gpu_temp_ui_at.is_some());
        assert_eq!(m.gpu_identity.as_deref(), Some("GPU-1"));

        let mut empty = HashMap::new();
        empty.insert("gpuTemp".to_string(), String::new());
        update_metrics(&state, &empty);
        let m = state.overlay.lock().unwrap().clone();
        assert_eq!(m.gpu_temp_c, None);
        assert_eq!(m.gpu_temp_ui_c, None);
        assert!(m.gpu_temp_ui_at.is_some(), "vazio da UI continua sendo amostra recente");
        assert_eq!(m.gpu_identity.as_deref(), Some("GPU-1"), "identidade fica sem novo gpuId");
    }

    use std::cell::RefCell;
    use std::rc::Rc;

    #[derive(Clone)]
    struct FakeDevice {
        id: String,
        temp_c: Option<u32>,
    }

    struct FakeNvmlState {
        opens: usize,
        shutdowns: usize,
        available: bool,
        devices: Vec<FakeDevice>,
        next_error: Option<nvml::NvmlSampleError>,
        sampled: Vec<String>,
    }

    impl FakeNvmlState {
        fn two_gpus() -> Self {
            Self {
                opens: 0,
                shutdowns: 0,
                available: true,
                devices: vec![
                    FakeDevice {
                        id: "GPU-0".to_string(),
                        temp_c: Some(50),
                    },
                    FakeDevice {
                        id: "GPU-1".to_string(),
                        temp_c: Some(72),
                    },
                ],
                next_error: None,
                sampled: Vec::new(),
            }
        }
    }

    struct FakeNvml {
        state: Rc<RefCell<FakeNvmlState>>,
    }

    struct FakeSession {
        state: Rc<RefCell<FakeNvmlState>>,
    }

    impl nvml::NvmlProvider for FakeNvml {
        type Session = FakeSession;

        fn open(&mut self) -> Option<Self::Session> {
            let mut state = self.state.borrow_mut();
            state.opens += 1;
            if !state.available {
                return None;
            }
            Some(FakeSession {
                state: Rc::clone(&self.state),
            })
        }
    }

    impl nvml::NvmlSession for FakeSession {
        fn device_identities(&self) -> Vec<String> {
            self.state
                .borrow()
                .devices
                .iter()
                .map(|d| d.id.clone())
                .collect()
        }

        fn sample(&self, device_id: &str) -> Result<nvml::NvmlGpuSample, nvml::NvmlSampleError> {
            let mut state = self.state.borrow_mut();
            state.sampled.push(device_id.to_string());
            if let Some(err) = state.next_error.take() {
                return Err(err);
            }
            let Some(dev) = state.devices.iter().find(|d| d.id == device_id) else {
                return Err(nvml::NvmlSampleError::DeviceLost);
            };
            Ok(nvml::NvmlGpuSample {
                temp_c: dev.temp_c,
                gpu_util_pct: None,
                mem_util_pct: None,
                graphics_clock_mhz: None,
            })
        }
    }

    impl Drop for FakeSession {
        fn drop(&mut self) {
            self.state.borrow_mut().shutdowns += 1;
        }
    }

    #[test]
    fn recent_ui_sample_wins_for_sixty_ticks_without_starting_nvml() {
        let shared = Rc::new(RefCell::new(FakeNvmlState::two_gpus()));
        let mut gpu = GpuSampleArbiter::new(FakeNvml {
            state: Rc::clone(&shared),
        });
        let base = Instant::now();
        for tick in 0..60u64 {
            let now = base + Duration::from_secs(tick);
            let ui = UiGpuSample {
                temp_c: Some(61.5),
                at: Some(now),
                device_id: Some("GPU-1".to_string()),
            };
            let sample = gpu.on_tick(now, true, &ui).expect("amostra da UI");
            assert_eq!(sample.origin, GpuSampleOrigin::Ui);
            assert_eq!(sample.temp_c, 61.5);
            assert_eq!(sample.device_id.as_deref(), Some("GPU-1"));
        }
        let state = shared.borrow();
        assert_eq!(state.opens, 0, "NVML não é iniciado com amostra recente da UI");
        assert!(state.sampled.is_empty());
    }

    #[test]
    fn nvml_fallback_reuses_one_session_and_the_same_gpu_across_sixty_ticks() {
        let shared = Rc::new(RefCell::new(FakeNvmlState::two_gpus()));
        let mut gpu = GpuSampleArbiter::new(FakeNvml {
            state: Rc::clone(&shared),
        });
        let base = Instant::now();
        let ui = UiGpuSample {
            temp_c: Some(65.0),
            at: Some(base),
            device_id: Some("GPU-1".to_string()),
        };
        for tick in 0..60u64 {
            let now = base + Duration::from_secs(tick);
            if tick == 20 {
                shared.borrow_mut().next_error = Some(nvml::NvmlSampleError::Transient);
            }
            let result = gpu.on_tick(now, true, &ui);
            if tick <= 3 {
                let sample = result.expect("amostra recente da UI");
                assert_eq!(sample.origin, GpuSampleOrigin::Ui);
                assert_eq!(sample.temp_c, 65.0);
            } else if tick == 20 {
                assert!(result.is_none(), "falha transitória descarta a amostra");
            } else {
                let sample = result.expect("amostra NVML");
                assert_eq!(sample.origin, GpuSampleOrigin::Nvml);
                assert_eq!(sample.temp_c, 72.0, "temperatura da GPU-1, não da GPU-0");
                assert_eq!(sample.device_id.as_deref(), Some("GPU-1"));
            }
        }
        {
            let state = shared.borrow();
            assert_eq!(state.opens, 1, "uma única inicialização em 60 ticks");
            assert!(!state.sampled.is_empty());
            assert!(
                state.sampled.iter().all(|id| id == "GPU-1"),
                "nunca consulta outra GPU: {:?}",
                state.sampled
            );
        }
        drop(gpu);
        assert_eq!(shared.borrow().shutdowns, 1, "sessão RAII encerrada ao sair");
    }

    #[test]
    fn missing_nvml_is_not_retried_every_second() {
        let mut initial = FakeNvmlState::two_gpus();
        initial.available = false;
        let shared = Rc::new(RefCell::new(initial));
        let mut gpu = GpuSampleArbiter::new(FakeNvml {
            state: Rc::clone(&shared),
        });
        let base = Instant::now();
        let ui = UiGpuSample::default();
        for tick in 0..60u64 {
            assert!(gpu.on_tick(base + Duration::from_secs(tick), true, &ui).is_none());
        }
        assert_eq!(
            shared.borrow().opens,
            1,
            "PC sem NVML não tenta abrir o módulo a cada segundo"
        );
        assert!(gpu.on_tick(base + Duration::from_secs(60), true, &ui).is_none());
        assert_eq!(shared.borrow().opens, 2, "tenta de novo depois do intervalo");
    }

    #[test]
    fn ambiguous_or_unknown_identity_never_falls_back_to_gpu_zero() {
        let shared = Rc::new(RefCell::new(FakeNvmlState::two_gpus()));
        let mut gpu = GpuSampleArbiter::new(FakeNvml {
            state: Rc::clone(&shared),
        });
        let base = Instant::now();
        let no_identity = UiGpuSample {
            temp_c: Some(65.0),
            at: Some(base),
            device_id: None,
        };
        assert!(gpu.on_tick(base + Duration::from_secs(5), true, &no_identity).is_none());
        {
            let state = shared.borrow();
            assert_eq!(state.opens, 1);
            assert!(state.sampled.is_empty(), "duas GPUs sem identidade não usam a placa zero");
            assert_eq!(state.shutdowns, 1);
        }

        shared.borrow_mut().next_error = None;
        let unknown = UiGpuSample {
            temp_c: Some(65.0),
            at: Some(base),
            device_id: Some("GPU-9".to_string()),
        };
        assert!(gpu.on_tick(base + Duration::from_secs(70), true, &unknown).is_none());
        {
            let state = shared.borrow();
            assert_eq!(state.opens, 2);
            assert!(state.sampled.is_empty(), "identidade pedida não existe: descarta");
            assert_eq!(state.shutdowns, 2);
        }
    }

    #[test]
    fn device_loss_invalidates_session_and_reselects_same_identity_after_backoff() {
        let shared = Rc::new(RefCell::new(FakeNvmlState::two_gpus()));
        let mut gpu = GpuSampleArbiter::new(FakeNvml {
            state: Rc::clone(&shared),
        });
        let base = Instant::now();
        let ui = UiGpuSample {
            temp_c: Some(65.0),
            at: Some(base),
            device_id: Some("GPU-1".to_string()),
        };
        let first = gpu
            .on_tick(base + Duration::from_secs(5), true, &ui)
            .expect("primeira amostra NVML");
        assert_eq!(first.device_id.as_deref(), Some("GPU-1"));

        shared.borrow_mut().next_error = Some(nvml::NvmlSampleError::DeviceLost);
        assert!(gpu.on_tick(base + Duration::from_secs(6), true, &ui).is_none());
        {
            let state = shared.borrow();
            assert_eq!(state.opens, 1);
            assert_eq!(state.shutdowns, 1, "perda de dispositivo invalida a sessão");
        }
        assert!(
            gpu.on_tick(base + Duration::from_secs(7), true, &ui).is_none(),
            "respeita o intervalo antes de reabrir"
        );
        assert_eq!(shared.borrow().opens, 1);

        let again = gpu
            .on_tick(base + Duration::from_secs(66), true, &ui)
            .expect("reabre depois do intervalo");
        assert_eq!(again.origin, GpuSampleOrigin::Nvml);
        assert_eq!(again.device_id.as_deref(), Some("GPU-1"));
        let state = shared.borrow();
        assert_eq!(state.opens, 2);
        assert!(!state.sampled.iter().any(|id| id == "GPU-0"));
    }

    #[test]
    fn removed_gpu_identity_is_not_replaced_by_another_gpu() {
        let shared = Rc::new(RefCell::new(FakeNvmlState::two_gpus()));
        let mut gpu = GpuSampleArbiter::new(FakeNvml {
            state: Rc::clone(&shared),
        });
        let base = Instant::now();
        let ui = UiGpuSample {
            temp_c: Some(65.0),
            at: Some(base),
            device_id: Some("GPU-1".to_string()),
        };
        assert!(gpu.on_tick(base + Duration::from_secs(5), true, &ui).is_some());
        shared.borrow_mut().next_error = Some(nvml::NvmlSampleError::DeviceLost);
        assert!(gpu.on_tick(base + Duration::from_secs(6), true, &ui).is_none());
        shared.borrow_mut().devices.retain(|d| d.id != "GPU-1");
        assert!(gpu.on_tick(base + Duration::from_secs(66), true, &ui).is_none());
        let state = shared.borrow();
        assert_eq!(state.opens, 2);
        assert!(
            !state.sampled.iter().any(|id| id == "GPU-0"),
            "não troca por outra placa: {:?}",
            state.sampled
        );
    }

    #[test]
    fn hiding_or_fresh_ui_sample_releases_the_nvml_session() {
        let shared = Rc::new(RefCell::new(FakeNvmlState::two_gpus()));
        let mut gpu = GpuSampleArbiter::new(FakeNvml {
            state: Rc::clone(&shared),
        });
        let base = Instant::now();
        let ui = UiGpuSample {
            temp_c: Some(65.0),
            at: Some(base),
            device_id: Some("GPU-1".to_string()),
        };
        assert!(gpu.on_tick(base + Duration::from_secs(5), true, &ui).is_some());
        assert_eq!(shared.borrow().opens, 1);
        assert!(gpu.on_tick(base + Duration::from_secs(6), false, &ui).is_none());
        assert_eq!(shared.borrow().shutdowns, 1, "ocultar encerra a sessão");

        assert!(gpu.on_tick(base + Duration::from_secs(7), true, &ui).is_some());
        assert_eq!(shared.borrow().opens, 2);
        let fresh = UiGpuSample {
            temp_c: Some(70.0),
            at: Some(base + Duration::from_secs(8)),
            device_id: Some("GPU-1".to_string()),
        };
        let sample = gpu
            .on_tick(base + Duration::from_secs(8), true, &fresh)
            .expect("UI volta a ser preferida");
        assert_eq!(sample.origin, GpuSampleOrigin::Ui);
        assert_eq!(shared.borrow().shutdowns, 2, "amostra fresca da UI encerra a sessão NVML");
    }
}
