// Runs the real VNC page (Assets/vnc) in Chromium against real Xtigervnc servers: NODE_PATH=<node_modules with playwright> node tests/vnc-page/vnc-page-test.cjs [screenshot folder]   (Linux; needs Xtigervnc, xterm, vncpasswd; uses displays :80-:82)
'use strict';
const { chromium } = require('playwright');
const { spawn, execFileSync } = require('child_process');
const fs = require('fs');
const net = require('net');
const os = require('os');
const path = require('path');

const ASSETS = path.join(__dirname, '../../src/Conduit.App/Assets/vnc');
const ORIGIN = 'https://conduit.vnc';
const TYPES = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css' };
const THEME = { background: '#070A0D', thumb: '#2A3340', thumbHover: '#8B97A7' };
const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'conduit-vnc-'));
const shots = process.argv[2] || tmp;
const children = [];
let failures = 0;

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const check = (name, ok, extra = '') => {
  if (!ok) failures++;
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok || !extra ? '' : ` (${extra})`}`);
};
const until = async (test, ms = 8000) => {
  for (const end = Date.now() + ms; Date.now() < end; await sleep(50)) if (await test()) return true;
  return false;
};
const read = (name) => { try { return fs.readFileSync(path.join(tmp, name), 'latin1'); } catch { return ''; } };
const run = (cmd, args, env) => {
  const child = spawn(cmd, args, { stdio: 'ignore', env: { ...process.env, ...env } });
  children.push(child);
  return child;
};

const startServer = async (display, args) => {
  const port = 5900 + display;
  run('Xtigervnc', [`:${display}`, '-localhost', '-rfbport', String(port), '-geometry', '1280x800', '-depth', '24', ...args]);
  const up = () => new Promise((resolve) => {
    const s = net.connect(port, '127.0.0.1', () => { s.destroy(); resolve(true); }).on('error', () => resolve(false));
  });
  if (!await until(up)) throw new Error(`Xtigervnc :${display} did not start`);
  return port;
};

/** One page with a window.chrome.webview stub, bridged to a TCP socket: what VncSessionView does in C#. */
const openSession = async (browser, port, { viewport = { width: 1000, height: 600 }, init = {}, credentials } = {}) => {
  const page = await browser.newPage({ viewport });
  const s = { page, seen: [], console: [], unacked: 0, sent: 0, requests: [] };
  page.on('console', (m) => { if (m.type() === 'error' || /Content Security/i.test(m.text())) s.console.push(m.text()); });
  page.on('pageerror', (e) => s.console.push(String(e)));
  await page.route('**/*', (route) => {
    const url = new URL(route.request().url());
    s.requests.push(url.href);
    const file = path.join(ASSETS, url.pathname);
    if (url.origin !== ORIGIN || !fs.existsSync(file)) return route.fulfill({ status: 404, body: '' });
    return route.fulfill({ status: 200, contentType: `${TYPES[path.extname(file)]}; charset=utf-8`, body: fs.readFileSync(file) });
  });
  s.post = (m) => page.evaluate((x) => window.__deliver(x), m).catch(() => {});
  const socket = net.connect(port, '127.0.0.1');
  s.socket = socket;
  await page.exposeFunction('__post', (m) => {
    if (m.t !== 'tx' && m.t !== 'ack') s.seen.push(m);
    if (m.t === 'loaded') {
      s.post({ t: 'init', viewOnly: false, scale: true, label: 'Remote screen', theme: THEME, ...init });
      socket.on('data', (d) => { s.unacked += d.length; s.sent += d.length; s.post({ t: 'rx', d: d.toString('base64') }); });
      socket.on('end', () => s.post({ t: 'close' }));
      socket.on('error', () => {});
    }
    if (m.t === 'tx') socket.write(Buffer.from(m.d, 'base64'));
    if (m.t === 'ack') s.unacked -= m.n;
    if (m.t === 'verifyServer') s.post({ t: 'approve' });
    if (m.t === 'needCredentials' && credentials) s.post({ t: 'credentials', ...credentials });
  });
  await page.addInitScript(() => {
    const handlers = [];
    window.chrome = window.chrome || {};
    window.chrome.webview = { postMessage: (m) => window.__post(m), addEventListener: (_, h) => handlers.push(h) };
    window.__deliver = (data) => handlers.forEach((h) => h({ data }));
  });
  s.has = (t) => s.seen.find((m) => m.t === t);
  s.canvas = () => page.evaluate(() => {
    const c = document.querySelector('#screen canvas');
    const r = c.getBoundingClientRect();
    return { w: c.width, h: c.height, cssW: r.width, cssH: r.height, x: r.x, y: r.y, focused: document.activeElement === c,
             scrolls: c.parentElement.scrollWidth > c.parentElement.clientWidth };
  });
  s.close = async () => { socket.destroy(); await page.close(); };
  await page.goto(`${ORIGIN}/vnc.html`);
  return s;
};

const typeLine = async (s, line) => { await s.page.keyboard.type(line, { delay: 4 }); await s.page.keyboard.press('Enter'); };

const mainScenario = async (browser) => {
  const port = await startServer(80, ['-SecurityTypes', 'None']);
  run('xterm', ['-geometry', '205x60+0+0', '-bg', '#102030', '-fg', '#e0e0e0', '-e', 'bash', '--norc'], { DISPLAY: ':80', PS1: '$ ', LC_ALL: 'C.UTF-8' });
  await sleep(800);
  const s = await openSession(browser, port);
  check('connects', await until(() => s.has('connected')));

  const painted = () => s.page.evaluate(() => {
    const c = document.querySelector('#screen canvas');
    const [r, g, b] = c.getContext('2d').getImageData(400, 400, 1, 1).data;
    return r === 0x10 && g === 0x20 && b === 0x30;
  });
  check('screen renders the xterm background', await until(painted));

  let c = await s.canvas();
  check('fit: 1280x800 scaled into 1000x600', c.w === 1280 && Math.abs(c.cssH - 600) < 1 && Math.abs(c.cssW - 960) < 1, JSON.stringify(c));
  await s.page.setViewportSize({ width: 700, height: 600 });
  check('fit: follows a resize', await until(async () => Math.abs((await s.canvas()).cssW - 700) < 1));
  await s.page.setViewportSize({ width: 1000, height: 600 });
  await s.post({ t: 'set', scale: false });
  check('actual size: 1280 wide with scrollbars', await until(async () => { c = await s.canvas(); return c.cssW === 1280 && c.scrolls; }), JSON.stringify(c));
  await s.page.screenshot({ path: path.join(shots, 'vnc-actual-size.png') });
  await s.post({ t: 'set', scale: true });
  await until(async () => (await s.canvas()).cssW < 1000);

  // Keyboard: focus comes from the host message, not from a click.
  await s.page.mouse.move(500, 300);
  await s.post({ t: 'focus' });
  check('focus message focuses the canvas', await until(async () => (await s.canvas()).focused));
  await typeLine(s, `echo "Typed: A-z_0-9 @#" > ${tmp}/typed`);
  check('typed text reaches the xterm', await until(() => read('typed') === 'Typed: A-z_0-9 @#\n'), read('typed'));

  // Mouse: xterm reports presses as ESC [ M <button + 32> <col + 32> <row + 32>.
  await typeLine(s, `printf '\\033[?1000h'; stty raw -echo; timeout 4 cat > ${tmp}/mouse; stty sane; printf '\\033[?1000l'; echo done > ${tmp}/mousedone`);
  await sleep(500);
  await s.page.mouse.click(500, 300);
  await s.page.mouse.click(500, 300, { button: 'right' });
  await s.page.mouse.wheel(0, 120);
  await until(() => read('mousedone'));
  check('left click arrives', read('mouse').includes('\x1b[M '));
  check('right click arrives', read('mouse').includes('\x1b[M"'));
  check('wheel arrives', read('mouse').includes('\x1b[Ma'), JSON.stringify(read('mouse')));

  // Clipboard: server -> page (select a word in xterm), page -> server (Shift+Insert; the key waits for the text).
  await typeLine(s, 'clear; echo; echo RemoteClipboardWord');
  await sleep(400);
  const cell = await s.canvas();
  const k = cell.cssW / cell.w;
  await s.page.mouse.dblclick(cell.x + 40 * k, cell.y + 21 * k);
  check('clipboard from the server', await until(() => s.seen.some((m) => m.t === 'clipboard' && m.d === 'RemoteClipboardWord')),
    JSON.stringify(s.seen.filter((m) => m.t === 'clipboard')));
  check('nothing asks for the local clipboard before a paste', !s.has('paste'));
  await s.page.keyboard.type(`echo "`, { delay: 4 });
  await s.page.keyboard.press('Shift+Insert');   // released before the host answers
  check('paste key asks the host for the text', await until(() => s.has('paste')));
  await s.post({ t: 'paste', d: 'local \u20ac tekst' });
  await sleep(500);
  await typeLine(s, `" > ${tmp}/pasted`);
  await until(() => read('pasted'));
  check('clipboard to the server', Buffer.from(read('pasted'), 'latin1').toString('utf8') === 'local \u20ac tekst\n', JSON.stringify(read('pasted')));

  // Leaving the tab with Ctrl+Tab makes the screen view only while Ctrl is down: the server must hear that it went up.
  await s.page.keyboard.down('Control');
  await sleep(200);
  const plainWrite = s.socket.write.bind(s.socket);
  const out = [];
  s.socket.write = (b) => { out.push(b); return plainWrite(b); };
  await s.post({ t: 'set', viewOnly: true });
  const ctrlUp = [[4, 0, 0, 0, 0, 0, 0xFF, 0xE3], [255, 0, 0, 0, 0, 0, 0xFF, 0xE3]].map((k) => Buffer.from(k));
  check('view only releases a held key first', await until(() => ctrlUp.some((k) => Buffer.concat(out).includes(k)), 2000), Buffer.concat(out).toString('hex'));
  await s.page.keyboard.up('Control');
  s.socket.write = plainWrite;

  // View only: nothing goes out, not even Ctrl+Alt+Del or the clipboard.
  await sleep(200);
  let sentBytes = 0;
  const write = s.socket.write.bind(s.socket);
  const types = [];
  s.socket.write = (b) => { sentBytes += b.length; types.push(b[0]); return write(b); };
  await typeLine(s, `echo no > ${tmp}/viewonly`);
  await s.page.mouse.click(300, 200);
  await s.post({ t: 'cad' });
  await s.page.keyboard.press('Control+v');
  await s.post({ t: 'paste', d: 'secret' });
  await sleep(700);
  check('view only blocks keys, mouse, Ctrl+Alt+Del and clipboard', read('viewonly') === '' && !types.some((t) => t === 4 || t === 5 || t === 6 || t === 255), types.join());
  await s.post({ t: 'set', viewOnly: false });
  await s.post({ t: 'focus' });
  await s.post({ t: 'cad' });
  check('Ctrl+Alt+Del is sent again after view only', await until(() => types.some((t) => t === 4 || t === 255)));
  await s.page.keyboard.press('Control+c');   // whatever Ctrl+Alt+Del left on the command line
  await typeLine(s, `echo yes > ${tmp}/viewonly`);
  check('typing works again', await until(() => read('viewonly') === 'yes\n'));

  await typeLine(s, 'clear; ls -la /usr/bin | head -40');
  await sleep(500);
  await s.page.screenshot({ path: path.join(shots, 'vnc-fit.png') });
  check('every received byte was acknowledged', await until(() => s.unacked === 0), String(s.unacked));
  check('nothing requested outside the origin', s.requests.every((u) => u.startsWith(`${ORIGIN}/`)));
  check('no console or CSP errors', s.console.length === 0, s.console.join(' | '));

  s.socket.end();
  await s.post({ t: 'close' });
  check('close ends the session cleanly', await until(() => s.has('disconnected')) && s.has('disconnected').clean);
  await s.close();
};

