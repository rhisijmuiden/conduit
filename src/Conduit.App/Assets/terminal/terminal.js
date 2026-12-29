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

  // Copied text can hide control characters; an ESC could end the shell's bracketed paste early and run the rest as a command.
  const printable = (s) => s.replace(/[\x00-\x08\x0b\x0c\x0e-\x1f\x7f-\x9f]/g, '');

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

    // Windows Terminal style; the host owns the clipboard.
    //   copy:  Ctrl+C with a selection (without one it stays the interrupt), Ctrl+Shift+C, Ctrl+Insert
    //   paste: Ctrl+V, Ctrl+Shift+V, Shift+Insert
    // keyCode follows the keyboard layout, code does not. preventDefault keeps the browser from pasting a second time.
    const KEY_C = 67, KEY_V = 86, KEY_INSERT = 45;
    let copyHeld = false;   // the key that copied is still down: its repeats must not interrupt
    term.attachCustomKeyEventHandler((ev) => {
      if (ev.type !== 'keydown' || ev.altKey || ev.metaKey) return true;
      const ctrl = ev.ctrlKey, shift = ev.shiftKey, key = ev.keyCode;
      if (!ev.repeat) copyHeld = false;
      if (ctrl && (key === KEY_C || (key === KEY_INSERT && !shift))) {
        if (term.hasSelection()) {
          send({ t: 'copy', d: term.getSelection() });
          term.clearSelection();   // the next Ctrl+C interrupts again
          copyHeld = true;
        } else if (key === KEY_C && !shift && !copyHeld) {
          return true;
        }
        ev.preventDefault();
        return false;
      }
      if ((ctrl && key === KEY_V) || (shift && !ctrl && key === KEY_INSERT)) {
        ev.preventDefault();
        if (!ev.repeat) send({ t: 'paste' });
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
      case 'paste': if (term) term.paste(printable(m.d)); break;
      case 'theme': if (term) { term.options.theme = m.theme; applyBackground(m.theme); } break;
      case 'focus': if (term) term.focus(); break;
    }
  });

  send({ t: 'loaded' });
})();
