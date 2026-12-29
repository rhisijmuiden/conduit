// Runs the real SSH terminal page (Assets/terminal) in Chromium and checks copy and paste: NODE_PATH=<node_modules with playwright> node tests/terminal-page/terminal-page-test.cjs
'use strict';
const { chromium } = require('playwright');
const fs = require('fs');
const path = require('path');

const ASSETS = path.join(__dirname, '../../src/Conduit.App/Assets/terminal');
const ORIGIN = 'https://conduit.terminal';
const TYPES = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css' };
let failures = 0;
const check = (name, actual, expected) => {
  const ok = JSON.stringify(actual) === JSON.stringify(expected);
  if (!ok) failures++;
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok ? '' : ` (got ${JSON.stringify(actual)}, expected ${JSON.stringify(expected)})`}`);
};

(async () => {
  const browser = await chromium.launch();
  const context = await browser.newContext({ viewport: { width: 900, height: 400 } });
  await context.grantPermissions(['clipboard-read', 'clipboard-write']);
  const page = await context.newPage();
  await page.route('**/*', (route) => {
    const url = new URL(route.request().url());
    const file = path.join(ASSETS, url.pathname);
    if (url.origin !== ORIGIN || !fs.existsSync(file)) return route.fulfill({ status: 404, body: '' });
    return route.fulfill({ status: 200, contentType: `${TYPES[path.extname(file)]}; charset=utf-8`, body: fs.readFileSync(file) });
  });
  // Stands in for TerminalWebView: answers a paste request with the text of the "Windows clipboard".
  await page.addInitScript(() => {
    const listeners = [];
    window.seen = [];
    window.deliver = (m) => listeners.forEach((l) => l({ data: m }));
    window.chrome = window.chrome || {};
    window.chrome.webview = {
      addEventListener: (_, l) => listeners.push(l),
      postMessage: (m) => {
        window.seen.push(m);
        if (m.t === 'paste') setTimeout(() => window.deliver({ t: 'paste', d: window.hostText || 'host text' }), 0);
      },
    };
  });
  await page.goto(`${ORIGIN}/terminal.html`);
  await page.evaluate(() => window.deliver({ t: 'init', fontFamily: 'monospace', fontSize: 14, theme: {} }));
  await page.evaluate(() => window.deliver({ t: 'text', d: 'RemoteWord rest\r\n$ ' }));
  // If the browser pasted by itself, this text would show up.
  await page.evaluate(() => navigator.clipboard.writeText('browser text'));

  const messages = async () => {
    await page.waitForTimeout(150);
    return page.evaluate(() => window.seen.splice(0).filter((m) => ['in', 'copy', 'paste'].includes(m.t)));
  };
  const press = async (keys) => { await page.keyboard.press(keys); return messages(); };
  const box = await page.locator('.xterm-screen').boundingBox();
  const selectWord = () => page.mouse.dblclick(box.x + 30, box.y + 8);
  const pasted = [{ t: 'paste' }, { t: 'in', d: 'host text' }];
  const copied = [{ t: 'copy', d: 'RemoteWord' }];
  await messages();

  for (const keys of ['Control+KeyV', 'Control+Shift+KeyV', 'Shift+Insert'])
    check(`${keys} pastes once`, await press(keys), pasted);
  await page.mouse.click(box.x + 300, box.y + 100, { button: 'right' });
  check('right click pastes', await messages(), pasted);

  for (const keys of ['Control+KeyC', 'Control+Shift+KeyC', 'Control+Insert']) {
    await selectWord();
    check(`${keys} copies the selection`, await press(keys), copied);
  }
  await selectWord();
  await page.mouse.click(box.x + 30, box.y + 8, { button: 'right' });
  check('right click copies the selection', await messages(), copied);

  await selectWord();
  await page.keyboard.down('Control');
  for (let i = 0; i < 3; i++) await page.keyboard.down('KeyC');   // held: repeats
  await page.keyboard.up('KeyC');
  await page.keyboard.up('Control');
  check('holding Ctrl+C copies and does not interrupt', await messages(), copied);

  // Hidden control characters must not end a bracketed paste.
  await page.evaluate(() => { window.hostText = 'a\x1b[201~b\x9b201~\x03\r\nc\td \u20ac'; window.deliver({ t: 'text', d: '\x1b[?2004h' }); });
  check('control characters are left out of a paste', (await press('Control+KeyV')).pop(), { t: 'in', d: '\x1b[200~a[201~b201~\rc\td \u20ac\x1b[201~' });

  check('Ctrl+C without a selection interrupts', await press('Control+KeyC'), [{ t: 'in', d: '\x03' }]);
  check('Ctrl+Shift+C without a selection does nothing', await press('Control+Shift+KeyC'), []);
  check('other Ctrl keys reach the server', await press('Control+KeyD'), [{ t: 'in', d: '\x04' }]);
  check('typing reaches the server', await press('v'), [{ t: 'in', d: 'v' }]);

  await browser.close();
  console.log(failures ? `${failures} failed` : 'all passed');
  process.exit(failures ? 1 : 0);
})();
