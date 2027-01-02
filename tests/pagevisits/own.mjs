// node tests/pagevisits/own.mjs <puckc> <built site> <chrome> [compiler]
// Changes the workshop in the workshop, builds it there and goes on in what was built.
import assert from 'node:assert/strict';
import { browse, source } from './chrome.mjs';

const [,, puckc, folder, chrome, deeper] = process.argv;
const { home, command, connect, close, until, look } = browse({ puckc, folder, chrome, options: [], most: deeper ? 900000 : 90000 });
const began = Date.now(), says = (...all) => console.log(`${((Date.now() - began) / 1000).toFixed(1)} s`, ...all);
const pause = time => new Promise(done => setTimeout(done, time));

const editor = '/src/editor/editor.puck', editor_has = 'module Editor\n';
const foot = `document.querySelector('puck-editor')?.shadowRoot.querySelector('.status-action[title="Go to a line"]')?.textContent`;
const is_at = path => until(path, () => look(`location.pathname === '${path}' && !!${source}?.value`).catch(() => false));
const shows = text => until(text, () => look(`${foot}.includes('${text}')`).catch(() => false));
const holds = text => until(text, () => look(`${source}?.value.includes(${JSON.stringify(text)})`).catch(() => false));
const open = async path => {
  await command('Page.navigate', { url: new URL(path, home).href });
  await until(path, () => look(`!!${source}?.value`));
};
const open_source = async (list, path, has) => {
  await look(`(() => {
    const choice = document.querySelector('select.scope');
    choice.value = '${list}';
    for (const type of ['input', 'change']) choice.dispatchEvent(new Event(type, { bubbles: true }));
  })()`);
  const row = `document.querySelector('button.source[title="${path}"]')`;
  await until(path, () => look(`!!${row}`));
  await look(`${row}.click()`);
  await holds(has);
};
const type = async (was, now) => {
  await look(`(() => {
    const field = ${source}, at = field.value.indexOf(${JSON.stringify(was)});
    if (at < 0) throw new Error('not in the file: ' + ${JSON.stringify(was)});
    field.focus();
    field.setSelectionRange(at, at + ${was.length});
    document.dispatchEvent(new Event('selectionchange'));
  })()`);
  await pause(300);
  await command('Input.insertText', { text: now });
  await pause(500);
};
// The button has another class with each state.
const builder = `[...document.querySelectorAll(':is(.written, .written-off) button')].find(one => /^(Build|Cancel)$/.test(one.textContent))`;
const build = () => look(`${builder}.click()`);

// What leads back has a closed tree of its own, so that no script of the workshop reaches it. The browser shows it.
const guard = async () => {
  const { root } = await command('DOM.getDocument', { depth: -1, pierce: true }), texts = [], buttons = new Map();
  const walk = (node, is_in) => {
    is_in ||= node.localName === 'puck-guard';
    if (is_in && node.localName === 'p') texts.push(node.children[0].nodeValue);
    if (is_in && node.localName === 'button') buttons.set(node.children[0].nodeValue, node.nodeId);
    for (const one of [...(node.children ?? []), ...(node.shadowRoots ?? [])]) walk(one, is_in);
  };
  walk(root);
  return { text: texts.join(' '), buttons };
};
const is_told = text => until(text, async () => (await guard().catch(() => ({ text: '' }))).text.includes(text));
const press = async name => {
  const { buttons } = await guard();
  assert.ok(buttons.has(name), `${name}, not ${[...buttons.keys()]}`);
  const { object } = await command('DOM.resolveNode', { nodeId: buttons.get(name) });
  await command('Runtime.callFunctionOn', { objectId: object.objectId, functionDeclaration: 'function () { this.click(); }' });
};
const kept = () => look(`caches.open('puck-own').then(all => all.keys()).then(all => all.map(one => new URL(one.url).pathname))`);

// The edited editor takes the place of this one, at the same line of the same file.
async function editor_visit() {
  await open('/?world=pinball');
  await open_source('workshop', editor, editor_has);
  await type('"Ln "', '"Row "');
  const line = await look(`${foot}.match(/\\d+/)[0]`);
  await build();
  await is_at('/own/');
  await shows(`Row ${line},`);
  await holds(editor_has);
  await is_told('This is the workshop you just built.');
  await press('Keep it');
  says('The edited editor shows the file at line', line);

  // It builds the next one, and leads back to itself.
  await type('", Col "', '", Column "');
  await build();
  await shows('Column');
  await is_told('This is the workshop you just built.');
  await press('Back to the one before');
  await until('the one before', () => look(`${foot}.includes('Row') && !${foot}.includes('Column')`).catch(() => false));
  await holds('", Column "');
  says('It built another one, and that led back');

  // An editor that stops at once doesn't take the way back with it, and not after a reload either.
  const head = 'positional fn show_foot(ui: &Parts.Ui(Class, Event, nodes, bytes), model: Model) {';
  await type(head, `${head}\n  if model.shows > 0 { fault("by a visit") }`);
  await build();
  await is_told('hasn’t started');
  await command('Page.reload');
  await is_told('hasn’t started');
  await press('Back to the one before');
  await shows('Row');
  await holds('fault("by a visit")');
  says('A broken one led back, and the edits are there');

  // Without an edit it is the website again.
  await type(`\n  if model.shows > 0 { fault("by a visit") }`, '');
  await type('", Column "', '", Col "');
  await type('"Row "', '"Ln "');
  await build();
  await is_at('/');
  await shows('Ln');
  assert.deepEqual(await kept(), ['/own/state']);
  says('Without edits it is the website again');
}

// The edited compiler builds the workshop, and that one the next compiler.
async function compiler_visit() {
  const path = '/src/puckc/commandline.puck', was = 'List commands or show the options of one.';
  const helps = async text => {
    await look(`[...document.querySelectorAll('button.pane')].find(one => one.textContent === 'Console').click()`);
    await until('the console', () => look(`!!document.querySelector('[aria-label="Compiler command"]')`));
    // What a command says is dropped once a world begins, so it is asked again.
    await until(text, async () => {
      await look(`(() => {
        const field = document.querySelector('[aria-label="Compiler command"]');
        field.value = 'help help';
        field.dispatchEvent(new Event('input', { bubbles: true }));
        field.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
      })()`);
      await pause(3000);
      return look(`document.body.textContent.includes('${text}')`);
    });
  };
  await open('/?world=pinball');
  await open_source('compiler', path, was);
  await type(was, 'The first one lists commands.');
  await build();
  await is_at('/own/');
  await is_told('This is the workshop you just built.');
  await press('Keep it');
  says('The edited compiler is built, and the workshop with it');
  await helps('The first one lists commands.');
  assert.deepEqual((await kept()).filter(one => !/\/(state|edited)$/.test(one)).sort(), ['/own/1/mine/compiler.wasm', '/own/1/mine/drafts']);
  says('It answers, and the workshop has the same bytes as that of the website');
  await holds('The first one');
  await type('The first one', 'The second one');
  await build();
  await until('the next compiler', async () => {
    assert.equal(await look(`!!document.querySelector('.build-failed')`), false);
    return (await kept()).includes('/own/2/mine/compiler.wasm') && look(`${builder}.textContent === 'Build'`);
  });
  await helps('The second one lists commands.');
  says('It built the next compiler');
}

try {
  await connect();
  await command('Emulation.setDeviceMetricsOverride', { width: 1500, height: 900, deviceScaleFactor: 1, mobile: false });
  await (deeper ? compiler_visit() : editor_visit());
} finally { await close(); }
