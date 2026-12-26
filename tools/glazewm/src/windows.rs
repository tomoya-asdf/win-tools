use super::*;
use std::sync::Arc;
use std::cell::RefCell;
use std::collections::{HashMap, HashSet};
use std::sync::{atomic::{AtomicBool, AtomicU32, Ordering}, mpsc, LazyLock, Mutex, OnceLock};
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
    MaximizeAxis(bool),
}

struct Gesture {
    target: HWND,
    focused: bool,
    cursor: HCURSOR,
    old: HCURSOR,
    timer: usize,
    motion: Arc<Motion>,
}
thread_local! {
    static GESTURE: RefCell<Option<Gesture>> = const { RefCell::new(None) };
}
static ONLINE: AtomicBool = AtomicBool::new(false);

unsafe fn end_gesture(cancel: bool) {
    if let Some(g) = GESTURE.with(|cell| cell.take()) {
        if g.timer != 0 { KillTimer(std::ptr::null_mut(), g.timer); }
        if GetCursor() == g.cursor { SetCursor(g.old); }
        if cancel {
            if let Some(shared) = SHARED.get() { let _ = shared.events.send(Event::Cancel); }
        }
    }
}
unsafe extern "system" fn check_cursor(_: HWND, _: u32, _: usize, _: u32) {
    let cancel = GESTURE.with_borrow_mut(|slot| {
        let Some(g) = slot else { return false };
        let active = GetForegroundWindow() == g.target;
        // フックで押下を消費すると GetAsyncKeyState が未押下を返すことがある。
        // ドラッグの終了は mouse_hook のボタン解放通知で判定する。
        if !ONLINE.load(Ordering::Acquire) || IsWindow(g.target) == 0 || (g.focused && !active) {
            return true;
        }
        g.focused |= active;
        if GetCursor() != g.cursor { SetCursor(g.cursor); }
        false
    });
    if cancel { end_gesture(true); }
}

unsafe fn begin_gesture(w: &Window, start: (i32,i32), resize: bool) {
    let icon = if !resize { IDC_SIZEALL } else {
        match axes(w, start) {
            (0, _) => IDC_SIZENS,
            (_, 0) => IDC_SIZEWE,
            (x, y) if x == y => IDC_SIZENWSE,
            _ => IDC_SIZENESW,
        }
    };
    let cursor = LoadCursorW(std::ptr::null_mut(), icon);
    let target = w.handle as HWND;
    let old = if cursor.is_null() { GetCursor() } else { SetCursor(cursor) };
    let timer = SetTimer(std::ptr::null_mut(), 0, 15, Some(check_cursor));
    GESTURE.with(|cell| cell.replace(Some(Gesture { target, focused: GetForegroundWindow() == target,
        cursor: if cursor.is_null() { old } else { cursor }, old, timer, motion: Arc::default() })));
}

enum Event {
    Motion(Arc<Motion>),
    Cancel,
    Start(Window, (i32, i32), bool),
    End((i32, i32)),
    Close(String),
    Key(Action),
}

fn key_down(key: i32) -> bool {
    unsafe { GetAsyncKeyState(key) < 0 }
}

fn accepts_mouse(message: u32, flags: u32) -> bool {
    // Mouse Without Borders forwards presses, movement and releases as injected input.
    // Keep Alt+middle (close) physical and never accept lower-integrity input.
    flags & LLMHF_LOWER_IL_INJECTED == 0 && (flags & LLMHF_INJECTED == 0 ||
        matches!(message, WM_LBUTTONDOWN | WM_LBUTTONUP | WM_RBUTTONDOWN | WM_RBUTTONUP | WM_MOUSEMOVE))
}

