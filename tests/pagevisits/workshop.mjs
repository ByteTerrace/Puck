// node tests/pagevisits/workshop.mjs <puckc> <built site> <chrome>
import assert from 'node:assert/strict';
import { browse, source } from './chrome.mjs';

const [,, puckc, folder, chrome] = process.argv;
const { home, command, connect, close, until, look } = browse({ puckc, folder, chrome, options: [], most: 30000 });
const root = "document.querySelector('puck-editor').shadowRoot";
const dialog = `${root}.querySelector('dialog[open]')`;
const lineButton = `${root}.querySelector('.status-action[title="Go to a line"]')`;
try {
  await connect();
  await command('Emulation.setDeviceMetricsOverride', { width: 1641, height: 1261, deviceScaleFactor: 1, mobile: false });
  await command('Page.navigate', { url: new URL('/workshop.html?world=pinball', home).href });
  await until('the file browser', () => look(`Boolean(${source}?.value && document.querySelector('button.source[title$="/field.puck"]'))`));
  await look(`document.querySelector('button.source[title$="/field.puck"]').click()`);
  await until('Field', () => look(`${source}.value.includes('module Field')`));

  const before = await look(`${source}.selectionStart`);
  await look(`${lineButton}.click()`);
  const box = await look(`${dialog}.getBoundingClientRect().toJSON()`);
  for (const [x, stays] of [[box.left + 4, true], [box.left - 4, false]]) {
    for (const type of ['mousePressed', 'mouseReleased']) {
      await command('Input.dispatchMouseEvent', { type, x, y: box.top + box.height / 2, button: 'left', clickCount: 1 });
    }
    assert.equal(await look(`Boolean(${dialog})`), stays);
  }
  assert.equal(await look(`${source}.matches(':focus') && ${source}.selectionStart === ${before}`), true);
  console.log('Go to a line cancels on a backdrop click and preserves the caret');
} finally { await close(); }
