#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

use serde_json::Value;
use std::net::{SocketAddr, TcpStream};
use std::time::Duration;
use tungstenite::{client, Message, WebSocket};

type Result<T> = std::result::Result<T, Box<dyn std::error::Error>>;

struct Glaze(WebSocket<TcpStream>);

impl Glaze {
    fn connect() -> Result<Self> {
        let address = SocketAddr::from(([127, 0, 0, 1], 6123));
        let stream = TcpStream::connect_timeout(&address, Duration::from_millis(300))?;
        stream.set_read_timeout(Some(Duration::from_millis(500)))?;
        stream.set_write_timeout(Some(Duration::from_millis(500)))?;
        stream.set_nodelay(true)?;
        let (socket, _) = client("ws://127.0.0.1:6123", stream)?;
        Ok(Self(socket))
    }

    fn request(&mut self, command: &str) -> Result<Value> {
        self.0.send(Message::Text(command.into()))?;
        loop {
            if let Message::Text(text) = self.0.read()? {
                let response: Value = serde_json::from_str(&text)?;
                if response["clientMessage"].as_str() != Some(command) {
                    continue;
                }
                if response["success"] != true {
                    return Err(response["error"].to_string().into());
                }
                return Ok(response["data"].clone());
            }
        }
    }

    fn command(&mut self, id: &str, command: &str) -> Result<()> {
        self.request(&format!("command --id {id} {command}"))?;
        Ok(())
    }
}

#[derive(Clone, Debug)]
struct Window {
    id: String,
    handle: usize,
    state: String,
    topmost: bool,
    x: i32,
    y: i32,
    width: i32,
    height: i32,
}

impl Window {
    fn read(value: &Value) -> Option<Self> {
        let id = value["id"].as_str()?;
        if id.len() != 36 || !id.bytes().all(|b| b.is_ascii_hexdigit() || b == b'-') {
            return None;
        }
        Some(Self {
            id: id.into(),
            handle: value["handle"].as_u64()? as usize,
            topmost: value["state"]["shownOnTop"].as_bool().unwrap_or(false),
            state: value["state"]["type"].as_str()?.into(),
            x: value["x"].as_i64()? as i32,
            y: value["y"].as_i64()? as i32,
            width: value["width"].as_i64()? as i32,
            height: value["height"].as_i64()? as i32,
        })
    }

    fn draggable(&self) -> bool {
        self.width > 0 && self.height > 0 && matches!(self.state.as_str(), "tiling" | "floating")
    }
}

#[cfg(windows)]
mod windows;
#[cfg(windows)]
mod zebar;

#[cfg(windows)]
fn main() {
    if std::env::args().any(|arg| arg == "--version") {
        println!("wintools-glazewm {}", env!("CARGO_PKG_VERSION"));
        return;
    }
    if std::env::args().nth(1).as_deref() == Some("--restore-taskbar") {
        if let Err(e) = zebar::recover() { eprintln!("{e}"); }
        return;
    }
    if std::env::args().nth(1).as_deref() == Some("--zebar") {
        if let Err(e) = zebar::run() { eprintln!("{e}"); }
        return;
    }
    windows::run();
}

#[cfg(not(windows))]
fn main() {}
