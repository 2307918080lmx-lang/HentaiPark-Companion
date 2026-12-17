use std::io::{self, Read};

pub(super) struct CancelRead<R, C> {
    inner: R,
    cancelled: C,
}

impl<R, C> CancelRead<R, C> {
    pub(super) fn new(inner: R, cancelled: C) -> Self {
        Self { inner, cancelled }
    }
}

impl<R: Read, C: Fn() -> bool> Read for CancelRead<R, C> {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        if (self.cancelled)() {
            // Interrupted is retried by standard readers, so return a terminal I/O error.
            return Err(io::Error::other("backup_cancelled"));
        }
        self.inner.read(buf)
    }
}
