//! WinTools.Desktop.v1 client. Use a worker thread, never a low-level hook.
#[cfg(windows)]
pub mod desktop {
    use std::fs::{File, OpenOptions};
    use std::io::{self, BufRead, BufReader, Write};
    use std::os::windows::{fs::OpenOptionsExt, io::AsRawHandle};
    use windows_sys::Win32::System::{
        Pipes::GetNamedPipeServerSessionId, RemoteDesktop::ProcessIdToSessionId,
    };

    pub fn request(args: &[&str]) -> io::Result<BufReader<File>> {
        let mut session = 0;
        if unsafe { ProcessIdToSessionId(std::process::id(), &mut session) } == 0 {
            return Err(io::Error::last_os_error());
        }
        let mut pipe = OpenOptions::new()
            .read(true)
            .write(true)
            .security_qos_flags(0x10000) // SECURITY_IDENTIFICATION
            .open(format!(r"\\.\pipe\WinTools.Desktop.v1.{session}"))?;
        let mut server = 0;
        if unsafe { GetNamedPipeServerSessionId(pipe.as_raw_handle(), &mut server) } == 0
            || server != session
        {
            return Err(io::ErrorKind::PermissionDenied.into());
        }
        let mut line = serde_json::to_vec(args)?;
        line.push(b'\n');
        pipe.write_all(&line)?;
        Ok(BufReader::new(pipe))
    }

    pub fn snapshot() -> io::Result<serde_json::Value> {
        let mut line = String::new();
        request(&["snapshot"])?.read_line(&mut line)?;
        let reply: serde_json::Value = serde_json::from_str(&line)?;
        if let Some(error) = reply["error"].as_str() {
            return Err(io::Error::other(error.to_owned()));
        }
        Ok(reply)
    }
}
