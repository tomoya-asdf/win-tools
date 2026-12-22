use super::*;
use std::collections::{HashMap, HashSet};
use std::sync::{atomic::{AtomicBool, AtomicU32, Ordering}, mpsc, LazyLock, Mutex, OnceLock};
use std::time::Instant;
use windows_sys::Win32::{
    Foundation::{CloseHandle, HANDLE, HWND, LPARAM, LRESULT, POINT, WPARAM},
    System::{LibraryLoader::GetModuleHandleW, Threading::{OpenProcess, WaitForSingleObject}},
    UI::{
        HiDpi::{SetProcessDpiAwarenessContext, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2},
        Input::KeyboardAndMouse::GetAsyncKeyState,
        WindowsAndMessaging::*,
    },
};

struct Shared {
    windows: Mutex<HashMap<usize, Window>>,
    events: mpsc::Sender<Event>,
    can_restore: AtomicBool,
}

static SHARED: OnceLock<Shared> = OnceLock::new();
static MOUSE_BUTTON: AtomicU32 = AtomicU32::new(0);
static KEYS: LazyLock<Mutex<HashSet<u32>>> = LazyLock::new(|| Mutex::new(HashSet::new()));

#[derive(Clone, Copy)]
enum Action {
    CycleFocus(i32),
    CycleMonitor(i32),
    Restore,
    Topmost,
    Layout(i32),
    ResetLayout,
    MaximizeAxis(bool),
}

enum Event {
    Start(Window, (i32, i32), bool),
    End((i32, i32)),
    Close(String),
    Key(Action),
}

fn key_down(key: i32) -> bool {
    unsafe { GetAsyncKeyState(key) < 0 }
}

