// Bridge between xterm.js and SshSessionView (WebView2 web messages).
// Host -> page: {t:'init', fontFamily, fontSize, theme} | {t:'out', d:<base64 bytes>} | {t:'text', d:<string>}
//               {t:'theme', theme} | {t:'paste', d:<string>} | {t:'focus'}
// Page -> host: {t:'loaded'} | {t:'ready', cols, rows} | {t:'in', d} | {t:'resize', cols, rows} | {t:'copy', d} | {t:'paste'}
(() => {
  'use strict';
  const host = window.chrome && window.chrome.webview;
  if (!host) return;
  const send = (m) => host.postMessage(m);
  const el = document.getElementById('term');
  let term = null;
  let fit = null;

  const fromBase64 = (s) => {
    const bin = atob(s);
    const bytes = new Uint8Array(bin.length);
    for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
    return bytes;
  };

  const applyBackground = (theme) => {
    if (theme && theme.background) document.body.style.background = theme.background;
  };

  const refit = () => {
    if (!fit) return;
    try { fit.fit(); } catch (_) { /* not visible yet */ }
  };

  const create = (m) => {
    if (term) return;
    applyBackground(m.theme);
    term = new Terminal({
      fontFamily: m.fontFamily,
      fontSize: m.fontSize,
      theme: m.theme,
      cursorBlink: true,
      scrollback: 5000,
      allowProposedApi: false,
    });
    fit = new FitAddon.FitAddon();
    term.loadAddon(fit);
    term.open(el);
    refit();

    term.onData((d) => send({ t: 'in', d }));
    term.onBinary((d) => send({ t: 'in', d }));
    term.onResize(({ cols, rows }) => send({ t: 'resize', cols, rows }));

    // Ctrl+Shift+C / Ctrl+Shift+V like most terminals; the host owns the clipboard.
    term.attachCustomKeyEventHandler((ev) => {
      if (ev.type !== 'keydown' || !ev.ctrlKey || !ev.shiftKey) return true;
      if (ev.code === 'KeyC') {
        if (term.hasSelection()) send({ t: 'copy', d: term.getSelection() });
        return false;
      }
      if (ev.code === 'KeyV') {
        send({ t: 'paste' });
        return false;
      }
      return true;
    });

    // Right click: copy the selection, or paste when nothing is selected (PuTTY style).
    document.addEventListener('contextmenu', (ev) => {
      ev.preventDefault();
      if (term.hasSelection()) {
        send({ t: 'copy', d: term.getSelection() });
        term.clearSelection();
      } else {
        send({ t: 'paste' });
      }
    });

    new ResizeObserver(refit).observe(el);
    term.focus();
    send({ t: 'ready', cols: term.cols, rows: term.rows });
  };

  host.addEventListener('message', (e) => {
    const m = e.data;
    if (!m || typeof m.t !== 'string') return;
    switch (m.t) {
      case 'init': create(m); break;
      case 'out': if (term) term.write(fromBase64(m.d)); break;
      case 'text': if (term) term.write(m.d); break;
      case 'paste': if (term) term.paste(m.d); break;
      case 'theme': if (term) { term.options.theme = m.theme; applyBackground(m.theme); } break;
      case 'focus': if (term) term.focus(); break;
    }
  });

  send({ t: 'loaded' });
})();
