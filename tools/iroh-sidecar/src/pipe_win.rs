//! Pure-Rust Win32 Overlapped NamedPipe client + parent-PID death monitor.
//!
//! Uses `FILE_FLAG_OVERLAPPED` with independent reader and writer `OVERLAPPED` events so
//! full-duplex concurrent reading (IPC commands) and writing (unsolicited `datagram_rx` pushes)
//! never hit Windows' synchronous-handle serialization deadlock.

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

type Handle = *mut c_void;
type Bool = i32;
type Dword = u32;

const INVALID_HANDLE_VALUE: Handle = (-1isize) as Handle;
const GENERIC_READ: Dword = 0x8000_0000;
const GENERIC_WRITE: Dword = 0x4000_0000;
const OPEN_EXISTING: Dword = 3;
const FILE_FLAG_OVERLAPPED: Dword = 0x4000_0000;

const ERROR_FILE_NOT_FOUND: Dword = 2;
const ERROR_ACCESS_DENIED: Dword = 5;
const ERROR_INVALID_PARAMETER: Dword = 87;
const ERROR_BROKEN_PIPE: Dword = 109;
const ERROR_PIPE_BUSY: Dword = 231;
const ERROR_NO_DATA: Dword = 232;
const ERROR_PIPE_NOT_CONNECTED: Dword = 233;
const ERROR_IO_PENDING: Dword = 997;

const SYNCHRONIZE: Dword = 0x0010_0000;
const WAIT_OBJECT_0: Dword = 0x0000_0000;
const WAIT_TIMEOUT: Dword = 0x0000_0102;
const INFINITE: Dword = 0xFFFF_FFFF;

const MAX_IPC_LINE_BYTES: usize = 32 * 1024 * 1024;

#[repr(C)]
struct Overlapped {
    internal: usize,
    internal_high: usize,
    offset: u32,
    offset_high: u32,
    h_event: Handle,
}

impl Overlapped {
    fn new(event: Handle) -> Self {
        Self {
            internal: 0,
            internal_high: 0,
            offset: 0,
            offset_high: 0,
            h_event: event,
        }
    }
}

#[link(name = "kernel32")]
extern "system" {
    fn CreateFileW(
        lp_file_name: *const u16,
        dw_desired_access: Dword,
        dw_share_mode: Dword,
        lp_security_attributes: *const c_void,
        dw_creation_disposition: Dword,
        dw_flags_and_attributes: Dword,
        h_template_file: Handle,
    ) -> Handle;
    fn WaitNamedPipeW(lp_named_pipe_name: *const u16, n_time_out: Dword) -> Bool;
    fn ReadFile(
        h_file: Handle,
        lp_buffer: *mut u8,
        n_number_of_bytes_to_read: Dword,
        lp_number_of_bytes_read: *mut Dword,
        lp_overlapped: *mut Overlapped,
    ) -> Bool;
    fn WriteFile(
        h_file: Handle,
        lp_buffer: *const u8,
        n_number_of_bytes_to_write: Dword,
        lp_number_of_bytes_written: *mut Dword,
        lp_overlapped: *mut Overlapped,
    ) -> Bool;
    fn GetOverlappedResult(
        h_file: Handle,
        lp_overlapped: *mut Overlapped,
        lp_number_of_bytes_transferred: *mut Dword,
        b_wait: Bool,
    ) -> Bool;
    fn CancelIoEx(h_file: Handle, lp_overlapped: *const Overlapped) -> Bool;
    fn CreateEventW(
        lp_event_attributes: *const c_void,
        b_manual_reset: Bool,
        b_initial_state: Bool,
        lp_name: *const u16,
    ) -> Handle;
    fn SetEvent(h_event: Handle) -> Bool;
    fn ResetEvent(h_event: Handle) -> Bool;
    fn WaitForMultipleObjects(
        n_count: Dword,
        lp_handles: *const Handle,
        b_wait_all: Bool,
        dw_milliseconds: Dword,
    ) -> Dword;
    fn OpenProcess(dw_desired_access: Dword, b_inherit_handle: Bool, dw_process_id: Dword) -> Handle;
    fn CloseHandle(h_object: Handle) -> Bool;
    fn GetLastError() -> Dword;
}

