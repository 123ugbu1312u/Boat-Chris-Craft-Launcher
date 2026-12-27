//! Launcher lifecycle adaptation. All lobby/media/file implementations remain original.
use tauri::Manager;

pub fn enabled() -> bool {
    std::env::var_os("BCCL_MCTIER_EMBEDDED").is_some()
}

#[derive(Clone, serde::Serialize, serde::Deserialize)]
pub struct HostAppearance {
    theme: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    language: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    accent: Option<String>,
    background: String,
    top: String,
    bottom: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    glass: Option<HostGlass>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    wallpaper: Option<HostWallpaper>,
}

#[derive(Clone, serde::Serialize, serde::Deserialize)]
struct HostWallpaper {
    #[serde(skip_deserializing)]
    detached: bool,
    path: String,
    video: bool,
    opacity: f64,
    blur: f64,
    fit: String,
    left: f64,
    top: f64,
    width: f64,
    height: f64,
    position: f64,
    timestamp: u64,
    playing: bool,
}

#[derive(Clone, serde::Serialize, serde::Deserialize)]
pub struct HostGlass {
    strength: f32,
    rim: String,
    border: bool,
    capsule: bool,
}

#[tauri::command]
pub fn bccl_host_appearance(window: tauri::WebviewWindow) -> Option<HostAppearance> {
    use std::io::Read;
    if !enabled() { return None; }
    let path = std::env::var_os("BCCL_MCTIER_APPEARANCE_FILE")?;
    let file = std::fs::File::open(path).ok()?;
    let mut bytes = Vec::new();
    file.take(4097).read_to_end(&mut bytes).ok()?;
    if bytes.len() > 4096 { return None; }
    let mut palette: HostAppearance = serde_json::from_slice(&bytes).ok()?;
    let color = |s: &str| s.len() == 7 && s.starts_with('#') && s.as_bytes()[1..].iter().all(u8::is_ascii_hexdigit);
    if !matches!(palette.theme.as_str(), "light" | "dark")
        || palette.accent.as_deref().is_some_and(|value| !color(value))
        || !color(&palette.background) || !color(&palette.top) || !color(&palette.bottom)
        || palette.glass.as_ref().is_some_and(|glass| !color(&glass.rim) || !(0.0..=1.0).contains(&glass.strength)) { return None; }
    palette.wallpaper = palette.wallpaper.filter(|wall| {
        if window.label() != "main" { return false; }
        let Ok(path) = std::fs::canonicalize(&wall.path) else { return false };
        let allowed = ["BCCL_WALLPAPERS", "BCCL_VIDEO_CACHE"].iter()
            .filter_map(std::env::var_os)
            .filter_map(|dir| std::fs::canonicalize(dir).ok())
            .any(|dir| path.starts_with(dir));
        let ext = path.extension().and_then(|s| s.to_str()).unwrap_or("").to_ascii_lowercase();
        if !allowed || !matches!(ext.as_str(), "png" | "jpg" | "jpeg" | "webp" | "gif" | "bmp" | "mp4" | "webm" | "mov" | "m4v") {
            return false;
        }
        let scope = window.asset_protocol_scope();
        scope.is_allowed(&path) || scope.allow_file(&path).is_ok()
    });
    #[cfg(windows)]
    if let Some(wall) = &mut palette.wallpaper {
        wall.detached = window_property(&window, "BCCL_WORKSPACE_DETACHED", None) == 1;
    }
    Some(palette)
}

pub fn apply_background(window: &tauri::WebviewWindow) {
    if !enabled() || window.label() != "main" { return; }
    if let Some(palette) = bccl_host_appearance(window.clone()) {
        let channel = |start| u8::from_str_radix(&palette.background[start..start + 2], 16).unwrap_or(0);
        let _ = window.set_background_color(Some(tauri::window::Color(channel(1), channel(3), channel(5), 255)));
    }
}

#[cfg(windows)]
fn window_property(window: &tauri::WebviewWindow, name: &str, value: Option<isize>) -> isize {
    #[link(name = "user32")]
    extern "system" {
        fn GetPropW(hwnd: isize, name: *const u16) -> isize;
        fn SetPropW(hwnd: isize, name: *const u16, data: isize) -> i32;
        fn RemovePropW(hwnd: isize, name: *const u16) -> isize;
    }
    let Ok(hwnd) = window.hwnd() else { return 0; };
    let name: Vec<u16> = name.encode_utf16().chain(Some(0)).collect();
    unsafe {
        match value {
            Some(0) => { RemovePropW(hwnd.0 as isize, name.as_ptr()); 0 }
            Some(value) => if SetPropW(hwnd.0 as isize, name.as_ptr(), value) != 0 { value } else { 0 },
            None => GetPropW(hwnd.0 as isize, name.as_ptr()),
        }
    }
}

