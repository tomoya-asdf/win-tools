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

#[derive(Clone, Copy, Debug, PartialEq)]
struct Bounds {
    x: i32,
    y: i32,
    width: i32,
    height: i32,
}

fn dragged_bounds(window: &Window, start: (i32, i32), cursor: (i32, i32), resize: bool) -> Bounds {
    let dx = cursor.0 - start.0;
    let dy = cursor.1 - start.1;
    let mut bounds = Bounds { x: window.x, y: window.y, width: window.width, height: window.height };
    if !resize {
        bounds.x += dx;
        bounds.y += dy;
        return bounds;
    }
    let left = start.0 < window.x + window.width / 2;
    let top = start.1 < window.y + window.height / 2;
    // GlazeWM 3.10 clamps floating dimensions at 250 x 140, unless
    // the existing window is already smaller.
    let (min_width, min_height) = if window.state == "floating" { (250, 140) } else { (100, 80) };
    bounds.width = (window.width + if left { -dx } else { dx }).max(min_width.min(window.width));
    bounds.height = (window.height + if top { -dy } else { dy }).max(min_height.min(window.height));
    if left { bounds.x += window.width - bounds.width; }
    if top { bounds.y += window.height - bounds.height; }
    bounds
}

#[cfg(windows)]
mod windows;

#[cfg(windows)]
fn main() {
    if std::env::args().any(|arg| arg == "--version") {
        println!("wintools-glazewm {}", env!("CARGO_PKG_VERSION"));
        return;
    }
    windows::run();
}

#[cfg(not(windows))]
fn main() {}

#[cfg(test)]
mod tests {
    use super::*;

    fn window() -> Window {
        Window { id: String::new(), handle: 1, state: "tiling".into(), x: -800, y: 100, width: 600, height: 400 }
    }

    #[test]
    fn moves_on_negative_monitor() {
        assert_eq!(dragged_bounds(&window(), (-500, 200), (-600, 240), false),
            Bounds { x: -900, y: 140, width: 600, height: 400 });
    }

    #[test]
    fn resizes_from_nearest_corner_and_clamps() {
        assert_eq!(dragged_bounds(&window(), (-780, 120), (-580, 190), true),
            Bounds { x: -600, y: 170, width: 400, height: 330 });
        assert_eq!(dragged_bounds(&window(), (-780, 120), (200, 700), true),
            Bounds { x: -300, y: 420, width: 100, height: 80 });
    }
}
