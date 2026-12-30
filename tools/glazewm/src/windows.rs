use super::*;
use std::collections::{HashMap, HashSet};
use std::sync::{atomic::{AtomicBool, Ordering}, mpsc, LazyLock, Mutex, OnceLock};
use std::time::Instant;
use windows_sys::Win32::{
    Foundation::{CloseHandle, HANDLE, HWND, LPARAM, LRESULT, POINT, RECT, WPARAM},
    Graphics::Dwm::{DwmGetWindowAttribute, DWMWA_EXTENDED_FRAME_BOUNDS},
    System::{LibraryLoader::GetModuleHandleW, Threading::{OpenProcess, WaitForSingleObject}},
    UI::{
        HiDpi::{SetProcessDpiAwarenessContext, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2},
        Input::KeyboardAndMouse::GetAsyncKeyState,
        WindowsAndMessaging::*,
    },
};

struct Shared {
    parent: u32,
    windows: Mutex<HashMap<usize, Window>>,
    events: mpsc::Sender<Action>,
    can_restore: AtomicBool,
}

static SHARED: OnceLock<Shared> = OnceLock::new();
static KEYS: LazyLock<Mutex<HashSet<u32>>> = LazyLock::new(|| Mutex::new(HashSet::new()));

#[derive(Clone, Copy)]
enum Action {
    CycleFocus(i32),
    CycleMonitor(i32),
    Restore,
    Topmost,
    MaximizeAxis(bool),
}

fn key_down(key: i32) -> bool {
    unsafe { GetAsyncKeyState(key) < 0 }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn focus_excludes_gaps_and_invisible_resize_borders() {
        let window = Window { id: String::new(), handle: 1, state: "tiling".into(), topmost: false,
            x: -800, y: -600, width: 400, height: 300 };
        let frame = RECT { left: -798, top: -599, right: -402, bottom: -302 };
        for (x, y) in [(-799, -500), (-402, -500), (-600, -600), (-600, -302), (-390, -400)] {
            assert!(!inside_window(&window, frame, POINT { x, y }));
        }
        assert!(inside_window(&window, frame, POINT { x: -798, y: -599 }));
        assert!(inside_window(&window, frame, POINT { x: -403, y: -303 }));
        let oversized = RECT { left: -810, top: -610, right: -390, bottom: -290 };
        assert!(!inside_window(&window, oversized, POINT { x: -400, y: -500 }));
        assert!(!inside_window(&window, oversized, POINT { x: -600, y: -300 }));
    }
}

unsafe extern "system" fn keyboard_hook(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if code >= 0 {
        let hook = &*(lparam as *const KBDLLHOOKSTRUCT);
        if hook.flags & LLKHF_INJECTED == 0 {
            if let Ok(mut held) = KEYS.try_lock() {
                let message = wparam as u32;
                if matches!(message, WM_KEYUP | WM_SYSKEYUP) && held.remove(&hook.vkCode) {
                    return 1;
                }
                if matches!(message, WM_KEYDOWN | WM_SYSKEYDOWN) {
                    if held.contains(&hook.vkCode) { return 1; }
                    let alt = key_down(0x12) || hook.flags & 0x20 != 0;
                    let ctrl = key_down(0x11);
                    let shift = key_down(0x10);
                    let win = key_down(0x5b) || key_down(0x5c);
                    let action = match (alt, ctrl, shift, win, hook.vkCode) {
                        (false, false, false, true, 0x4a) => Some(Action::CycleFocus(1)),
                        (false, false, false, true, 0x4b) => Some(Action::CycleFocus(-1)),
                        (true, true, false, false, 0x4a) => Some(Action::CycleMonitor(1)),
                        (true, true, false, false, 0x4b) => Some(Action::CycleMonitor(-1)),
                        (true, false, true, false, 0x4e) => Some(Action::Restore),
                        (true, false, false, false, 0x54) => Some(Action::Topmost),
                        (true, true, false, false, 0x4d) => Some(Action::MaximizeAxis(true)),
                        (true, false, true, false, 0x4d) => Some(Action::MaximizeAxis(false)),
                        _ => None,
                    };
                    if let (Some(action), Some(shared)) = (action, SHARED.get()) {
                        if let Ok(windows) = shared.windows.try_lock() {
                            // Keep ordinary application input when GlazeWM is paused or an ignored window is active.
                            if (windows.contains_key(&(GetForegroundWindow() as usize)) ||
                                matches!(action, Action::Restore) && shared.can_restore.load(Ordering::Relaxed))
                                && shared.events.send(action).is_ok()
                            {
                                held.insert(hook.vkCode);
                                return 1;
                            }
                        }
                    }
                }
            }
        }
    }
    CallNextHookEx(std::ptr::null_mut(), code, wparam, lparam)
}

