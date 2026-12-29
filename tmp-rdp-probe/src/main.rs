// Throwaway RDP server for testing the client's clipboard. stdin: "copy <text>" puts text on the "remote" clipboard.
use std::{io::{BufRead, Write}, num::{NonZeroU16, NonZeroUsize}, sync::{Arc, Mutex}};
use ironrdp_cliprdr::{backend::*, pdu::*};
use ironrdp_server::*;
use tokio::sync::mpsc::UnboundedSender;

macro_rules! log { ($($a:tt)*) => {{ println!($($a)*); let _ = std::io::stdout().flush(); }} }

#[derive(Debug, Default)]
struct Shared { sender: Option<UnboundedSender<ServerEvent>>, text: String }
type S = Arc<Mutex<Shared>>;
fn offer(s: &S) { send(s, ClipboardMessage::SendInitiateCopy(vec![ClipboardFormat::new(ClipboardFormatId::new(13))])); }
fn send(s: &S, m: ClipboardMessage) { if let Some(t) = &s.lock().unwrap().sender { let _ = t.send(ServerEvent::Clipboard(m)); } }

#[derive(Debug)] struct Back(S);
ironrdp_core::impl_as_any!(Back);
impl CliprdrBackend for Back {
    fn temporary_directory(&self) -> &str { "." }
    fn client_capabilities(&self) -> ClipboardGeneralCapabilityFlags { ClipboardGeneralCapabilityFlags::USE_LONG_FORMAT_NAMES | ClipboardGeneralCapabilityFlags::STREAM_FILECLIP_ENABLED | ClipboardGeneralCapabilityFlags::FILECLIP_NO_FILE_PATHS }
    fn on_ready(&mut self) { log!("CLIP ready"); }
    fn on_request_format_list(&mut self) { log!("CLIP request-format-list"); offer(&self.0); }
    fn on_format_list_response(&mut self, ok: bool) { log!("CLIP client accepted our offer: {ok}"); }
    fn on_process_negotiated_capabilities(&mut self, c: ClipboardGeneralCapabilityFlags) { log!("CLIP caps {c:?}"); }
    fn on_remote_copy(&mut self, f: &[ClipboardFormat]) {
        log!("CLIP client offers {:?}", f.iter().map(|x| (x.id().value(), x.name().map(|n| n.value().to_owned()))).collect::<Vec<_>>());
        if f.iter().any(|x| x.id().value() == 13) { send(&self.0, ClipboardMessage::SendInitiatePaste(ClipboardFormatId::new(13))); }
    }
    fn on_format_data_request(&mut self, r: FormatDataRequest) {
        log!("CLIP client asks for format {:?}", r.format);
        let t = self.0.lock().unwrap().text.clone();
        send(&self.0, ClipboardMessage::SendFormatData(FormatDataResponse::new_unicode_string(&t)));
    }
    fn on_format_data_response(&mut self, r: FormatDataResponse<'_>) {
        if r.is_error() { log!("CLIP FROM CLIENT error") } else { log!("CLIP FROM CLIENT {:?}", r.to_unicode_string()) }
    }
    fn on_file_contents_request(&mut self, _: FileContentsRequest) {}
    fn on_file_contents_response(&mut self, _: FileContentsResponse<'_>) {}
    fn on_lock(&mut self, _: LockDataId) {}
    fn on_unlock(&mut self, _: LockDataId) {}
}
struct Fac(S);
impl CliprdrBackendFactory for Fac { fn build_cliprdr_backend(&self) -> Box<dyn CliprdrBackend> { Box::new(Back(self.0.clone())) } }
impl ServerEventSender for Fac { fn set_sender(&mut self, s: UnboundedSender<ServerEvent>) { self.0.lock().unwrap().sender = Some(s); } }
impl CliprdrServerFactory for Fac {}

struct Input;
impl RdpServerInputHandler for Input {
    fn keyboard(&mut self, e: KeyboardEvent) { log!("KEY {e:?}"); }
    fn mouse(&mut self, _: MouseEvent) {}
}
struct Disp; struct Upd(bool);
#[async_trait::async_trait]
impl RdpServerDisplay for Disp {
    async fn size(&mut self) -> DesktopSize { DesktopSize { width: 1024, height: 768 } }
    async fn updates(&mut self, _: DisplayContext) -> ServerResult<Box<dyn RdpServerDisplayUpdates>> { log!("SESSION started"); Ok(Box::new(Upd(false))) }
}
#[async_trait::async_trait]
impl RdpServerDisplayUpdates for Upd {
    async fn next_update(&mut self) -> ServerResult<Option<DisplayUpdate>> {
        if self.0 { std::future::pending::<()>().await; }
        self.0 = true;
        let (w, h) = (1024u16, 768u16);
        Ok(Some(DisplayUpdate::Bitmap(BitmapUpdate { x: 0, y: 0, width: NonZeroU16::new(w).unwrap(), height: NonZeroU16::new(h).unwrap(),
            format: PixelFormat::BgrA32, data: vec![0x60u8; w as usize * h as usize * 4].into(), stride: NonZeroUsize::new(w as usize * 4).unwrap() })))
    }
}
#[tokio::main(flavor = "current_thread")]
async fn main() -> anyhow::Result<()> {
    tracing_subscriber::fmt().with_writer(std::io::stderr).with_env_filter(tracing_subscriber::EnvFilter::from_default_env()).init();
    let k = rcgen::generate_simple_self_signed(vec!["localhost".into()])?;
    let dir = std::env::temp_dir().join("conduit-rdptest"); std::fs::create_dir_all(&dir)?;
    std::fs::write(dir.join("c.pem"), k.cert.pem())?; std::fs::write(dir.join("k.pem"), k.key_pair.serialize_pem())?;
    let id = TlsIdentityCtx::init_from_paths(&dir.join("c.pem"), &dir.join("k.pem")).map_err(|e| anyhow::anyhow!("{e:?}"))?;
    let _ = std::fs::remove_dir_all(&dir);
    let shared: S = Arc::new(Mutex::new(Shared { sender: None, text: "remote-initial".into() }));
    let acc = id.make_acceptor().map_err(|e| anyhow::anyhow!("{e:?}"))?;
    let port: u16 = std::env::args().nth(1).unwrap_or("33890".into()).parse()?;
    let mut server = RdpServer::builder().with_addr(([127, 0, 0, 1], port)).with_hybrid(acc, id.pub_key.clone())
        .with_input_handler(Input).with_display_handler(Disp).with_cliprdr_factory(Some(Box::new(Fac(shared.clone())))).build();
    server.set_credentials(Some(Credentials { username: "test".into(), password: "test".into(), domain: None }));
    std::thread::spawn(move || for l in std::io::stdin().lock().lines().map_while(Result::ok) {
        if let Some(t) = l.strip_prefix("copy ") { shared.lock().unwrap().text = t.into(); offer(&shared); log!("CLIP remote copied {t:?}"); }
        else if l == "quit" { std::process::exit(0) }
    });
    log!("LISTENING 127.0.0.1:{port}");
    server.run().await.map_err(|e| anyhow::anyhow!("{e:?}"))
}
