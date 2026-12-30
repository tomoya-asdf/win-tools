//! A separate lifetime for the bar: EOF on the resident's pipe releases
//! the taskbar override even if Win Tools is terminated unexpectedly.
use super::Result;
use std::{
    io::{self, Write},
    net::{TcpListener, TcpStream},
    sync::{mpsc, Arc, Mutex},
    thread,
    time::Duration,
};
use tungstenite::{
    accept_hdr_with_config,
    handshake::server::{Request, Response},
    protocol::WebSocketConfig,
    Message,
};
use windows_sys::Win32::UI::{
    Shell::{SHAppBarMessage, ABM_GETSTATE, ABM_SETSTATE, ABS_AUTOHIDE, APPBARDATA},
    WindowsAndMessaging::FindWindowW,
};

fn taskbar(change: Option<bool>) -> Option<bool> {
    unsafe {
        let mut data: APPBARDATA = std::mem::zeroed();
        data.cbSize = std::mem::size_of::<APPBARDATA>() as u32;
        data.hWnd = FindWindowW(windows_sys::w!("Shell_TrayWnd"), std::ptr::null());
        if data.hWnd.is_null() {
            return None;
        }
        let state = SHAppBarMessage(ABM_GETSTATE, &mut data) as u32;
        let previous = state & ABS_AUTOHIDE != 0;
        if let Some(hide) = change.filter(|&hide| hide != previous) {
            data.lParam = (if hide {
                state | ABS_AUTOHIDE
            } else {
                state & !ABS_AUTOHIDE
            }) as isize;
            SHAppBarMessage(ABM_SETSTATE, &mut data);
        }
        Some(previous)
    }
}

#[derive(Default)]
struct Override {
    original: Option<bool>,
    applied: Option<bool>,
}

impl Override {
    fn update(&mut self, desired: Option<bool>, mut set: impl FnMut(Option<bool>) -> Option<bool>) {
        if self.applied == desired {
            return;
        }
        if let Some(old) = set(desired.or(self.original)) {
            self.original = desired.map(|_| self.original.unwrap_or(old));
            self.applied = desired;
        }
    }
}

enum Event {
    Connected,
    Disconnected,
    Output(String),
    Input(String),
    Exit,
}

type Snapshot = Arc<Mutex<Arc<String>>>;

fn allowed(req: &Request, path: &str) -> bool {
    req.uri().path() == path
        && req
            .headers()
            .get("origin")
            .is_some_and(|v| v == "http://127.0.0.1:6124")
}

fn serve(stream: TcpStream, path: &str, latest: Snapshot, tx: &mpsc::Sender<Event>) -> Result<()> {
    stream.set_read_timeout(Some(Duration::from_secs(3)))?;
    stream.set_write_timeout(Some(Duration::from_secs(2)))?;
    stream.set_nodelay(true)?;
    let config = WebSocketConfig::default()
        .max_message_size(Some(1024))
        .max_frame_size(Some(1024));
    let mut ws = accept_hdr_with_config(
        stream,
        |req: &Request, response: Response| {
            if allowed(req, path) {
                Ok(response)
            } else {
                Err(tungstenite::http::Response::builder()
                    .status(403)
                    .body(None)
                    .unwrap())
            }
        },
        Some(config),
    )
    .map_err(|_| "widget handshake failed")?;
    if ws.read()? != Message::text("ready") {
        return Ok(());
    }
    ws.get_mut()
        .set_read_timeout(Some(Duration::from_millis(80)))?;
    tx.send(Event::Connected)?;
    struct Peer<'a>(&'a mpsc::Sender<Event>);
    impl Drop for Peer<'_> {
        fn drop(&mut self) {
            let _ = self.0.send(Event::Disconnected);
        }
    }
    let _peer = Peer(tx);
    let mut sent = Arc::new(String::new());
    loop {
        let current = latest.lock().unwrap().clone();
        if !Arc::ptr_eq(&sent, &current) {
            ws.send(Message::text(current.as_str()))?;
            sent = current;
        }
        match ws.read() {
            Ok(Message::Close(_)) => return Ok(()),
            Ok(Message::Text(s)) if !s.contains(['\r', '\n']) && s.starts_with('{') => {
                tx.send(Event::Output(s.to_string()))?
            }
            Ok(_) => (),
            Err(tungstenite::Error::Io(e))
                if matches!(
                    e.kind(),
                    io::ErrorKind::TimedOut | io::ErrorKind::WouldBlock
                ) =>
            {
                ()
            }
            Err(e) => return Err(e.into()),
        }
    }
}

pub fn run() -> Result<()> {
    let key = io::stdin().lines().next().ok_or("missing session")??;
    if key.len() != 64 || !key.bytes().all(|b| b.is_ascii_hexdigit()) {
        return Err("invalid session".into());
    }
    let listener = TcpListener::bind(("127.0.0.1", 0))?;
    let port = listener.local_addr()?.port();
    let (tx, rx) = mpsc::channel();
    let input = tx.clone();
    thread::spawn(move || {
        for line in io::stdin().lines().map_while(|line| line.ok()) {
            if input.send(Event::Input(line)).is_err() {
                return;
            }
        }
        let _ = input.send(Event::Exit);
    });
    let latest = Arc::new(Mutex::new(Arc::new("[]".to_owned())));
    let snapshot = latest.clone();
    thread::spawn(move || {
        let path = Arc::new(format!("/{key}"));
        for stream in listener.incoming().flatten() {
            if Arc::strong_count(&path) > 16 {
                continue;
            }
            let (p, latest, events) = (path.clone(), snapshot.clone(), tx.clone());
            thread::spawn(move || {
                let _ = serve(stream, &p, latest, &events);
            });
        }
    });
    let mut out = io::stdout().lock();
    writeln!(out, "{port}")?;
    out.flush()?;
    let mut peers = 0;
    let mut mode = None;
    let mut guard = Override::default();
    for event in rx {
        let line = match event {
            Event::Input(s) => {
                match s.as_str() {
                    "AutoHide" => mode = Some(true),
                    "Show" => mode = Some(false),
                    "Keep" => mode = None,
                    _ if s.starts_with('[') => *latest.lock().unwrap() = Arc::new(s),
                    _ => (),
                }
                None
            }
            Event::Connected => {
                peers += 1;
                Some(format!("active {peers}"))
            }
            Event::Disconnected => {
                peers -= 1;
                Some(format!("active {peers}"))
            }
            Event::Output(s) => Some(s),
            Event::Exit => break,
        };
        guard.update(if peers > 0 { mode } else { None }, taskbar);
        if let Some(line) = line {
            if writeln!(out, "{line}").and_then(|_| out.flush()).is_err() {
                break;
            }
        }
    }
    guard.update(None, taskbar);
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn preserves_original_across_mode_changes() {
        for original in [true, false] {
            let mut guard = Override::default();
            let mut current = original;
            for desired in [Some(true), Some(true), Some(false), None] {
                guard.update(desired, |next| {
                    Some(std::mem::replace(&mut current, next.unwrap()))
                });
                assert_eq!(current, desired.unwrap_or(original));
            }
        }
    }

    #[test]
    fn accepts_only_this_widget_session() {
        let req = |origin: &str| {
            Request::builder()
                .uri("/session")
                .header("origin", origin)
                .body(())
                .unwrap()
        };
        assert!(allowed(&req("http://127.0.0.1:6124"), "/session"));
        assert!(!allowed(&req("http://127.0.0.1:6124"), "/other"));
        assert!(!allowed(&req("https://example.org"), "/session"));
    }
}