fn descendants<'a>(node: &'a Value, result: &mut Vec<&'a Value>) {
    if node["type"] == "window" { result.push(node); }
    if let Some(children) = node["children"].as_array() {
        for child in children { descendants(child, result); }
    }
}

fn workspace_with_window<'a>(workspaces: &'a Value, id: &str) -> Option<(&'a Value, Vec<&'a Value>)> {
    for workspace in workspaces["workspaces"].as_array()? {
        let mut windows = Vec::new();
        descendants(workspace, &mut windows);
        if windows.iter().any(|window| window["id"] == id) { return Some((workspace, windows)); }
    }
    None
}

#[derive(Default)]
struct State {
    minimized: Vec<String>,
    previous_states: HashMap<String, String>,
    axis_restore: HashMap<String, (Window, bool)>,
}

impl State {
    fn refresh(&mut self, glaze: &mut Glaze, shared: &Shared) -> Result<()> {
        let paused = glaze.request("query paused")?.as_bool().unwrap_or(true);
        if paused {
            shared.windows.lock().unwrap().clear();
            shared.can_restore.store(false, Ordering::Relaxed);
            return Ok(());
        }
        let response = glaze.request("query windows")?;
        let mut windows = HashMap::new();
        let mut states = HashMap::new();
        if let Some(items) = response["windows"].as_array() {
            for item in items {
                if let Some(window) = Window::read(item) {
                    if window.state == "minimized" && self.previous_states.get(&window.id) != Some(&window.state) {
                        self.minimized.retain(|id| id != &window.id);
                        self.minimized.push(window.id.clone());
                    }
                    states.insert(window.id.clone(), window.state.clone());
                    if item["displayState"] == "shown" && window.state != "minimized" {
                        windows.insert(window.handle, window);
                    }
                }
            }
        }
        self.minimized.retain(|id| states.get(id).is_some_and(|s| s == "minimized"));
        shared.can_restore.store(!self.minimized.is_empty(), Ordering::Relaxed);
        self.axis_restore.retain(|id, _| states.contains_key(id));
        self.previous_states = states;
        *shared.windows.lock().unwrap() = windows;
        Ok(())
    }