const passwordScenario = async (browser, display, types, extra, label) => {
  const pw = path.join(tmp, 'passwd');
  if (!fs.existsSync(pw)) fs.writeFileSync(pw, execFileSync('vncpasswd', ['-f'], { input: 'geheim12\n' }));
  const port = await startServer(display, ['-SecurityTypes', types, '-PasswordFile', pw, ...extra]);
  const good = await openSession(browser, port, { credentials: { password: 'geheim12' } });
  check(`${label}: password sign-in`, await until(() => good.has('connected')) && good.has('needCredentials').types.join() === 'password', JSON.stringify([good.seen, good.console]));
  if (types === 'RA2ne') check(`${label}: server key offered for checking`, !!good.has('verifyServer')?.key);
  check(`${label}: no console or CSP errors`, good.console.length === 0, good.console.join(' | '));
  await good.close();
  const bad = await openSession(browser, port, { credentials: { password: 'fout' } });
  check(`${label}: wrong password reported`, await until(() => bad.has('disconnected')) && !!bad.has('securityFailure') && !bad.has('disconnected').clean,
    JSON.stringify(bad.seen));
  await bad.close();
};

(async () => {
  const browser = await chromium.launch();
  try {
    const key = path.join(tmp, 'rsa.pem');
    execFileSync('openssl', ['genrsa', '-traditional', '-out', key, '2048'], { stdio: 'ignore' });
    const results = await Promise.allSettled([
      mainScenario(browser),
      passwordScenario(browser, 81, 'VncAuth', [], 'VNC password'),
      passwordScenario(browser, 82, 'RA2ne', ['-RSAKey', key, '-RequireUsername=0'], 'RA2ne'),
    ]);
    for (const r of results) if (r.status === 'rejected') check(String(r.reason && r.reason.stack), false);
  } finally {
    await browser.close();
    for (const c of children) c.kill();
  }
  if (!failures && shots !== tmp) fs.rmSync(tmp, { recursive: true, force: true });
  console.log(failures ? `${failures} failure(s); files in ${tmp}` : `all passed; screenshots in ${shots}`);
  process.exit(failures ? 1 : 0);
})();