#[tauri::command]
pub fn bccl_detached_window(window: tauri::WebviewWindow, detached: Option<bool>) -> Result<bool, String> {
    #[cfg(windows)]
    if enabled() && window.label() == "main" {
        if let Some(next) = detached {
            if window_property(&window, "BCCL_WORKSPACE_DETACH_REQUEST", Some(if next { 1 } else { 2 })) == 0 {
                return Err("无法通知 BCCL 切换联机窗口。".into());
            }
        }
        return Ok(window_property(&window, "BCCL_WORKSPACE_DETACHED", None) == 1);
    }
    Ok(false)
}

#[tauri::command]
pub fn bccl_screen_sharing(window: tauri::WebviewWindow, sharing: bool) {
    #[cfg(windows)]
    if enabled() && window.label() == "main" {
        window_property(&window, "BCCL_WORKSPACE_SHARING", Some(if sharing { 1 } else { 0 }));
    }
}

pub fn reset_ready(window: &tauri::WebviewWindow) {
    #[cfg(windows)]
    if enabled() && window.label() == "main" { window_property(window, "BCCL_WORKSPACE_READY", Some(0)); }
}

#[tauri::command]
pub fn bccl_workspace_ready(window: tauri::WebviewWindow) {
    if !enabled() || window.label() != "main" { return; }
    #[cfg(windows)]
    window_property(&window, "BCCL_WORKSPACE_READY", Some(1));
}

#[tauri::command]
pub fn bccl_workspace_active(window: tauri::WebviewWindow) -> bool {
    if !enabled() { return true; }
    #[cfg(windows)]
    { window_property(&window, "BCCL_WORKSPACE_ACTIVE", None) != 0 }
    #[cfg(not(windows))]
    { window.is_visible().unwrap_or(false) }
}

/// Lets the launcher close an unused component: 1 is idle, 2 is busy. Uncertain states count as busy.
#[cfg(windows)]
pub fn publish_activity(app: &tauri::AppHandle) {
    fn in_lobby(app: &tauri::AppHandle) -> bool {
        let Some(state) = app.try_state::<crate::AppState>() else { return true };
        // A held lock means a command such as joining a room is still running.
        let Ok(core) = state.core.try_lock() else { return true };
        let lobby = core.get_lobby_manager();
        drop(core);
        let Ok(manager) = lobby.try_lock() else { return true };
        let joined = manager.is_in_lobby();
        drop(manager);
        joined
    }
    let app = app.clone();
    tauri::async_runtime::spawn(async move {
        loop {
            let busy = in_lobby(&app) || crate::modules::screen_recording::is_recording();
            if let Some(window) = app.get_webview_window("main") {
                window_property(&window, "BCCL_WORKSPACE_ACTIVITY", Some(if busy { 2 } else { 1 }));
            }
            tokio::time::sleep(std::time::Duration::from_secs(2)).await;
        }
    });
}

#[cfg(windows)]
pub fn watch_parent(app: &tauri::AppHandle) {
    use std::ffi::c_void;
    #[link(name = "kernel32")]
    extern "system" {
        fn OpenProcess(access: u32, inherit: i32, pid: u32) -> *mut c_void;
        fn WaitForSingleObject(handle: *mut c_void, timeout: u32) -> u32;
        fn CloseHandle(handle: *mut c_void) -> i32;
    }
    let Some(pid) = std::env::var("BCCL_MCTIER_PARENT_PID").ok().and_then(|p| p.parse::<u32>().ok()) else { return };
    let parent = unsafe { OpenProcess(0x00100000, 0, pid) } as usize;
    if parent == 0 { log::warn!("BCCL parent process is unavailable"); app.exit(1); return; }
    let app = app.clone();
    std::thread::spawn(move || {
        unsafe {
            WaitForSingleObject(parent as *mut c_void, u32::MAX);
            CloseHandle(parent as *mut c_void);
        }
        tauri::async_runtime::spawn(async move {
            // Let the original recorder flush its final MediaRecorder chunk and
            // complete its normal exit command before tearing down capture.
            if crate::modules::screen_recording::finish_before_exit(&app) {
                tokio::time::sleep(std::time::Duration::from_secs(30)).await;
                crate::modules::screen_recording::close_output(); // Preserve recovery bytes if the renderer stalled.
            }
            crate::modules::native_capture::stop_all();
            crate::modules::native_microphone::stop_all();
            if let Some(state) = app.try_state::<crate::AppState>() {
                let core = std::sync::Arc::clone(&state.core);
                let _ = tokio::time::timeout(std::time::Duration::from_secs(20), async {
                    let _ = core.lock().await.shutdown().await;
                }).await;
            }
            app.exit(0);
        });
    });
}