    fn key(&mut self, glaze: &mut Glaze, action: Action) -> Result<()> {
        if matches!(action, Action::Restore) {
            if let Some(id) = self.minimized.pop() {
                glaze.command(&id, "toggle-minimized")?;
                glaze.command(&id, &format!("focus --container-id {id}"))?;
            }
            return Ok(());
        }
        let focused = glaze.request("query focused")?["focused"].clone();
        let Some(window) = Window::read(&focused) else { return Ok(()) };
        let id = &window.id;
        match action {
            Action::Restore => unreachable!(),
            Action::Topmost => {
                let top = window.topmost;
                glaze.command(id, &format!("set-floating --shown-on-top={} --centered=false --x-pos {} --y-pos {} --width {}px --height {}px",
                    !top, window.x, window.y, window.width, window.height))?;
            }
            Action::CycleMonitor(delta) => {
                let monitors = glaze.request("query monitors")?;
                if let Some(items) = monitors["monitors"].as_array() {
                    if let Some(index) = items.iter().position(|monitor| monitor["hasFocus"] == true) {
                        let next = (index as i32 + delta).rem_euclid(items.len() as i32) as usize;
                        if let Some(target) = items[next]["childFocusOrder"][0].as_str() {
                            glaze.command(id, &format!("focus --container-id {target}"))?;
                        }
                    }
                }
            }
            Action::MaximizeAxis(vertical) => self.maximize_axis(glaze, &window, vertical)?,
            Action::CycleFocus(delta) => {
                let workspaces = glaze.request("query workspaces")?;
                let Some((_, windows)) = workspace_with_window(&workspaces, id) else { return Ok(()) };
                let active: Vec<_> = windows.iter().filter(|w| w["state"]["type"] != "minimized").collect();
                if let Some(index) = active.iter().position(|w| w["id"].as_str() == Some(id.as_str())) {
                    let next = (index as i32 + delta).rem_euclid(active.len() as i32) as usize;
                    if let Some(target) = active[next]["id"].as_str() {
                        glaze.command(id, &format!("focus --container-id {target}"))?;
                    }
                }
            }
        }
        Ok(())
    }

    fn maximize_axis(&mut self, glaze: &mut Glaze, window: &Window, vertical: bool) -> Result<()> {
        let mut original_window = window.clone();
        let id = &window.id;
        if !window.draggable() { return Ok(()); }
        if let Some((original, previous_axis)) = self.axis_restore.remove(id) {
            if original.state == "tiling" { glaze.command(id, "set-tiling")?; }
            else {
                glaze.command(id, &format!("set-floating --centered=false --x-pos {} --y-pos {} --width {}px --height {}px",
                    original.x, original.y, original.width, original.height))?;
            }
            if previous_axis == vertical { return Ok(()); }
            original_window = original;
        }
        use windows_sys::Win32::Graphics::Gdi::{GetMonitorInfoW, MonitorFromWindow, MONITORINFO, MONITOR_DEFAULTTONEAREST};
        let mut info: MONITORINFO = unsafe { std::mem::zeroed() };
        info.cbSize = std::mem::size_of::<MONITORINFO>() as u32;
        let monitor = unsafe { MonitorFromWindow(window.handle as HWND, MONITOR_DEFAULTTONEAREST) };
        if unsafe { GetMonitorInfoW(monitor, &mut info) } == 0 { return Ok(()); }
        let area = info.rcWork;
        let (x, y, width, height) = if vertical {
            (original_window.x, area.top, original_window.width, area.bottom - area.top)
        } else {
            (area.left, original_window.y, area.right - area.left, original_window.height)
        };
        glaze.command(id, &format!("set-floating --centered=false --x-pos {x} --y-pos {y} --width {width}px --height {height}px"))?;
        self.axis_restore.insert(id.clone(), (original_window, vertical));
        Ok(())
    }
}

// WindowFromPoint can hit a transparent resize border in a gap. Require both
// the visible DWM frame and the area assigned by GlazeWM, in physical pixels.
fn inside_window(window: &Window, frame: RECT, point: POINT) -> bool {
    (frame.left..frame.right).contains(&point.x) && (frame.top..frame.bottom).contains(&point.y)
        && (window.x..window.x.saturating_add(window.width)).contains(&point.x)
        && (window.y..window.y.saturating_add(window.height)).contains(&point.y)
}

fn cursor_position() -> Option<POINT> {
    let mut p = POINT { x: 0, y: 0 };
    (unsafe { GetCursorPos(&mut p) } != 0).then_some(p)
}

