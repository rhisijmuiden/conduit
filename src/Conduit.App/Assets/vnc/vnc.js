// Bridge between noVNC and VncSessionView (WebView2 web messages). The page has no network: the host owns the
// connection and noVNC talks to a channel object that passes the bytes on.
// Host -> page: {t:'init', viewOnly, scale, label, theme} | {t:'rx', d:<base64>} | {t:'close'} | {t:'approve'}
//               {t:'credentials', username?, password?} | {t:'set', viewOnly?, scale?} | {t:'paste', d?}
//               {t:'cad'} | {t:'focus'} | {t:'theme', theme}
// Page -> host: {t:'loaded'} | {t:'connected'} | {t:'disconnected', clean} | {t:'tx', d:<base64>} | {t:'ack', n}
//               {t:'needCredentials', types} | {t:'verifyServer', key:<base64>} | {t:'securityFailure', reason}
//               {t:'clipboard', d} | {t:'paste'}
import RFB from './novnc/core/rfb.js';

const host = window.chrome && window.chrome.webview;
const send = (m) => host.postMessage(m);
const target = document.getElementById('screen');
const MAX_CLIPBOARD = 1024 * 1024;
const CLIPBOARD_INTERVAL = 250;   // ms

let rfb = null;
let channel = null;
let credentials = null;

const fromBase64 = (s) => {
  const bin = atob(s);
  const bytes = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
  return bytes;
};

const toBase64 = (bytes) => {
  let bin = '';
  for (let i = 0; i < bytes.length; i += 8192) bin += String.fromCharCode.apply(null, bytes.subarray(i, i + 8192));
  return btoa(bin);
};

// What noVNC needs of a WebSocket / RTCDataChannel (core/websock.js attach()).
const createChannel = () => ({
  binaryType: 'arraybuffer',
  protocol: '',
  readyState: 'open',
  onopen: null,
  onmessage: null,
  onerror: null,
  onclose: null,
  // noVNC passes a view on its reused send buffer: encode it right away, and only the bytes in the view.
  send(data) {
    if (this.readyState === 'open') send({ t: 'tx', d: toBase64(new Uint8Array(data.buffer, data.byteOffset, data.byteLength)) });
  },
  close() {
    if (this.readyState === 'closed') return;
    this.readyState = 'closed';
    queueMicrotask(() => { if (this.onclose) this.onclose({}); });
  },
});

// The strings themselves cannot be wiped, but nothing keeps pointing at them after the sign-in.
const forgetCredentials = () => {
  if (!credentials) return;
  for (const key of Object.keys(credentials)) credentials[key] = '';
  credentials = null;
};

const applyTheme = (theme) => {
  if (!theme) return;
  const style = document.documentElement.style;
  style.setProperty('--background', theme.background);
  style.setProperty('--thumb', theme.thumb);
  style.setProperty('--thumb-hover', theme.thumbHover);
  if (rfb) rfb.background = theme.background;
};

const create = (m) => {
  if (rfb) return;
  applyTheme(m.theme);
  target.setAttribute('aria-label', String(m.label || ''));

  channel = createChannel();
  rfb = new RFB(target, channel, { shared: true });
  rfb.viewOnly = !!m.viewOnly;
  rfb.scaleViewport = !!m.scale;
  rfb.showDotCursor = true;   // some servers never send a cursor
  rfb.background = m.theme.background;

  rfb.addEventListener('connect', () => {
    forgetCredentials();
    send({ t: 'connected' });
  });
  rfb.addEventListener('disconnect', (e) => {
    forgetCredentials();
    send({ t: 'disconnected', clean: !!e.detail.clean });
  });
  rfb.addEventListener('credentialsrequired', (e) => send({ t: 'needCredentials', types: e.detail.types }));
  rfb.addEventListener('serververification', (e) => send({ t: 'verifyServer', key: toBase64(e.detail.publickey) }));
  rfb.addEventListener('securityfailure', (e) => send({ t: 'securityFailure', reason: e.detail.reason || '' }));
  rfb.addEventListener('clipboard', (e) => {
    const text = e.detail.text;
    if (text && text.length <= MAX_CLIPBOARD) offerClipboard(text);
  });
};

