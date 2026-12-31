use capture_protocol::{Result, V};
pub type Request = (V, std::sync::mpsc::SyncSender<Result<V>>);
pub struct Worker {
    tx: Option<std::sync::mpsc::Sender<Request>>,
    thread: Option<std::thread::JoinHandle<()>>,
}
impl Worker {
    pub fn start(run: impl FnOnce(std::sync::mpsc::Receiver<Request>) + Send + 'static) -> Self {
        let (tx, rx) = std::sync::mpsc::channel();
        Self {
            tx: Some(tx),
            thread: Some(std::thread::spawn(move || run(rx))),
        }
    }
    pub fn send(&self, v: V) -> Result<V> {
        let (tx, rx) = std::sync::mpsc::sync_channel(1);
        self.tx
            .as_ref()
            .unwrap()
            .send((v, tx))
            .map_err(|_| "capture worker stopped")?;
        rx.recv_timeout(std::time::Duration::from_secs(15))?
    }
}
impl Drop for Worker {
    fn drop(&mut self) {
        self.tx.take();
        if let Some(t) = self.thread.take() {
            let _ = t.join();
        }
    }
}
