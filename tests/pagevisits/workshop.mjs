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
const jump = `${root}.querySelector('.jump-panel')`;
const lineButton = `${root}.querySelector('.status-action[title="Go to a line"]')`;
try {
  await connect();
  await command('Emulation.setDeviceMetricsOverride', { width: 1641, height: 1261, deviceScaleFactor: 1, mobile: false });
  await command('Page.navigate', { url: new URL('/workshop.html?world=pinball', home).href });
  await until('the file browser', () => look(`Boolean(${source}?.value && document.querySelector('button.source[title$="/field.puck"]'))`));
  const trigger = id => `document.querySelector('#${id} > button')`;
  const build = trigger('build'), feedback = "document.querySelector('#build [role=status]')";
  const buildBox = `${build}.getBoundingClientRect().toJSON()`;
  const resting = await look(buildBox);
  assert.equal(await look(`document.querySelector('.written #build > button')?.textContent`), 'Build');
  assert.equal(await look(`${build}.click(); ${feedback}.innerText`), 'Building…');
  await until('world build progress', () => look(`${build}.disabled && ${build}.textContent === 'Build' &&
    getComputedStyle(${feedback}, '::after').height === '2px' && ${feedback}.offsetWidth > 40`));
  assert.deepEqual(await look(buildBox), resting);
  await until('world build finished', () => look(`${build}.dataset.state === 'ready' && !${build}.disabled &&
    ${feedback}.innerText === 'Succeeded' && ${feedback}.offsetWidth > 0 &&
    getComputedStyle(${feedback}, '::before').content.includes('✓')`));
  assert.deepEqual(await look(buildBox), resting);
  assert.equal(await look("!!document.querySelector('button.step')"), true);
  console.log('Build shows progress and confirms a paused world started');
  const commands = "document.querySelector('#commands input[role=combobox]')";
  const results = "document.querySelector('#command-results:popover-open')";
  await look(`${commands}.focus()`);
  await until('commands below the header field', () => look(`(() => {
    const field = ${commands}.getBoundingClientRect(), box = ${results}?.getBoundingClientRect();
    return ${commands}.matches(':focus') && ${results}?.querySelector('[role=option]') &&
      box.top >= field.bottom && box.top < field.bottom + 10 && Math.abs(box.left - field.left) < 1;
  })()`));
  await command('Input.insertText', { text: 'go to file' });
  await until('filtered commands', () => look(`${results}?.querySelectorAll('[role=option]').length === 2 &&
    ${results}.querySelector('[aria-selected=true]')?.textContent === 'Go to fileCtrl+P'`));
  await look(`${results}.querySelector('[aria-selected=true]').click()`);
  const files = `${root}.querySelector('.palette')`;
  await until('file picker in the center', () => look(`(() => {
    const box = ${files}?.getBoundingClientRect(), code = ${root}.querySelector('.workspace').getBoundingClientRect();
    return !${results} && ${files}?.querySelector('input:focus') &&
      Math.abs(box.top + box.bottom - code.top - code.bottom) < 2 &&
      Math.abs(box.left + box.right - code.left - code.right) < 2;
  })()`));
  await look(`${files}.querySelector('.pick-close').click()`);
  console.log('The header filters commands and hands focus to Go to file');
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

  await look(`${lineButton}.click()`);
  const box = await look(`${root}.querySelector('.tools').getBoundingClientRect().toJSON()`);
  const top = await look(`${root}.querySelector('.workspace').getBoundingClientRect().top`);
  assert.ok(Math.abs(box.top - top) < 1);
  assert.equal(await look(`!!${root}.querySelector('dialog[open]')`), false);
  for (const [x, stays] of [[box.left + 4, true], [box.left - 4, false]]) {
    for (const type of ['mousePressed', 'mouseReleased']) {
      await command('Input.dispatchMouseEvent', { type, x, y: box.top + box.height / 2, button: 'left', clickCount: 1 });
    }
    assert.equal(await look(`Boolean(${jump})`), stays);
  }
  assert.equal(await look(`${source}.matches(':focus')`), true);
  console.log('Clicking through Go to a line places the caret in the editor');

  const afterClick = await look(`${source}.selectionStart`);
  await look(`${lineButton}.click()`);
  await command('Input.insertText', { text: '0' });
  assert.equal(await look(`Boolean(${jump}.querySelector('.invalid') && ${jump}.querySelector('.submit').disabled)`), true);
  await look(`${jump}.querySelector('form').requestSubmit()`);
  assert.equal(await look(`Boolean(${jump}) && ${source}.selectionStart === ${afterClick}`), true);
  await look(`${jump}.querySelector('input').select()`);
  await command('Input.insertText', { text: String(line) });
  await look(`${jump}.querySelector('form').requestSubmit()`);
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
  // Only an edit gives Build something to do there. It goes again at the end.
  const library = '/src/std/hashing/fnv.puck';
  await look(`document.querySelector('.files button.source[title="${library}"]').click()`);
  await until(library, () => look(`document.querySelector('.desk .current').textContent.includes('fnv') && ${source}.value.includes('module Fnv')`));
  await look(`${source}.focus(); ${source}.setSelectionRange(0, 0); document.dispatchEvent(new Event('selectionchange'))`);
  await command('Input.insertText', { text: ' ' });
  await until('an edit', () => look(`${source}.value.startsWith(' ')`));
  await look(`${build}.click()`);
  await until('a build', () => look(`${build}.dataset.state === 'building' && ${build}.textContent === 'Cancel'`));
  assert.equal(await look(`getComputedStyle(${feedback}, '::after').height`), '2px');
  await look(`${build}.click()`);
  await until('build cancelled', () => look(`${build}.textContent === 'Build' && ${build}.title.includes('Build cancelled')`));
  assert.equal(await look(`${feedback}.innerText`), 'Cancelled');
  assert.equal(await look(`document.querySelector('.compiler-tools button').hidden`), true);
  console.log('Cancelling a build leaves the workshop as it is');
  await look(`${source}.focus(); ${source}.setSelectionRange(1, 1); document.dispatchEvent(new Event('selectionchange'))`);
  for (const type of ['keyDown', 'keyUp']) await command('Input.dispatchKeyEvent', { type, key: 'Backspace', code: 'Backspace', windowsVirtualKeyCode: 8 });
  await until('no edit', () => look(`!${source}.value.startsWith(' ')`));

  const data = "document.querySelector('dialog[open]')";
  await command('Page.navigate', { url: new URL('/workshop.html?world=doom', home).href });
  await until('Doom data', () => look(`${data}?.querySelector('h2 code')?.textContent === 'doom'`));
  await until('Doom source', () => look(`!!document.querySelector('button.source[title="/worlds/doom/doom.puck"]')`));
  assert.equal(await look(`${data}.querySelector('input[type=file]').name`), 'wad');
  assert.equal(await look(`${data}.querySelector('details').open`), false);
  assert.equal(await look(`${data}.querySelector('.first').disabled`), true);
  assert.equal(await look(`${data}.querySelector('input[aria-label="Launch options text"]').hidden`), false);
  await look(`(() => {
    const input = ${data}.querySelector('input[aria-label="Launch options text"]');
    input.value = '-warp 1 3';
    input.dispatchEvent(new Event('input', { bubbles: true }));
  })()`);
  assert.equal(await look(`${data}.querySelector('.first').disabled`), true, 'launch options alone need a WAD');
  // Even without a WAD, Doom draws instructions at 35 Hz. A clear-only
  // submission at the first 60 Hz display step used to park it on black.
  await look(`(() => {
    const draw = GPURenderPassEncoder.prototype.draw;
    window.drewScene = false;
    GPURenderPassEncoder.prototype.draw = function(...args) {
      window.drewScene = true;
      return draw.apply(this, args);
    };
    document.querySelector('dialog[open] button.second').click();
  })()`);
  await until('paused Doom picture', () => look(`window.drewScene && !!document.querySelector('button.step') &&
    !!document.querySelector('#world .preview-status:empty')`));
  console.log('Doom draws its first scene without a manual step');
  for (const [world, width] of [['humblegamingbrick', 1641], ['humblegamingdeck', 390]]) {
    await command('Emulation.setDeviceMetricsOverride', { width, height: 740, deviceScaleFactor: 1, mobile: false });
    await command('Page.navigate', { url: new URL('/workshop.html?world=' + world, home).href });
    await until(world + ' data', () => look(`${data}?.querySelectorAll('input[type=file]').length === 4`));
    assert.equal(await look(`${data}.querySelector('h2 code').textContent`), world.replace('gaming', '-gaming-'));
    assert.equal(await look(`${data}.querySelector('input[type=file]').name`), 'cartridge');
    assert.equal(await look(`${data}.querySelector('.first').disabled`), true);
    assert.equal(await look(`${data}.querySelector('details').open`), false);
    assert.equal(await look(`${data}.scrollWidth <= ${data}.clientWidth && ${data}.offsetWidth < innerWidth`), true);
    await look(`(() => {
      const row = ${data}.querySelector('input[name=cartridge]').closest('.row');
      const items = new DataTransfer();
      items.items.add(new File(['test'], 'cartridge.bin'));
      row.dispatchEvent(new DragEvent('drop', { bubbles: true, dataTransfer: items }));
    })()`);
    assert.equal(await look(`${data}.querySelector('input[name=cartridge]').files[0].name`), 'cartridge.bin');
    assert.equal(await look(`${data}.querySelector('input[name=battery]').files.length`), 0);
    assert.equal(await look(`${data}.querySelector('.first').disabled`), false);
    assert.equal(await look(`${data}.querySelector('.data-file').textContent`), 'cartridge.bin');
    await look(`(() => {
      const row = ${data}.querySelector('input[name=cartridge]').closest('.row');
      row.querySelector('.data-undo').click();
      const mode = row.querySelector('select');
      mode.value = 'text';
      mode.dispatchEvent(new Event('change', { bubbles: true }));
      const input = row.querySelector('input[type=text]');
      if (!input.clientWidth) throw new Error('Missing text input');
      if (row.querySelector('.data-drop').clientWidth) throw new Error('File and text controls overlap');
      input.value = 'discard me';
      input.dispatchEvent(new Event('input', { bubbles: true }));
      window.answers = [];
      document.addEventListener('answer', event => window.answers.push(event.detail.is_yes));
    })()`);
    assert.equal(await look(`${data}.querySelector('input[name=cartridge]').files.length`), 0);
    if (world === 'humblegamingbrick') {
      for (const type of ['mousePressed', 'mouseReleased']) {
        await command('Input.dispatchMouseEvent', { type, x: 4, y: 4, button: 'left', clickCount: 1 });
      }
    } else {
      for (const type of ['keyDown', 'keyUp']) {
        await command('Input.dispatchKeyEvent', { type, key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27 });
      }
    }
    await until('the data prompt to close', () => look(`!${data} && Boolean(document.querySelector('button.data'))`));
    for (const close of ['button[aria-label="Close"]', 'button.second']) {
      await look(`document.querySelector('button.data').click()`);
      await until('data reopened', () => look(`Boolean(${data}?.querySelector('input[name=cartridge]'))`));
      assert.equal(await look(`[...${data}.querySelectorAll('input')].every(input => !input.value)`), true);
      await look(`${data}.querySelector('${close}').click()`);
      assert.equal(await look(`!${data}`), true);
    }
    assert.deepEqual(await look('window.answers'), [false, false, false]);
    console.log(world + ' dismisses and reopens World data without keeping unsubmitted inputs');
    const [field, value] = world === 'humblegamingbrick' ? ['model', 'dmg-b'] : ['region', 'pal'];
    const mode = `${data}.querySelector('input[name=${field}]').closest('.row').querySelector('select')`;
    await look(`document.querySelector('button.data').click(); ${data}.querySelector('summary').click()`);
    assert.equal(await look(`${mode}.closest('.row').querySelector('.data-drop').clientWidth`), 0);
    await look(`${mode}.value = '${value}'; ${mode}.dispatchEvent(new Event('change', { bubbles: true }))`);
    assert.equal(await look(`${data}.querySelector('.data-count').textContent`), '1 pending');
    await look(`${data}.querySelector('.first').click()`);
    // Check the value after a reload so an update to just the control cannot pass.
    await until('stored ' + field, () => look(`new Promise(resolve => {
      const open = indexedDB.open('puck', 1);
      open.onsuccess = () => {
        const data = open.result.transaction('files').objectStore('files').get('/out/run/${world}/data');
        data.onsuccess = () => {
          open.result.close();
          resolve(/^${field} [0-9a-f]{64}$/m.test(new TextDecoder().decode(data.result)));
        };
      };
    })`));
    await command('Page.reload');
    await until('reloaded ' + world, () => look(`!window.answers && Boolean(document.querySelector('button.data'))`));
    await look(`document.querySelector('button.data').click()`);
    assert.equal(await look(`${mode}.value`), value);
    assert.equal(await look(`${mode}.closest('.row').querySelector('.data-status').textContent`), 'Saved');
    await look(`${data}.querySelector('.second').click()`);
    console.log(world + ' remembers the applied ' + field);
  }
  // The window of a phone has no whole number of pixels, and the canvas has. The place must not follow the canvas.
  await command('Emulation.setDeviceMetricsOverride', { width: 411, height: 754, deviceScaleFactor: 2.625, mobile: true });
  await command('Page.navigate', { url: new URL('/play.html?play=pinball', home).href });
  await until('a picture', () => look(`document.querySelector('canvas')?.width > 411`));
  await look(`document.body.style.cssText = 'width:411.43px;height:753.52px'`);
  const high = `document.querySelector('canvas').getBoundingClientRect().height`;
  await until('the height of the page', () => look(`Math.abs(${high} - 753.52) < 1`));
  await look(`new Promise(done => { let n = 0; const next = () => ++n < 60 ? requestAnimationFrame(next) : done(); next(); })`);
  const grown = await look(high);
  assert.ok(Math.abs(grown - 753.52) < 1, `the canvas stays as high as its page, and is ${grown}`);
  console.log('The canvas of a game keeps the size of its page');

  await command('Emulation.setTouchEmulationEnabled', { enabled: true });
  await command('Page.navigate', { url: new URL('/?world=pinball', home).href });
  const editCode = "document.querySelector('#editing button')";
  const reading = `${source}?.readOnly && ${source}.inputMode === 'none' && ${editCode}?.textContent === 'Edit'`;
  await until('touch browsing', () => look(`location.pathname === '/' && ${reading} && ${editCode}.offsetWidth`));
  const tap = await look(`(() => {
    const box = ${source}.getBoundingClientRect();
    return { x: box.left + 48, y: box.top + 12 };
  })()`);
  await command('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [tap] });
  await command('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
  await until('caret on a read-only line', () => look(`${reading} && ${source}.selectionStart > 0`));
  const caret = await look(`${source}.selectionStart`);
  await look(`${editCode}.click()`);
  assert.equal(await look(`!${source}.readOnly && ${source}.inputMode !== 'none' &&
    ${root}.activeElement === ${source} && ${source}.selectionStart === ${caret} && ${editCode}.textContent === 'Done'`), true);
  await look(`${editCode}.click()`);
  assert.equal(await look(`${reading} && ${root}.activeElement !== ${source}`), true);
  await look(`${editCode}.click(); document.querySelector('button.source[title$="/table.puck"]').click()`);
  await until('browsing the next file', () => look(`${reading} && ${source}.value.includes('module Table')`));
  await command('Emulation.setTouchEmulationEnabled', { enabled: false });
  console.log('Touch users can select code, edit at the caret and return to reading');

  await command('Emulation.setDeviceMetricsOverride', { width: 1641, height: 900, deviceScaleFactor: 1, mobile: false });
  await command('Page.navigate', { url: new URL('/workshop.html?world=pinball', home).href });
  await until('the list of worlds', () => look(`document.querySelector('.world-button')?.click() ||
    Boolean(document.querySelector('#workshop-menu button.world'))`));
  assert.deepEqual(await look(`[...document.querySelectorAll('#workshop-menu button.world')].map(one => one.textContent)`),
    ['doom', 'humble-gaming-brick', 'humble-gaming-deck', 'pinball']);
  assert.equal(await look("document.querySelector('#workshop-menu button.world[aria-current]')?.textContent"), 'pinball');
  console.log('The picker sorts world titles alphabetically and marks the current world');
  // Reproduce a file restored by Undo alongside a real edit. Only the duplicate
  // should disappear after the saved program and the sources agree again.
  const records = write => look(`(async () => {
    const { unpack, sameSource } = await import(new URL('system.js', location.href));
    const { loadBundle } = await import(new URL('panel.js', location.href));
    const files = window.originals ??= unpack(await loadBundle('code/pinball'));
    const same = '/worlds/pinball/field.puck', changed = '/worlds/pinball/lantern.puck';
    const original = files.get(same), edit = new Uint8Array([...files.get(changed), 10]);
    return new Promise((resolve, reject) => {
      const open = indexedDB.open('puck', 1);
      open.onerror = () => reject(open.error);
      open.onsuccess = () => {
        const tx = open.result.transaction('files', '${write ? "readwrite" : "readonly"}');
        const store = tx.objectStore('files');
        if (${write}) { store.put(original, same); store.put(edit, changed); }
        const a = store.get(same), b = store.get(changed);
        tx.onabort = () => reject(tx.error);
        tx.oncomplete = () => {
          open.result.close();
          resolve([!!a.result, !!b.result && sameSource(edit, b.result)]);
        };
      };
    });
  })()`);
  assert.deepEqual(await records(true), [true, true]);
  await command('Page.reload');
  await until('Pinball rebuild', () => look("document.querySelector('#world .preview-status')?.innerText === 'Building game…'"));
  await until('Pinball picture', () => look("!!document.querySelector('#world .preview-status:empty')"));
  await until('duplicate retired', async () => !(await records(false))[0]);
  assert.deepEqual(await records(false), [false, true]);
  console.log('Pinball keeps the changed file and drops the duplicate after rebuilding');
  // Refuse the player's allocation after the UI has loaded. The Console is
  // hidden by default, so the recovery instructions must appear in the pane.
  await command('Page.navigate', { url: new URL('/workshop.html?world=doom', home).href });
  await until('Doom data before memory failure', () => look(`!!${data}?.querySelector('input[name=wad]')`));
  await look(`(() => {
    const Memory = WebAssembly.Memory;
    WebAssembly.Memory = class extends Memory {
      constructor(options) {
        WebAssembly.Memory = Memory;
        throw new RangeError('WebAssembly.Memory(): could not allocate memory');
      }
    };
    document.querySelector('dialog[open] button.second').click();
  })()`);
  await until('memory recovery instructions', () => look(
    "document.querySelector('#world .preview-status')?.innerText.includes('reopen the game in a new tab')"));
} finally { await close(); }