// The hook never calls the WM or waits on a network request. It only consumes
// gestures when the cached WM state identifies a managed, visible window.
unsafe extern "system" fn mouse_hook(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if code >= 0 {
        let hook = &*(lparam as *const MSLLHOOKSTRUCT);
        let message = wparam as u32;
        if accepts_mouse(message, hook.flags) {
            if message == WM_MOUSEMOVE {
                GESTURE.with_borrow(|slot| {
                    if let (Some(g), Some(shared)) = (slot, SHARED.get()) {
                        if GetCursor() != g.cursor { SetCursor(g.cursor); }
                        if g.motion.publish((hook.pt.x, hook.pt.y)) { let _ = shared.events.send(Event::Motion(g.motion.clone())); }
                    }
                });
            }
            let button = match message {
                WM_LBUTTONDOWN | WM_LBUTTONUP => 1,
                WM_RBUTTONDOWN | WM_RBUTTONUP => 2,
                WM_MBUTTONDOWN | WM_MBUTTONUP => 3,
                _ => 0,
            };
            if button != 0 && matches!(message, WM_LBUTTONUP | WM_RBUTTONUP | WM_MBUTTONUP)
                && MOUSE_BUTTON.compare_exchange(button, 0, Ordering::SeqCst, Ordering::Relaxed).is_ok()
            {
                end_gesture(false);
                if let Some(shared) = SHARED.get() {
                    let _ = shared.events.send(Event::End((hook.pt.x, hook.pt.y)));
                }
                return 1;
            }
            let pressed = matches!(message, WM_LBUTTONDOWN | WM_RBUTTONDOWN | WM_MBUTTONDOWN);
            // 入力デスクトップの切り替えなどで解放を取りこぼした場合は、同じボタンの再押下で解除する。
            if pressed && MOUSE_BUTTON.compare_exchange(button, 0, Ordering::SeqCst, Ordering::Relaxed).is_ok() {
                end_gesture(true);
            }
            if pressed && key_down(0x12) && !key_down(0x11) && !key_down(0x10)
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
                                if button != 3 { begin_gesture(window, (hook.pt.x, hook.pt.y), button == 2); }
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

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn forwarded_drag_input_does_not_enable_injected_close() {
        for message in [WM_LBUTTONDOWN, WM_RBUTTONDOWN, WM_MOUSEMOVE, WM_LBUTTONUP, WM_RBUTTONUP] {
            assert!(accepts_mouse(message, LLMHF_INJECTED));
            assert!(!accepts_mouse(message, LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED));
        }
        assert!(!accepts_mouse(WM_MBUTTONDOWN, LLMHF_INJECTED));
        assert!(accepts_mouse(WM_MBUTTONDOWN, 0));
    }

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

    #[test]
    fn consumed_button_presses_survive_cursor_timer_until_matching_release() {
        let (events, incoming) = mpsc::channel();
        assert!(SHARED.set(Shared {
            windows: Mutex::default(),
            events,
            can_restore: AtomicBool::new(false),
        }).is_ok());
        ONLINE.store(true, Ordering::Release);

        // デスクトップに入力を送らず、フックだけが押下を認識している状態を再現する。
        for (button, release, flags) in [(1, WM_LBUTTONUP, 0), (2, WM_RBUTTONUP, 0),
            (1, WM_LBUTTONUP, LLMHF_INJECTED), (2, WM_RBUTTONUP, LLMHF_INJECTED)] {
            MOUSE_BUTTON.store(button, Ordering::SeqCst);
            unsafe {
                let cursor = GetCursor();
                GESTURE.with(|cell| cell.replace(Some(Gesture {
                    target: GetDesktopWindow(),
                    focused: false,
                    cursor,
                    old: cursor,
                    timer: 0,
                    motion: Arc::default(),
                })));

                check_cursor(std::ptr::null_mut(), WM_TIMER, 0, 0);
                assert!(GESTURE.with_borrow(Option::is_some));

                let mut input: MSLLHOOKSTRUCT = std::mem::zeroed();
                input.flags = flags;
                input.pt.x = 100;
                input.pt.y = -50;
                let data = &input as *const MSLLHOOKSTRUCT as LPARAM;
                mouse_hook(0, WM_MOUSEMOVE as WPARAM, data);
                let Ok(Event::Motion(motion)) = incoming.try_recv() else {
                    panic!("ドラッグ中のマウス移動を受信できませんでした");
                };
                assert_eq!(motion.take(), (100, -50));

                input.pt.x = 120;
                let data = &input as *const MSLLHOOKSTRUCT as LPARAM;
                assert_eq!(mouse_hook(0, release as WPARAM, data), 1);
                assert!(matches!(incoming.try_recv(), Ok(Event::End((120, -50)))));
                assert!(GESTURE.with_borrow(Option::is_none));
                assert_eq!(MOUSE_BUTTON.load(Ordering::Relaxed), 0);
            }
        }
        ONLINE.store(false, Ordering::Release);
    }
}

unsafe extern "system" fn keyboard_hook(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if code >= 0 {
        let hook = &*(lparam as *const KBDLLHOOKSTRUCT);
        let cancel = hook.vkCode == 0x1b && hook.flags & LLKHF_LOWER_IL_INJECTED == 0;
        if hook.flags & LLKHF_INJECTED == 0 || cancel {
            if let Ok(mut held) = KEYS.try_lock() {
                let message = wparam as u32;
                if matches!(message, WM_KEYUP | WM_SYSKEYUP) && held.remove(&hook.vkCode) {
                    return 1;
                }
                if matches!(message, WM_KEYDOWN | WM_SYSKEYDOWN) {
                    if hook.vkCode == 0x1b && GESTURE.with_borrow(Option::is_some) {
                        end_gesture(true);
                        held.insert(hook.vkCode);
                        return 1;
                    }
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
        if self.resize && self.window.state == "floating" {
            // Keep GlazeWM authoritative. One bounds update avoids an intermediate wrong origin.
            glaze.command(id, &format!("set-floating --shown-on-top={} --centered=false --x-pos {} --y-pos {} --width {}px --height {}px",
                self.window.topmost, bounds.x, bounds.y, bounds.width, bounds.height))?;
        } else if self.resize {
            let mut cmd = String::from("size");
            let (x,y) = axes(&self.window, self.start);
            if x != 0 { cmd.push_str(&format!(" --width {}px", bounds.width)); }
            if y != 0 { cmd.push_str(&format!(" --height {}px", bounds.height)); }
            glaze.command(id, &cmd)?;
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
struct State {
    drag: Option<Drag>,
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
    if MOUSE_BUTTON.load(Ordering::Acquire) != 0 || [1, 2, 4, 5, 6].into_iter().any(key_down) {
        return None;
    }
    unsafe {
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

fn connected(glaze: &mut Glaze, rx: &mpsc::Receiver<Event>, shared: &Shared, follow: bool) -> Result<()> {
    let mut state = State::default();
    let mut next_refresh = Instant::now();
    let mut next_hover = next_refresh;
    let mut previous = cursor_position();
    loop {
        let deadline = if follow { next_refresh.min(next_hover) } else { next_refresh };
        let timeout = deadline.saturating_duration_since(Instant::now());
        match rx.recv_timeout(timeout) {
            Ok(Event::Motion(latest)) => {
                let p = latest.take();
                if let Some(drag) = state.drag.as_mut() { drag.update(glaze, p)?; }
            }
            Ok(Event::Cancel) => { state.drag = None; next_refresh = Instant::now(); }
            Ok(Event::Start(window, start, resize)) => {
                if unsafe { GetForegroundWindow() } as usize != window.handle {
                    glaze.command(&window.id, &format!("focus --container-id {}", window.id))?;
                }
                state.drag = Some(Drag { window, start, resize, last: None });
            }
            Ok(Event::End(cursor)) => {
                if let Some(mut drag) = state.drag.take() { drag.finish(glaze, cursor)?; }
                previous = cursor_position();
                next_refresh = Instant::now();
            }
            Ok(Event::Close(id)) => glaze.command(&id, "close")?,
            Ok(Event::Key(action)) => state.key(glaze, action)?,
            Err(mpsc::RecvTimeoutError::Timeout) => {}
            Err(mpsc::RecvTimeoutError::Disconnected) => return Ok(()),
        }
        if Instant::now() >= next_refresh {
            if state.drag.is_none() {
                state.refresh(glaze, shared)?;
            } else if glaze.request("query paused")?.as_bool().unwrap_or(true) {
                return Err("GlazeWM paused".into());
            }
            next_refresh = Instant::now() + Duration::from_millis(350);
        }
        // Sample on the worker, never in the low-level hook. A stationary
        // pointer must not undo keyboard focus changes or a window move.
        if follow && Instant::now() >= next_hover {
            next_hover = Instant::now() + Duration::from_millis(32);
            if let Some(point) = cursor_position() {
                let moved = previous.replace(point).is_some_and(|p| p.x != point.x || p.y != point.y);
                if moved && state.drag.is_none() {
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
                    ONLINE.store(true, Ordering::Release);
                    let _ = connected(&mut glaze, &rx, shared, follow);
                }
                ONLINE.store(false, Ordering::Release);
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
        end_gesture(false);
        UnhookWindowsHookEx(mouse);
        UnhookWindowsHookEx(keyboard);
    }
}