fn focus_target(shared: &Shared, point: POINT) -> Option<String> {
    if key_down(0x12) || [1, 2, 4, 5, 6].into_iter().any(key_down) {
        return None;
    }
    unsafe {
        // Keep launcher search and help usable when opened away from the pointer.
        let mut pid = 0;
        GetWindowThreadProcessId(GetForegroundWindow(), &mut pid);
        if pid == shared.parent { return None; }
        let hwnd = GetAncestor(WindowFromPoint(point), GA_ROOT);
        if hwnd.is_null() || hwnd == GetForegroundWindow() || IsIconic(hwnd) != 0 { return None; }
        let mut frame: RECT = std::mem::zeroed();
        if DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS as u32,
            (&mut frame as *mut RECT).cast(), std::mem::size_of::<RECT>() as u32) != 0 {
            return None;
        }
        let windows = shared.windows.lock().unwrap();
        let window = windows.get(&(hwnd as usize))?;
        inside_window(window, frame, point).then(|| window.id.clone())
    }
}

fn connected(glaze: &mut Glaze, rx: &mpsc::Receiver<Action>, shared: &Shared, follow: bool) -> Result<()> {
    let mut state = State::default();
    let mut next_refresh = Instant::now();
    let mut next_hover = next_refresh;
    let mut previous = cursor_position();
    loop {
        let deadline = if follow { next_refresh.min(next_hover) } else { next_refresh };
        let timeout = deadline.saturating_duration_since(Instant::now());
        match rx.recv_timeout(timeout) {
            Ok(action) => state.key(glaze, action)?,
            Err(mpsc::RecvTimeoutError::Timeout) => {}
            Err(mpsc::RecvTimeoutError::Disconnected) => return Ok(()),
        }
        if Instant::now() >= next_refresh {
            state.refresh(glaze, shared)?;
            next_refresh = Instant::now() + Duration::from_millis(350);
        }
        // Sample on the worker, never in the low-level hook. A stationary
        // pointer must not undo keyboard focus changes or a window move.
        if follow && Instant::now() >= next_hover {
            next_hover = Instant::now() + Duration::from_millis(32);
            if let Some(point) = cursor_position() {
                let moved = previous.replace(point).is_some_and(|p| p.x != point.x || p.y != point.y);
                if moved {
                    if let Some(id) = focus_target(shared, point) {
                        glaze.command(&id, &format!("focus --container-id {id}"))?;
                    }
                }
            }
        }
    }
}

pub fn run() {
    // The parent is the resident Win Tools process. A waitable handle prevents
    // orphaned hooks after a launcher crash or update.
    let parent: Option<u32> = std::env::args().skip_while(|arg| arg != "--parent").nth(1).and_then(|s| s.parse().ok());
    let Some(parent) = parent else { return };
    let follow = std::env::args().any(|arg| arg == "--focus-follows-cursor");
    let parent_handle = unsafe { OpenProcess(0x00100000, 0, parent) };
    if parent_handle.is_null() { return; }
    let (tx, rx) = mpsc::channel();
    if SHARED.set(Shared { parent, windows: Mutex::new(HashMap::new()), events: tx, can_restore: AtomicBool::new(false) }).is_err() { return; }
    unsafe {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        let module = GetModuleHandleW(std::ptr::null());
        let keyboard = SetWindowsHookExW(WH_KEYBOARD_LL, Some(keyboard_hook), module, 0);
        if keyboard.is_null() {
            CloseHandle(parent_handle);
            return;
        }
        // A native process handle remains valid even after the PID is reused.
        let handle = parent_handle as usize;
        std::thread::spawn(move || {
            WaitForSingleObject(handle as HANDLE, u32::MAX);
            CloseHandle(handle as HANDLE);
            std::process::exit(0);
        });
        std::thread::spawn(move || {
            let shared = SHARED.get().unwrap();
            loop {
                if let Ok(mut glaze) = Glaze::connect() {
                    while rx.try_recv().is_ok() {}
                    let _ = connected(&mut glaze, &rx, shared, follow);
                }
                shared.windows.lock().unwrap().clear();
                shared.can_restore.store(false, Ordering::Relaxed);
                std::thread::sleep(Duration::from_millis(750));
            }
        });
        let mut message: MSG = std::mem::zeroed();
        while GetMessageW(&mut message, std::ptr::null_mut(), 0, 0) > 0 {
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
        UnhookWindowsHookEx(keyboard);
    }
}
