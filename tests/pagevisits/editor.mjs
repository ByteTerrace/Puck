// Holds the editor of a page against what somebody does in it, in a Chrome that nobody sees, and says how long it takes:
//
//     node tests/pagevisits/editor.mjs <puckc> <folder of the page> [<chrome>] [<options of puckc> ...]
//
// [writes.js] has the steps, which run in the page. Here are those that only a browser can do, as the keys that it gets
// from its system, and input methods. Any browser can be held against the steps by hand: open the page, and in its
// console `(await import('<address of writes.js>')).writes(document.querySelector('puck-editor'), { tell: console.log })`.

import { readFileSync } from 'node:fs';
import { browse, source as field } from './chrome.mjs';

const [,, puckc, folder, ...options] = process.argv;
const given = options.length !== 0 && !options[0].startsWith('--') ? options.shift() : undefined;
const chrome = given ?? (process.platform === 'win32' ? 'C:/Program Files/Google/Chrome/Application/chrome.exe' : 'google-chrome');
const { home, command, connect, close, until, look } = browse({ puckc, folder, chrome, options, most: 90000 });

let failed = 0;
const holds = (what, is_so, got) => {
  console.log(`${is_so ? 'held' : 'FAIL'}  ${what}${is_so || got === undefined ? '' : `: ${JSON.stringify(got)}`}`);
  if (!is_so) failed++;
};
const steps = readFileSync(new URL('writes.js', import.meta.url), 'utf8').replaceAll(/^export /gm, '');
// Runs [code] in the page with the functions of [writes.js].
const among = code => look(`(async () => { ${steps}\n const editor = document.querySelector('puck-editor'); ${code} })()`);
const begin = async () => {
  await command('Page.navigate', { url: `${home}caller` });
  await until('the editor', () => look(`Boolean(${field}?.value)`));
};
const inside = selector => `document.querySelector('puck-editor').shadowRoot.querySelector('${selector}')`;

const large = readFileSync(new URL('../../src/compiler/checks/lifetimes.puck', import.meta.url), 'utf8');

try {
  await connect();
  // The window that Chrome opens by itself shows a few lines only.
  const window_of = async (width, height, mobile = false) => {
    await command('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: mobile ? 3 : 1, mobile });
    await command('Emulation.setTouchEmulationEnabled', mobile ? { enabled: true, maxTouchPoints: 5 } : { enabled: false });
    await begin();
  };
  await window_of(1280, 900);
  for (const one of await among('return await writes(editor)')) holds(one.what, one.is_so, one.got);

  // The palette floats over the code and leaves the rest of the editor interactive.
  await begin();
  await among(`editor.shadowRoot.querySelector('textarea').focus(); editor.tell('picker', 'commands');`);
  const palette = inside('.workspace > .palette');
  await until('the command palette opens', () => look(`Boolean(${palette})`));
  const box = await look(`${palette}.getBoundingClientRect().toJSON()`);
  const workspace = await look(`${inside('.workspace')}.getBoundingClientRect().toJSON()`);
  holds('commands are centered over the code', Math.abs(box.top + box.bottom - workspace.top - workspace.bottom) < 2);
  holds('commands do not block the editor', await look(`!${inside('dialog[open]')} && ${palette}.querySelector('input').matches(':focus')`));
  const inset = 4; // Inside the padding, clear of the command rows.
  for (const [x, stays] of [[box.left + inset, true], [box.left - inset, false]]) {
    for (const type of ['mousePressed', 'mouseReleased']) {
      await command('Input.dispatchMouseEvent', { type, x, y: box.top + box.height / 2, button: 'left', clickCount: 1 });
    }
    holds(stays ? 'inside padding keeps the palette open' : 'a click outside closes the palette',
      await look(`Boolean(${palette})`) === stays);
  }
  holds('dismissing the palette returns focus to the text', await look(`${field}.matches(':focus')`));

  // What the system writes into the field, as a key and as an input method do.
  await among(`editor.tell('show', '/worlds/trial/keys.puck', 'module Keys\\n', false); await new Promise(done => setTimeout(done, 100));
    editor.shadowRoot.querySelector('textarea').focus(); editor.shadowRoot.querySelector('textarea').setSelectionRange(11, 11);`);
  await command('Input.insertText', { text: 'x' });
  for (const type of ['keyDown', 'keyUp']) await command('Input.dispatchKeyEvent', { type, key: 'Enter', code: 'Enter', windowsVirtualKeyCode: 13, text: type === 'keyDown' ? '\r' : undefined });
  await command('Input.imeSetComposition', { text: 'に', selectionStart: 1, selectionEnd: 1 });
  await command('Input.insertText', { text: '日本' });
  const typed = await look(`${field}.value`);
  holds('keys and an input method write what they should', typed === 'module Keysx\n日本\n', typed);
  for (let k = 0; k < 4; k++) await command('Input.dispatchKeyEvent', { type: 'rawKeyDown', key: 'z', code: 'KeyZ', windowsVirtualKeyCode: 90, modifiers: process.platform === 'darwin' ? 4 : 2 });
  const undone = await look(`${field}.value`);
  holds('and the editor undoes it, and not the browser', undone === 'module Keys\n', undone);

  // The picture under the letters, and how long a large text takes, as on a desk and on a phone.
  for (const [name, width, height, mobile] of [['a desk', 1280, 900, false], ['a phone', 390, 844, true]]) {
    await window_of(width, height, mobile);
    const pace = await among(`return await paces(editor, ${JSON.stringify(large)})`);
    for (const [what, { own, drawn }] of Object.entries(pace).filter(([, one]) => one.own)) {
      console.log(`      ${name}, ${pace.lines} lines, ${what}: ${own.map(n => n.toFixed(1)).join(' to ')} ms, drawn after ${drawn.map(n => n.toFixed(1)).join(' to ')} ms`);
    }
    holds(`${name}: a letter in a text of ${pace.lines} lines is there within a picture of the screen`, pace.letter.own[0] < 16, pace.letter);
    const lies = await among('return lies_right(editor)');
    holds(`${name}: the colors lie under the letters`, lies.scrolls.every(by => by <= 1) && !lies.differs.length && !lies.lines && lies.edges.every(by => by === '0px'), lies);
    holds(`${name}: nothing makes the page itself wider than its window`, await look('document.documentElement.scrollWidth <= innerWidth'));
    const row = await look(`${inside('.touch')}.getBoundingClientRect().height`);
    holds(`${name}: the buttons for touch are ${mobile ? 'there' : 'not there'}`, mobile === row > 0, row);
  }

  // In a low window too, most of what the editor has is text.
  await window_of(800, 460);
  await among(`editor.tell('show', '/worlds/trial/low.puck', 'module Low\\n'.repeat(60), false); await new Promise(done => setTimeout(done, 100));`);
  const low = await among('return sight(editor)');
  holds('a low window shows some lines', low.lines >= 6, low);
} catch (error) {
  holds(`the visit came to its end`, false, String(error));
} finally {
  await close();
}
process.exit(failed ? 1 : 0);