// A server can send thousands of texts per second: only the latest one goes to the host, a few times per second.
let offered = null;
let offerTimer = 0;
const offerClipboard = (text) => {
  offered = text;
  if (offerTimer) return;
  offerTimer = setTimeout(() => {
    offerTimer = 0;
    send({ t: 'clipboard', d: offered });
    offered = null;
  }, CLIPBOARD_INTERVAL);
};

// The local clipboard only leaves this PC when the user pastes: Ctrl+V, Ctrl+Shift+V or Shift+Insert. The key waits
// until the host has answered with the text (or without, when it may not be shared), so the remote pastes the right one.
const CONTROL = { keysym: 0xffe3, code: 'ControlLeft', key: 'Control' };
const SHIFT = { keysym: 0xffe1, code: 'ShiftLeft', key: 'Shift' };
const INSERT = 0xff63;
let paste = null;

const onKeyDown = (e) => {
  if (!rfb || rfb.viewOnly || e.altKey || e.metaKey) return;
  const letter = e.ctrlKey && (e.key === 'v' || e.key === 'V');
  const insert = e.shiftKey && !e.ctrlKey && e.key === 'Insert';
  if (!letter && !insert) return;
  if (offerTimer) return;   // just copied on the remote: that is the newest text, so only the key goes
  e.preventDefault();
  e.stopImmediatePropagation();
  if (paste) return;   // key repeat
  paste = { keysym: insert ? INSERT : e.key.charCodeAt(0), code: e.code, modifier: insert ? SHIFT : CONTROL, held: true };
  send({ t: 'paste' });
};

const onKeyUp = (e) => {
  if (paste && e.key === paste.modifier.key) paste.held = false;
};

const finishPaste = (text) => {
  const p = paste;
  paste = null;
  if (!p || !rfb) return;
  if (typeof text === 'string') rfb.clipboardPasteFrom(text);
  // Already let go of Ctrl or Shift: press it again around the key.
  if (!p.held) rfb.sendKey(p.modifier.keysym, p.modifier.code, true);
  rfb.sendKey(p.keysym, p.code);
  if (!p.held) rfb.sendKey(p.modifier.keysym, p.modifier.code, false);
};

const receive = (d) => {
  const bytes = fromBase64(d);
  try {
    if (channel && channel.readyState === 'open' && channel.onmessage) channel.onmessage({ data: bytes.buffer });
  } catch (_) {
    // noVNC could not take the data (its queue is full, broken stream): this session is over.
    channel.close();
    send({ t: 'disconnected', clean: false });
  } finally {
    send({ t: 'ack', n: bytes.length });
  }
};

const setCredentials = (m) => {
  if (!rfb) return;
  credentials = {};
  if (typeof m.username === 'string') credentials.username = m.username;
  if (typeof m.password === 'string') credentials.password = m.password;
  rfb.sendCredentials(credentials);
};

const set = (m) => {
  if (!rfb) return;
  if (typeof m.viewOnly === 'boolean') {
    // noVNC lets go of held keys on blur, but sends nothing any more once it is view only.
    if (m.viewOnly && !rfb.viewOnly) window.dispatchEvent(new Event('blur'));
    rfb.viewOnly = m.viewOnly;
  }
  if (typeof m.scale === 'boolean') rfb.scaleViewport = m.scale;
};

if (host) {
  host.addEventListener('message', (e) => {
    const m = e.data;
    if (!m || typeof m.t !== 'string') return;
    switch (m.t) {
      case 'init': create(m); break;
      case 'rx': receive(m.d); break;
      case 'close': if (channel) channel.close(); break;
      case 'approve': if (rfb) rfb.approveServer(); break;
      case 'credentials': setCredentials(m); break;
      case 'set': set(m); break;
      case 'paste': finishPaste(m.d); break;
      case 'cad': if (rfb) rfb.sendCtrlAltDel(); break;
      case 'focus': if (rfb) rfb.focus({ preventScroll: true }); break;
      case 'theme': applyTheme(m.theme); break;
    }
  });

  // The canvas handles its own right click (it goes to the remote); this covers the area around it.
  document.addEventListener('contextmenu', (e) => e.preventDefault());

  // Capture: before noVNC, which listens on the canvas.
  document.addEventListener('keydown', onKeyDown, true);
  document.addEventListener('keyup', onKeyUp, true);

  send({ t: 'loaded' });
}