fn to_wide_null(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

fn create_manual_reset_event() -> Result<Handle, String> {
    let h = unsafe { CreateEventW(std::ptr::null(), 1, 0, std::ptr::null()) };
    if h.is_null() {
        Err(format!("CreateEventW failed: Win32={}", unsafe {
            GetLastError()
        }))
    } else {
        Ok(h)
    }
}

struct PipeCore {
    pipe: Handle,
    shutdown_event: Handle,
    parent_handle: Option<Handle>,
    closed: AtomicBool,
}

unsafe impl Send for PipeCore {}
unsafe impl Sync for PipeCore {}

impl PipeCore {
    fn signal_shutdown(&self) {
        self.closed.store(true, Ordering::Release);
        unsafe {
            let _ = SetEvent(self.shutdown_event);
        }
    }

    fn is_closed(&self) -> bool {
        self.closed.load(Ordering::Acquire)
    }
}

impl Drop for PipeCore {
    fn drop(&mut self) {
        unsafe {
            if let Some(ph) = self.parent_handle {
                if !ph.is_null() && ph != INVALID_HANDLE_VALUE {
                    let _ = CloseHandle(ph);
                }
            }
            if !self.shutdown_event.is_null() && self.shutdown_event != INVALID_HANDLE_VALUE {
                let _ = CloseHandle(self.shutdown_event);
            }
            if !self.pipe.is_null() && self.pipe != INVALID_HANDLE_VALUE {
                let _ = CloseHandle(self.pipe);
            }
        }
    }
}

#[derive(Clone)]
pub struct PipeWriter {
    core: Arc<PipeCore>,
    write_lock: Arc<Mutex<WriteEventGuard>>,
}

struct WriteEventGuard {
    event: Handle,
}

unsafe impl Send for WriteEventGuard {}

impl Drop for WriteEventGuard {
    fn drop(&mut self) {
        unsafe {
            if !self.event.is_null() && self.event != INVALID_HANDLE_VALUE {
                let _ = CloseHandle(self.event);
            }
        }
    }
}

pub struct PipeReader {
    core: Arc<PipeCore>,
    read_event: Handle,
    pending: Vec<u8>,
}

unsafe impl Send for PipeReader {}

impl Drop for PipeReader {
    fn drop(&mut self) {
        unsafe {
            if !self.read_event.is_null() && self.read_event != INVALID_HANDLE_VALUE {
                let _ = CloseHandle(self.read_event);
            }
        }
    }
}

#[derive(Debug)]
pub enum PipeReadOutcome {
    Line(String),
    Eof,
    ParentExited,
    Shutdown,
}

pub fn connect_named_pipe(
    pipe_name: &str,
    parent_pid: Option<u32>,
    connect_timeout: Duration,
) -> Result<(PipeReader, PipeWriter), String> {
    let full_name = if pipe_name.starts_with(r"\\.\pipe\") {
        pipe_name.to_string()
    } else {
        format!(r"\\.\pipe\{}", pipe_name)
    };
    let wide = to_wide_null(&full_name);

    // Optionally open parent process handle with SYNCHRONIZE for instant parent-exit notification.
    // If parent is Elevated (High IL) and sidecar is de-elevated (Medium IL), ERROR_ACCESS_DENIED
    // is expected and safe: pipe break + KillOnJobClose Job Object still guarantee zero orphans.
    let parent_handle = match parent_pid {
        Some(pid) if pid > 0 => {
            let h = unsafe { OpenProcess(SYNCHRONIZE, 0, pid) };
            if h.is_null() {
                let err = unsafe { GetLastError() };
                if err == ERROR_INVALID_PARAMETER {
                    return Err(format!("Parent process PID={} already exited.", pid));
                }
                if err != ERROR_ACCESS_DENIED {
                    // Non-fatal: fall back to pipe disconnect + Job Object lifecycle.
                }
                None
            } else {
                Some(h)
            }
        }
        _ => None,
    };

    let deadline = Instant::now() + connect_timeout;
    let pipe = loop {
        let h = unsafe {
            CreateFileW(
                wide.as_ptr(),
                GENERIC_READ | GENERIC_WRITE,
                0,
                std::ptr::null(),
                OPEN_EXISTING,
                FILE_FLAG_OVERLAPPED,
                std::ptr::null_mut(),
            )
        };
        if h != INVALID_HANDLE_VALUE && !h.is_null() {
            break h;
        }
        let err = unsafe { GetLastError() };
        if Instant::now() >= deadline {
            if let Some(ph) = parent_handle {
                unsafe {
                    let _ = CloseHandle(ph);
                }
            }
            return Err(format!(
                "Failed to connect to named pipe '{}' within {:?} (Win32={}).",
                full_name, connect_timeout, err
            ));
        }

        if err == ERROR_PIPE_BUSY {
            unsafe {
                let _ = WaitNamedPipeW(wide.as_ptr(), 150);
            }
        } else if err == ERROR_FILE_NOT_FOUND {
            std::thread::sleep(Duration::from_millis(15));
        } else {
            std::thread::sleep(Duration::from_millis(25));
        }
    };

    let shutdown_event = create_manual_reset_event()?;
    let read_event = create_manual_reset_event()?;
    let write_event = create_manual_reset_event()?;

    let core = Arc::new(PipeCore {
        pipe,
        shutdown_event,
        parent_handle,
        closed: AtomicBool::new(false),
    });

    let reader = PipeReader {
        core: Arc::clone(&core),
        read_event,
        pending: Vec::with_capacity(8192),
    };
    let writer = PipeWriter {
        core,
        write_lock: Arc::new(Mutex::new(WriteEventGuard { event: write_event })),
    };
    Ok((reader, writer))
}

impl PipeWriter {
    pub fn signal_shutdown(&self) {
        self.core.signal_shutdown();
    }

    pub fn is_closed(&self) -> bool {
        self.core.is_closed()
    }

    pub fn write_json_line(&self, json_line: &str) -> Result<(), String> {
        if self.core.is_closed() {
            return Err("Pipe is closed.".to_string());
        }

        let mut payload = Vec::with_capacity(json_line.len() + 1);
        payload.extend_from_slice(json_line.as_bytes());
        payload.push(b'\n');

        let guard = self
            .write_lock
            .lock()
            .map_err(|_| "Pipe writer mutex poisoned.".to_string())?;

        let mut offset = 0usize;
        while offset < payload.len() {
            let chunk = &payload[offset..];
            let chunk_len = chunk.len().min(64 * 1024) as Dword;

            unsafe {
                let _ = ResetEvent(guard.event);
            }
            let mut ov = Overlapped::new(guard.event);
            let mut written: Dword = 0;

            let ok = unsafe {
                WriteFile(
                    self.core.pipe,
                    chunk.as_ptr(),
                    chunk_len,
                    &mut written,
                    &mut ov,
                )
            };

            if ok == 0 {
                let err = unsafe { GetLastError() };
                if err == ERROR_IO_PENDING {
                    let handles = [guard.event, self.core.shutdown_event];
                    let wait = unsafe { WaitForMultipleObjects(2, handles.as_ptr(), 0, 5000) };
                    if wait == WAIT_OBJECT_0 {
                        let res = unsafe {
                            GetOverlappedResult(self.core.pipe, &mut ov, &mut written, 1)
                        };
                        if res == 0 {
                            let gerr = unsafe { GetLastError() };
                            self.core.signal_shutdown();
                            return Err(format!("WriteFile overlapped failed (Win32={}).", gerr));
                        }
                    } else {
                        unsafe {
                            let _ = CancelIoEx(self.core.pipe, &ov);
                            let mut cancelled = 0u32;
                            let _ = GetOverlappedResult(self.core.pipe, &mut ov, &mut cancelled, 1);
                        }
                        if wait == WAIT_TIMEOUT {
                            return Err("WriteFile overlapped timed out.".to_string());
                        }
                        return Err("WriteFile aborted due to shutdown.".to_string());
                    }
                } else {
                    if matches!(
                        err,
                        ERROR_BROKEN_PIPE | ERROR_NO_DATA | ERROR_PIPE_NOT_CONNECTED
                    ) {
                        self.core.signal_shutdown();
                    }
                    return Err(format!("WriteFile failed (Win32={}).", err));
                }
            } else {
                // Even on synchronous completion with FILE_FLAG_OVERLAPPED, confirm transfer count.
                if written == 0 {
                    let _ = unsafe { GetOverlappedResult(self.core.pipe, &mut ov, &mut written, 0) };
                }
            }

            if written == 0 {
                return Err("WriteFile wrote 0 bytes.".to_string());
            }
            offset += written as usize;
        }

        Ok(())
    }
}

impl PipeReader {
    pub fn read_line(&mut self) -> Result<PipeReadOutcome, String> {
        loop {
            if let Some(nl_pos) = self.pending.iter().position(|&b| b == b'\n') {
                let mut line_bytes: Vec<u8> = self.pending.drain(..=nl_pos).collect();
                line_bytes.pop(); // remove '\n'
                if line_bytes.last() == Some(&b'\r') {
                    line_bytes.pop();
                }
                let line = String::from_utf8(line_bytes)
                    .map_err(|_| "IPC line is not valid UTF-8.".to_string())?;
                return Ok(PipeReadOutcome::Line(line));
            }

            if self.pending.len() > MAX_IPC_LINE_BYTES {
                return Err("IPC line exceeded maximum allowed size.".to_string());
            }
            if self.core.is_closed() {
                return Ok(PipeReadOutcome::Shutdown);
            }

            let mut chunk = [0u8; 16 * 1024];
            unsafe {
                let _ = ResetEvent(self.read_event);
            }
            let mut ov = Overlapped::new(self.read_event);
            let mut bytes_read: Dword = 0;

            let ok = unsafe {
                ReadFile(
                    self.core.pipe,
                    chunk.as_mut_ptr(),
                    chunk.len() as Dword,
                    &mut bytes_read,
                    &mut ov,
                )
            };

            if ok == 0 {
                let err = unsafe { GetLastError() };
                if err == ERROR_IO_PENDING {
                    let mut handles = [std::ptr::null_mut(); 3];
                    handles[0] = self.read_event;
                    handles[1] = self.core.shutdown_event;
                    let count = if let Some(ph) = self.core.parent_handle {
                        handles[2] = ph;
                        3
                    } else {
                        2
                    };

                    let wait =
                        unsafe { WaitForMultipleObjects(count, handles.as_ptr(), 0, INFINITE) };
                    if wait == WAIT_OBJECT_0 {
                        let res = unsafe {
                            GetOverlappedResult(self.core.pipe, &mut ov, &mut bytes_read, 1)
                        };
                        if res == 0 {
                            let gerr = unsafe { GetLastError() };
                            if matches!(
                                gerr,
                                ERROR_BROKEN_PIPE | ERROR_PIPE_NOT_CONNECTED | ERROR_NO_DATA
                            ) {
                                return Ok(PipeReadOutcome::Eof);
                            }
                            return Err(format!("ReadFile overlapped failed (Win32={}).", gerr));
                        }
                    } else {
                        // Cancel pending kernel read and wait for completion BEFORE dropping stack `ov`/`chunk`.
                        unsafe {
                            let _ = CancelIoEx(self.core.pipe, &ov);
                            let mut cancelled = 0u32;
                            let _ = GetOverlappedResult(self.core.pipe, &mut ov, &mut cancelled, 1);
                        }
                        if wait == WAIT_OBJECT_0 + 2 {
                            return Ok(PipeReadOutcome::ParentExited);
                        }
                        return Ok(PipeReadOutcome::Shutdown);
                    }
                } else if matches!(
                    err,
                    ERROR_BROKEN_PIPE | ERROR_PIPE_NOT_CONNECTED | ERROR_NO_DATA
                ) {
                    return Ok(PipeReadOutcome::Eof);
                } else {
                    return Err(format!("ReadFile failed (Win32={}).", err));
                }
            } else if bytes_read == 0 {
                let _ = unsafe { GetOverlappedResult(self.core.pipe, &mut ov, &mut bytes_read, 0) };
            }

            if bytes_read == 0 {
                return Ok(PipeReadOutcome::Eof);
            }
            self.pending.extend_from_slice(&chunk[..bytes_read as usize]);
        }
    }
}