// The hook never calls the WM or waits on a network request. It only consumes
// gestures when the cached WM state identifies a managed, visible window.
unsafe extern "system" fn mouse_hook(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if code >= 0 {
        let hook = &*(lparam as *const MSLLHOOKSTRUCT);
        let message = wparam as u32;
        if hook.flags & 1 == 0 {
            let button = match message {
                WM_LBUTTONDOWN | WM_LBUTTONUP => 1,
                WM_RBUTTONDOWN | WM_RBUTTONUP => 2,
                WM_MBUTTONDOWN | WM_MBUTTONUP => 3,
                _ => 0,
            };
            if button != 0 && matches!(message, WM_LBUTTONUP | WM_RBUTTONUP | WM_MBUTTONUP)
                && MOUSE_BUTTON.compare_exchange(button, 0, Ordering::SeqCst, Ordering::Relaxed).is_ok()
            {
                if let Some(shared) = SHARED.get() {
                    let _ = shared.events.send(Event::End((hook.pt.x, hook.pt.y)));
                }
                return 1;
            }
            if matches!(message, WM_LBUTTONDOWN | WM_RBUTTONDOWN | WM_MBUTTONDOWN)
                && key_down(0x12) && !key_down(0x11) && !key_down(0x10)
                && MOUSE_BUTTON.load(Ordering::Relaxed) == 0
            {
                let hwnd = GetAncestor(WindowFromPoint(hook.pt), GA_ROOT) as usize;
                if let Some(shared) = SHARED.get() {
                    if let Ok(windows) = shared.windows.try_lock() {
                        if let Some(window) = windows.get(&hwnd).filter(|w| w.draggable()) {
                            let event = if button == 3 { Event::Close(window.id.clone()) }
                                else { Event::Start(window.clone(), (hook.pt.x, hook.pt.y), button == 2) };
                            if shared.events.send(event).is_ok() {
                                MOUSE_BUTTON.store(button, Ordering::SeqCst);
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

unsafe extern "system" fn keyboard_hook(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if code >= 0 {
        let hook = &*(lparam as *const KBDLLHOOKSTRUCT);
        if hook.flags & 0x10 == 0 {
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
                        (false, true, false, false, 0x20) => Some(Action::Layout(1)),
                        (true, false, true, false, 0x20) => Some(Action::Layout(-1)),
                        (true, true, true, false, 0x52) => Some(Action::ResetLayout),
                        (true, true, false, false, 0x4d) => Some(Action::MaximizeAxis(true)),
                        (true, false, true, false, 0x4d) => Some(Action::MaximizeAxis(false)),
                        _ => None,
                    };
                    if let (Some(action), Some(shared)) = (action, SHARED.get()) {
                        if let Ok(windows) = shared.windows.try_lock() {
                            // Keep ordinary application input when GlazeWM is paused or an ignored window is active.
                            if (windows.contains_key(&(GetForegroundWindow() as usize)) ||
                                matches!(action, Action::Restore) && shared.can_restore.load(Ordering::Relaxed))
                                && shared.events.send(Event::Key(action)).is_ok()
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

struct Drag {
    window: Window,
    start: (i32, i32),
    resize: bool,
    last: Option<Bounds>,
}

impl Drag {
    fn update(&mut self, glaze: &mut Glaze, cursor: (i32, i32)) -> Result<()> {
        if self.last.is_none() && (cursor.0 - self.start.0).abs() < 4 && (cursor.1 - self.start.1).abs() < 4 {
            return Ok(());
        }
        let bounds = dragged_bounds(&self.window, self.start, cursor, self.resize);
        if self.last == Some(bounds) { return Ok(()); }
        let id = &self.window.id;
        if self.resize {
            glaze.command(id, &format!("size --width {}px --height {}px", bounds.width, bounds.height))?;
            if self.window.state == "floating" {
                glaze.command(id, &format!("position --x-pos {} --y-pos {}", bounds.x, bounds.y))?;
            }
        } else if self.last.is_none() && self.window.state == "tiling" {
            glaze.command(id, &format!("set-floating --centered=false --x-pos {} --y-pos {} --width {}px --height {}px",
                bounds.x, bounds.y, bounds.width, bounds.height))?;
        } else {
            glaze.command(id, &format!("position --x-pos {} --y-pos {}", bounds.x, bounds.y))?;
        }
        self.last = Some(bounds);
        Ok(())
    }

    fn finish(&mut self, glaze: &mut Glaze, cursor: (i32, i32)) -> Result<()> {
        self.update(glaze, cursor)?;
        // When the floating window crosses a monitor, move its membership
        // to the displayed workspace on that monitor as well as its pixels.
        let Some(bounds) = self.last.filter(|_| !self.resize) else { return Ok(()) };
        let monitors = glaze.request("query monitors")?;
        let center = (bounds.x + bounds.width / 2, bounds.y + bounds.height / 2);
        let Some(items) = monitors["monitors"].as_array() else { return Ok(()) };
        let target = items.iter().find(|item| {
            let (Some(x), Some(y), Some(w), Some(h)) =
                (item["x"].as_i64(), item["y"].as_i64(), item["width"].as_i64(), item["height"].as_i64())
                else { return false };
            (x..x + w).contains(&i64::from(center.0)) && (y..y + h).contains(&i64::from(center.1))
        });
        if let Some(monitor) = target {
            let workspaces = glaze.request("query workspaces")?;
            if let Some((current, _)) = workspace_with_window(&workspaces, &self.window.id) {
                if current["parentId"] != monitor["id"] {
                    if let Some(workspace) = monitor["children"].as_array().and_then(|children| children.iter().find(|child| child["isDisplayed"] == true)) {
                        if let Some(name) = workspace["name"].as_str().filter(|name| name.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'-' || b == b'_')) {
                            glaze.command(&self.window.id, &format!("move --workspace {name}"))?;
                            glaze.command(&self.window.id, &format!("position --x-pos {} --y-pos {}", bounds.x, bounds.y))?;
                        }
                    }
                }
            }
        }
        Ok(())
    }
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
struct Layout {
    mode: i32,
    floating: Vec<String>,
}

// GlazeWM inverts a workspace's tiling direction when a direct tiling
// child moves perpendicular to it, wrapping the other children in a split.
// This gives us the master/stack shape without changing workspaces or
// manually moving managed windows through Win32.
fn master_layout(glaze: &mut Glaze, workspace_id: &str, mode: i32) -> Result<()> {
    let (direction, root, perpendicular) = match mode {
        1 => ("left", "horizontal", "vertical"),
        2 => ("right", "horizontal", "vertical"),
        3 => ("down", "vertical", "horizontal"),
        _ => ("up", "vertical", "horizontal"),
    };
    let mut master_id: Option<String> = None;
    for pass in 0..2 {
        let workspaces = glaze.request("query workspaces")?;
        let Some(workspace) = workspaces["workspaces"].as_array()
            .and_then(|items| items.iter().find(|item| item["id"] == workspace_id)) else { return Ok(()) };
        let Some(children) = workspace["children"].as_array() else { return Ok(()) };
        let tiles: Vec<_> = children.iter().filter(|child|
            child["type"] == "split" || child["state"]["type"] == "tiling").collect();
        let Some(master) = tiles.iter().find(|child| child["state"]["type"] == "tiling"
            && master_id.as_ref().is_none_or(|id| child["id"].as_str() == Some(id.as_str())))
            .and_then(|child| child["id"].as_str()) else {
            return glaze.command(workspace_id, &format!("set-tiling-direction {root}"));
        };
        master_id = Some(master.to_owned());
        if tiles.len() < 2 {
            return glaze.command(workspace_id, &format!("set-tiling-direction {root}"));
        }
        // If the prior stack was flattened by the axis change, repeat once
        // to wrap the now-flat siblings in a perpendicular split.
        if pass == 1 && tiles.len() <= 2 { break; }
        glaze.command(workspace_id, &format!("set-tiling-direction {perpendicular}"))?;
        glaze.command(master, &format!("move --direction {direction}"))?;
    }
    Ok(())
}

#[derive(Default)]
struct State {
    drag: Option<Drag>,
    layouts: HashMap<String, Layout>,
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
            self.drag = None;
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
                let top = focused["state"]["shownOnTop"].as_bool().unwrap_or(false);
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
            Action::CycleFocus(_) | Action::Layout(_) | Action::ResetLayout => {
                let workspaces = glaze.request("query workspaces")?;
                let Some((workspace, windows)) = workspace_with_window(&workspaces, id) else { return Ok(()) };
                let Some(workspace_id) = workspace["id"].as_str() else { return Ok(()) };
                if let Action::CycleFocus(delta) = action {
                    let active: Vec<_> = windows.iter().filter(|w| w["state"]["type"] != "minimized").collect();
                    if let Some(index) = active.iter().position(|w| w["id"].as_str() == Some(id.as_str())) {
                        let next = (index as i32 + delta).rem_euclid(active.len() as i32) as usize;
                        if let Some(target) = active[next]["id"].as_str() {
                            glaze.command(id, &format!("focus --container-id {target}"))?;
                        }
                    }
                } else {
                    let layout = self.layouts.entry(workspace_id.into()).or_insert_with(|| Layout {
                        mode: if workspace["tilingDirection"] == "vertical" { 4 } else { 1 },
                        floating: vec![]
                    });
                    let next = match action {
                        Action::Layout(delta) => (layout.mode + delta).rem_euclid(5),
                        _ => 1,
                    };
                    if next == 0 {
                        for item in windows {
                            if let Some(w) = Window::read(item).filter(|w| w.state == "tiling") {
                                glaze.command(&w.id, &format!("set-floating --centered=false --x-pos {} --y-pos {} --width {}px --height {}px",
                                    w.x, w.y, w.width, w.height))?;
                                layout.floating.push(w.id);
                            }
                        }
                    } else {
                        for target in layout.floating.drain(..) {
                            if windows.iter().any(|w| w["id"] == target) {
                                glaze.command(&target, "set-tiling")?;
                            }
                        }
                        if matches!(action, Action::ResetLayout) {
                            for item in windows.iter().filter(|w| w["state"]["type"] == "floating") {
                                if let Some(target) = item["id"].as_str() { glaze.command(target, "set-tiling")?; }
                            }
                        }
                        master_layout(glaze, workspace_id, next)?;
                    }
                    layout.mode = next;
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

fn connected(glaze: &mut Glaze, rx: &mpsc::Receiver<Event>, shared: &Shared) -> Result<()> {
    let mut state = State::default();
    let mut next_refresh = Instant::now();
    loop {
        let timeout = if state.drag.is_some() { Duration::from_millis(16) } else { Duration::from_millis(150) };
        match rx.recv_timeout(timeout) {
            Ok(Event::Start(window, start, resize)) => {
                glaze.command(&window.id, &format!("focus --container-id {}", window.id))?;
                state.drag = Some(Drag { window, start, resize, last: None });
            }
            Ok(Event::End(cursor)) => {
                if let Some(mut drag) = state.drag.take() { drag.finish(glaze, cursor)?; }
                next_refresh = Instant::now();
            }
            Ok(Event::Close(id)) => glaze.command(&id, "close")?,
            Ok(Event::Key(action)) => state.key(glaze, action)?,
            Err(mpsc::RecvTimeoutError::Timeout) => {
                if let Some(drag) = state.drag.as_mut() {
                    let mut point = POINT { x: 0, y: 0 };
                    if unsafe { GetCursorPos(&mut point) } != 0 { drag.update(glaze, (point.x, point.y))?; }
                }
            }
            Err(mpsc::RecvTimeoutError::Disconnected) => return Ok(()),
        }
        if Instant::now() >= next_refresh && state.drag.is_none() {
            state.refresh(glaze, shared)?;
            next_refresh = Instant::now() + Duration::from_millis(350);
        }
    }
}

pub fn run() {
    // The parent is the resident Win Tools process. A waitable handle prevents
    // orphaned hooks after a launcher crash or update.
    let parent: Option<u32> = std::env::args().skip_while(|arg| arg != "--parent").nth(1).and_then(|s| s.parse().ok());
    let Some(parent) = parent else { return };
    let parent_handle = unsafe { OpenProcess(0x00100000, 0, parent) };
    if parent_handle.is_null() { return; }
    let (tx, rx) = mpsc::channel();
    if SHARED.set(Shared { windows: Mutex::new(HashMap::new()), events: tx, can_restore: AtomicBool::new(false) }).is_err() { return; }
    unsafe {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        let module = GetModuleHandleW(std::ptr::null());
        let mouse = SetWindowsHookExW(WH_MOUSE_LL, Some(mouse_hook), module, 0);
        let keyboard = SetWindowsHookExW(WH_KEYBOARD_LL, Some(keyboard_hook), module, 0);
        if mouse.is_null() || keyboard.is_null() {
            if !mouse.is_null() { UnhookWindowsHookEx(mouse); }
            if !keyboard.is_null() { UnhookWindowsHookEx(keyboard); }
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
                    let _ = connected(&mut glaze, &rx, shared);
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
        UnhookWindowsHookEx(mouse);
        UnhookWindowsHookEx(keyboard);
    }
}
