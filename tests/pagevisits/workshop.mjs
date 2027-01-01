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
  const trigger = id => `document.querySelector('#${id} > button')`;
  for (const id of ['build', 'export', 'layout', 'help', 'settings']) {
    const button = trigger(id), menu = `${button}.popoverTargetElement`;
    assert.equal(await look(`getComputedStyle(${button}).backgroundColor`),
      await look(`getComputedStyle(${trigger('build')}).backgroundColor`), id + ' has the same resting state as Build');
    await look(`${button}.click()`);
    await until(id + ' panel', () => look(`${menu}.matches(':popover-open') && ${menu}.querySelector('h2')?.textContent.toLowerCase() === '${id}'`));
    await look(`${menu}.querySelector('.sheet-close').click()`);
    await until(id + ' closed', () => look(`!${menu}.matches(':popover-open')`));
  }
  console.log('Each toolbar button opens a named panel with a working close control');
  await look(`document.querySelector('button.source[title$="/field.puck"]').click()`);
  await until('Field', () => look(`${source}.value.includes('module Field')`));
  const line = await look(`${source}.value.split('\\n').findIndex(row => row.includes('Returns [v],') && row.includes('[most]')) + 1`);
  assert.ok(line > 0, 'the comment on limited is present');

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

  await look(`${lineButton}.click()`);
  await command('Input.insertText', { text: '0' });
  assert.equal(await look(`Boolean(${dialog}.querySelector('.invalid') && ${dialog}.querySelector('.submit').disabled)`), true);
  await look(`${dialog}.querySelector('form').requestSubmit()`);
  assert.equal(await look(`Boolean(${dialog}) && ${source}.selectionStart === ${before}`), true);
  await look(`${dialog}.querySelector('input').select()`);
  await command('Input.insertText', { text: String(line) });
  await look(`${dialog}.querySelector('form').requestSubmit()`);
  await until('the comment in view', () => look(`${source}.value.slice(${source}.selectionStart).startsWith('/// Returns [v]')`));
  for (const [name, declaration] of [['v', 'v: fixed64x2'], ['most', 'most: fixed64 in 0..=32']]) {
    const link = `[...${root}.querySelectorAll('.link')].find(node => node.textContent === '${name}')`;
    const point = await until(`[${name}]`, () => look(`${link}?.getBoundingClientRect().toJSON()`));
    await command('Input.dispatchMouseEvent', { type: 'mouseMoved', x: point.left + point.width / 2, y: point.top + point.height / 2 });
    await until(declaration, () => look(`${root}.querySelector('.info-code')?.textContent === '${declaration}'`));
    assert.equal(await look(`${link}.getBoundingClientRect().left`), point.left, 'the link stayed under the pointer');
    assert.equal(await look(`${root}.querySelector('.info-origin').textContent`), 'Field.limited');
    console.log(`[${name}] shows ${declaration} in Field.limited`);
  }
} finally { await close(); }
