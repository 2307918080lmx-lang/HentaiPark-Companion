use park_net::Error;
use std::{future::Future, time::Duration};
use tokio_util::sync::CancellationToken;

#[derive(Default)]
pub(crate) struct MediaReadRetries(u8);

impl MediaReadRetries {
    pub(crate) async fn wait(
        &mut self,
        error: Error,
        cancel: &CancellationToken,
    ) -> Result<(), Error> {
        if !matches!(error, Error::Network | Error::Connection | Error::Timeout) || self.0 >= 2 {
            return Err(error);
        }
        self.0 += 1;
        tokio::select! { biased;
            _ = cancel.cancelled() => Err(Error::Cancelled),
            _ = tokio::time::sleep(Duration::from_millis(400 * u64::from(self.0))) => Ok(()),
        }
    }

    pub(crate) async fn read<T, F: Future<Output = Result<T, Error>>>(
        &mut self,
        cancel: &CancellationToken,
        mut get: impl FnMut() -> F,
    ) -> Result<T, Error> {
        loop {
            if cancel.is_cancelled() {
                return Err(Error::Cancelled);
            }
            match get().await {
                Ok(result) => return Ok(result),
                Err(error) => self.wait(error, cancel).await?,
            }
        }
    }
}

pub(crate) fn transient_status(status: http::StatusCode) -> bool {
    matches!(status.as_u16(), 408 | 500 | 502 | 503 | 504)
}
