// node tests/pagevisits/workshop.mjs <puckc> <built site> <chrome>
import assert from 'node:assert/strict';
import { mock } from 'node:test';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { browse, source } from './chrome.mjs';

const [,, puckc, folder, chrome] = process.argv;
const { Program, Files } = await import(pathToFileURL(resolve(folder, 'system.js')));
const preview = new Program(new Files(), []);
let now = 100;
mock.method(performance, 'now', () => now);
mock.method(globalThis, 'setTimeout', (_, delay) => delay);
try {
  const wait = { until: 200 };
  preview.waits.set(0, [wait]);
  preview.speed(0.5);
  assert.equal(wait.timer, 200);
  now += 20;
  assert.equal(preview.clock(), 110);
  preview.hold(true);
  now += 100;
  preview.speed(2);
  assert.equal(preview.clock(), 110);
  preview.step(16);
  assert.equal(preview.clock(), 126);
  preview.hold(false);
  assert.equal(wait.timer, 37);
  now += 10;
  assert.equal(preview.clock(), 146);
  assert.throws(() => preview.speed(0), RangeError);
} finally { mock.restoreAll(); }
console.log('Preview speed preserves time and rescales waits without scaling a paused step');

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
  assert.equal(await look(`document.querySelector('.written #build > button')?.textContent`), 'Build');
  assert.deepEqual(await look(`[...document.querySelectorAll('.bar > div[id]')].map(e => e.id).slice(-4)`),
    ['export', 'layout', 'settings', 'help']);
  for (const id of ['export', 'layout', 'settings', 'help']) {
    const button = trigger(id), menu = `${button}.popoverTargetElement`;
    assert.equal(await look(`getComputedStyle(${button}).backgroundColor`),
      await look(`getComputedStyle(${trigger('layout')}).backgroundColor`), id + ' has the same resting state as Layout');
    await look(`${button}.click()`);
    await until(id + ' panel', () => look(`${menu}.matches(':popover-open') && ${menu}.querySelector('h2')?.textContent.toLowerCase() === '${id}'`));
    if (id === 'export') {
      assert.deepEqual(await look(`[...${menu}.querySelectorAll('.export-targets button')].map(b => b.textContent)`),
        ['Source', 'Linux', 'UEFI', 'Web', 'Windows']);
      assert.equal(await look(`${menu}.querySelector('.export-targets [aria-pressed=true]').textContent`), 'Source');
      assert.equal(await look(`${menu}.querySelector('.first').textContent`), 'Download source ZIP');
      assert.equal(await look(`${menu}.textContent.includes('Save ZIP')`), false);
      await look(`${menu}.querySelector('.for-web').click()`);
      assert.equal(await look(`${menu}.querySelector('.first').textContent`), 'Build web ZIP');
      await look(`${menu}.querySelector('.for-windows').click()`);
      assert.equal(await look(`${menu}.querySelector('.first').textContent`), 'Build Windows ZIP');
    }
    await look(`${menu}.querySelector('.sheet-close').click()`);
    await until(id + ' closed', () => look(`!${menu}.matches(':popover-open')`));
  }
  console.log('Each toolbar button opens a named panel with a working close control');
  const speed = trigger('speed');
  await look(`${speed}.click(); document.querySelector('#speed [popover] button').click()`);
  assert.equal(await look(`${speed}.textContent`), '0.25×');
  await look(`${speed}.click(); document.querySelector('#custom-rate').value = '0'; document.querySelector('#speed form').requestSubmit()`);
  assert.equal(await look(`${speed}.textContent`), '0.25×');
  await look(`document.querySelector('#custom-rate').value = '0.75'; document.querySelector('#speed form').requestSubmit()`);
  assert.equal(await look(`${speed}.textContent`), '0.75×');
  assert.equal(await look(`Boolean(document.querySelector('button.step'))`), true);
  console.log('Preset and custom speeds leave Step available and reject zero');
  const map = `${root}.querySelector('.map-sheet')`;
  const hit = await until('the minimap', () => look(`(() => {
    const sheet = ${map}, sight = ${root}.querySelector('.map-sight');
    if (!sight?.clientHeight) return;
    const rowHeight = sight.getBoundingClientRect().height / Number(sight.dataset.at.split(' ')[4]);
    const box = sheet.getBoundingClientRect();
    return { x: box.left + 8, y: box.top + 60.5 * rowHeight, cursor: getComputedStyle(sheet).cursor };
  })()`));
  assert.equal(hit.cursor, 'pointer');
  for (const type of ['mousePressed', 'mouseReleased']) {
    await command('Input.dispatchMouseEvent', { type, x: hit.x, y: hit.y, button: 'left', clickCount: 1 });
  }
  await until('the exact line under the pointer', () => look(`${source}.value.slice(0, ${source}.selectionStart).split('\\n').length === 61`));
  console.log('Minimap row 61 places the caret on line 61');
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
  await look(`(() => {
    const scope = document.querySelector('select.scope');
    scope.value = 'std';
    scope.dispatchEvent(new Event('change', { bubbles: true }));
  })()`);
  await until('standard library', () => look(`Boolean(document.querySelector('.files button.source[title*="/src/std/"]'))`));
  const build = trigger('build');
  await look(`${build}.click()`);
  await until('compiler worker', () => look(`${build}.dataset.state === 'building' && ${build}.textContent === 'Cancel'`));
  await look(`${build}.click()`);
  await until('build cancelled', () => look(`${build}.textContent === 'Build' && ${build}.title.includes('Build cancelled')`));
  assert.equal(await look(`document.querySelector('.compiler-tools button').hidden`), true);
  console.log('Cancelling a compiler build leaves the bundled compiler active');

  // The window of a phone has no whole number of pixels, and the canvas has. The place must not follow the canvas.
  await command('Emulation.setDeviceMetricsOverride', { width: 411, height: 754, deviceScaleFactor: 2.625, mobile: true });
  await command('Page.navigate', { url: new URL('/play.html?play=court', home).href });
  await until('a picture', () => look(`document.querySelector('canvas')?.width > 411`));
  await look(`document.body.style.cssText = 'width:411.43px;height:753.52px'`);
  const high = `document.querySelector('canvas').getBoundingClientRect().height`;
  await until('the height of the page', () => look(`Math.abs(${high} - 753.52) < 1`));
  await look(`new Promise(done => { let n = 0; const next = () => ++n < 60 ? requestAnimationFrame(next) : done(); next(); })`);
  const grown = await look(high);
  assert.ok(Math.abs(grown - 753.52) < 1, `the canvas stays as high as its page, and is ${grown}`);
  console.log('The canvas of a game keeps the size of its page');
} finally { await close(); }
