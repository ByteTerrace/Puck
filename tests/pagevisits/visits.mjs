// Visits a page as a player does, in a Chrome that nobody sees and that has a profile of its own. The README beside it has
// the commands. It takes nothing but node:
//
//     node tests/pagevisits/visits.mjs <puckc> <folder of the page> [<chrome>] [<options of puckc> ...]
//
// The options go to each `puckc` that this starts, behind its own words: a landing hands the cache of its group so.

import { spawn, spawnSync } from 'node:child_process';
import { once } from 'node:events';
import { createHash } from 'node:crypto';
import { mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const [,, puckc, folder, ...options] = process.argv;
// A first word that begins like an option is one, and Chrome is then where it usually is.
const given = options.length !== 0 && !options[0].startsWith('--') ? options.shift() : undefined;
const picture = options[0] === '--picture' ? options.splice(0, 2)[1] : null;
if (picture !== null && !/^[a-z][a-z_0-9]*$/.test(picture ?? '')) throw new Error('expected --picture <module name>');
const chrome = given ?? (process.platform === 'win32' ? 'C:/Program Files/Google/Chrome/Application/chrome.exe' : 'google-chrome');
const port = 18600 + Math.floor(Math.random() * 400), home = `http://127.0.0.1:${port}/?world=`;
const sleep = time => new Promise(done => setTimeout(done, time));
// For how long nothing may come of a step: the first edit has the compiler come.
const most = 90000;
let stopped;
const until = async (what, look) => {
  let cause;
  for (const end = Date.now() + most; Date.now() < end; await sleep(50)) {
    if (stopped) throw stopped;
    try { const found = await look(); if (found) return found; } catch (error) { cause = error; }
  }
  throw new Error(`waited in vain for ${what}${cause ? ': ' + cause.message : ''}`);
};

let failed = 0;
const holds = (what, is_so) => {
  console.log(`${is_so ? 'held' : 'FAIL'}  ${what}`);
  if (!is_so) failed++;
};

// ---- The browser

const profile = mkdtempSync(join(dirname(resolve(folder)), 'visits-profile-'));
const server = spawn(puckc, ['page', '--out', folder, '--serve-existing', '--port', `${port}`, ...options], { stdio: 'ignore' });
const browser = spawn(chrome, ['--headless=new', '--no-first-run', '--no-default-browser-check', '--remote-debugging-port=0',
  '--disable-background-networking', '--enable-unsafe-webgpu', `--user-data-dir=${profile}`, 'about:blank'], { stdio: 'ignore' });
for (const child of [server, browser]) {
  child.once('error', error => { stopped = error; });
  child.once('exit', code => { stopped = new Error(`${child.spawnfile} ended with ${code}`); });
}
let socket, last = 0;
const answers = new Map(), sockets = [];
const command = (method, params = {}) => new Promise((done, reject) => {
  if (socket?.readyState !== WebSocket.OPEN) return reject(new Error('Chrome disconnected'));
  const id = ++last;
  const finish = (result, error) => {
    clearTimeout(timer);
    answers.delete(id);
    if (error) reject(new Error(`${method}: ${error.message}`)); else done(result);
  };
  const timer = setTimeout(() => finish(null, new Error('no reply from Chrome')), most);
  answers.set(id, finish);
  try { socket.send(JSON.stringify({ id, method, params })); }
  catch (error) { finish(null, error); }
});
const connect = async () => {
  const [at] = await until('Chrome', () => readFileSync(join(profile, 'DevToolsActivePort'), 'utf8').split('\n'));
  const tab = await until('a tab', async () => (await (await fetch(`http://127.0.0.1:${at}/json`, { signal: AbortSignal.timeout(most) })).json()).find(one => one.type === 'page'));
  socket = new WebSocket(tab.webSocketDebuggerUrl);
  socket.onclose = () => {
    stopped = new Error('Chrome disconnected');
    for (const finish of answers.values()) finish(null, stopped);
  };
  await once(socket, 'open', { signal: AbortSignal.timeout(most) });
  socket.onmessage = ({ data }) => {
    const { id, method, params, result, error } = JSON.parse(data);
    if (id) answers.get(id)?.(result, error);
    else if (method === 'Network.webSocketCreated') sockets.push(params.url);
  };
  for (const part of ['Runtime', 'Page', 'Network']) await command(`${part}.enable`);
  await until('the server', async () => (await fetch(home, { signal: AbortSignal.timeout(most) })).ok);
};

// What [code] gives in the page, or what comes of it later.
const look = async code => {
  const { result, exceptionDetails } = await command('Runtime.evaluate',
    { expression: code, returnByValue: true, awaitPromise: true });
  if (exceptionDetails) throw new Error(exceptionDetails.exception?.description ?? exceptionDetails.text);
  return result.value;
};
const log = () => look(`[...document.querySelectorAll('[role=log] p')].map(one => one.textContent + '\\n').join('')`);
const panel = () => look(`document.querySelector('dialog')?.textContent ?? ''`);
const press = text => look(`[...document.querySelectorAll('dialog button')].find(one => one.textContent === '${text}').click()`);

// The files that the browser keeps for the page, each with its bytes as characters.
const files_kept = async () => new Map(await look(`new Promise(done => {
  const ask = indexedDB.open('puck', 1);
  ask.onsuccess = () => {
    const files = ask.result.transaction('files').objectStore('files'), names = files.getAllKeys(), all = files.getAll();
    all.onsuccess = () => {
      ask.result.close();
      done(names.result.map((name, k) => [name, Array.from(all.result[k], one => String.fromCharCode(one)).join('')]));
    };
  };
})`));

// Opens the page of [world] with [more] behind its address, and waits until it asks something or plays. Returns what it
// asks.
const visit = async (more, world = 'caller') => {
  await look('window.was = true');
  await command('Page.navigate', { url: home + world + more });
  sockets.length = 0;
  await until('the page', async () => await look(`!window.was && document.readyState === 'complete'`));
  await until('a question or a world', async () => await panel() || (await log()).includes(' accepted '));
  return panel();
};
// Waits until the world plays, and returns which one it is and how it began.
const played = async () => {
  const text = await until('a world', async () => { const text = await log(); return text.includes(' accepted ') && text; });
  return { id: /world caller (\w+): plan/.exec(text)[1], goes_on: text.includes('resumes after tick') };
};

// ---- What a link says

const seeds = async () => {
  holds('a seed asks nothing where there is no save', !await visit('&seed=7'));
  const first = await played();
  await sleep(1000);
  // A thread that fails says so in the log, while the world plays on.
  const said = /\w*Error: .*/.exec(await log())?.[0];
  holds(`no thread of the page fails${said ? `: ${said}` : ''}`, !said);
  const asked = await visit('&seed=8');
  holds('a seed asks before it takes the place of a save', asked.includes('seed 8') && !(await log()).includes('world caller'));
  if (!asked) return;
  await press('Go on');
  const kept = await played();
  holds('with no the save goes on', kept.id === first.id && kept.goes_on);
  await visit('&seed=8');
  await press('Begin again');
  const second = await played();
  holds('with yes the world begins again', second.id !== first.id && !second.goes_on && (await log()).includes('seed 8,'));
  await sleep(1000);
  const again = await visit('&seed=8'), third = await played();
  holds('the same seed asks no second time, and the save goes on', !again && third.id === second.id && third.goes_on);
};

const network = async () => {
  const before = await played(), asked = await visit('&network');
  holds('datagrams are asked for', asked.includes('datagrams') && !(await log()).includes('world caller'));
  if (!asked) return;
  await press('Play without');
  const without = await played();
  await sleep(2000);
  holds('with no the world plays without them', without.id === before.id && !sockets.length);
  await visit('&network');
  await press('Allow');
  await played();
  await until('a socket', () => sockets.length);
  holds('with yes it has them', sockets[0].includes('/datagrams?port=5029&near'));
  await sleep(1000);
  const again = await visit('&network');
  await played();
  await until('a socket', () => sockets.length);
  holds('it asks no second time', !again);
};

// ---- What the browser keeps

// A step that the browser gives up, as where there is no room, loses no file for good: the next one has all of it.
const steps = async () => {
  await visit('');
  const before = await played();
  await look(`{
    window.handed = new Map();
    window.dropped = [];
    const { put, delete: take } = IDBObjectStore.prototype, { commit } = IDBTransaction.prototype;
    IDBObjectStore.prototype.put = function (bytes, path) { handed.set(path, bytes.slice()); return put.call(this, bytes, path); };
    IDBObjectStore.prototype.delete = function (path) { handed.delete(path); return take.call(this, path); };
    IDBTransaction.prototype.commit = function () {
      if (dropped.length || ![...handed.keys()].some(path => path.includes('/saves/'))) return commit.call(this);
      dropped = [...handed.keys()];
      this.abort();
    };
  }`);
  // An accepted plan can still be at the checkpoint from which it resumed.
  const dropped = await until('a step with a save', async () => {
    const all = await look(`if (!dropped.length) dispatchEvent(new Event('pagehide')); dropped`);
    return all.length && all;
  });
  await until('what the page says of it', async () => (await log()).includes('The browser kept no save'));
  await sleep(500);
  await look(`dispatchEvent(new Event('pagehide'))`);
  await sleep(1500);
  const kept = await files_kept();
  const handed = await look(`[...handed].map(([path, bytes]) =>
    [path, Array.from(bytes, one => String.fromCharCode(one)).join('')])`);
  const lost = handed.filter(([path, bytes]) => kept.get(path) !== bytes).map(([path]) => path);
  holds(`after a step of ${dropped.length} files that the browser gave up the next one has them${lost.length ? ', but for ' + lost : ''}`, handed.length > 0 && !lost.length);
  await visit('');
  const after = await played();
  holds('the save goes on after that', after.id === before.id && after.goes_on);
};

// ---- What a player gives

const hex_of = bytes => createHash('sha256').update(bytes).digest('hex');
// What the store of `puckc run` says of the data once the world got the file [bytes].
const noted = bytes => {
  const file = join(profile, 'given.bin'), out = join(profile, 'out');
  writeFileSync(file, bytes);
  const words = ['run', fileURLToPath(new URL('reader', import.meta.url)), '--fresh', '--headless', '--ticks', '2', '--out', out];
  const { status } = spawnSync(puckc, [...words, '--data', `map=${file}`, ...options], { stdio: 'ignore', timeout: most });
  if (status !== 0) throw new Error(`\`puckc run\` ends with ${status}`);
  return readFileSync(join(out, 'run', readdirSync(join(out, 'run'))[0], 'data'), 'utf8');
};

// The page and `puckc run` note the same of a file, also of one without a byte, which is as good as none.
const data = async () => {
  for (const [what, bytes] of [['a file without a byte', ''], ['a file', '#..#']]) {
    const asked = await visit('', 'reader');
    holds(`the page asks for data before ${what}`, asked.includes('reader takes these from you'));
    if (!asked) return;
    await look(`{
      const files = new DataTransfer();
      files.items.add(new File(['${bytes}'], 'given.bin'));
      const field = document.querySelector('dialog input[type=file]');
      field.files = files.files;
      field.dispatchEvent(new Event('change', { bubbles: true }));
    }`);
    await press('Play');
    await until('a world', async () => (await log()).includes(' accepted '));
    await sleep(500);
    const page = [...await files_kept()].find(([path]) => /^\/out\/run\/[^/]*reader[^/]*\/data$/.test(path))?.[1];
    holds(`both note ${what} as ${JSON.stringify(page)}`, page === noted(bytes) && page === `map ${bytes && hex_of(bytes)}\n`);
  }
  holds('the page asks no second time for what it has', !await visit('', 'reader'));
};

// ---- What the page is made of

// Files of the browser are known by the version, so it has to change with all that a compiler can read there.
const version = () => {
  const read = name => readFileSync(join(folder, name));
  const greeting = readFileSync(new URL('reader/greeting.txt', import.meta.url), 'utf8');
  const has = read('worlds').includes(`/worlds/reader/greeting.txt ${greeting.length}\n${greeting}`);
  holds('the worlds of the page have the files that their constants name', has);
  const whole = hex_of(Buffer.concat(['puckc.wasm', 'host.wasm', 'worlds', 'sources'].map(read)));
  holds('the version is the digest of the compiler, the host, the worlds and the sources', read('version').toString() === whole);
};

// ---- What an author changes

const edits = async () => {
  await visit('');
  const before = await played();
  // The world begins anew, and has no save yet when the edit comes.
  await look(`[...document.querySelectorAll('button')].find(one => one.textContent === 'Begin again').click()`);
  await until('another world', async () => (await log()).replaceAll(before.id, '').match(/world caller \w+: plan \w+ accepted 0/));
  for (const limit of [901, 902]) {
    const had = (await log()).length;
    await look(`{
      const text = document.querySelector('[aria-label=Source]');
      text.value = text.value.replace(/const limit = \\d+/, 'const limit = ${limit}');
      if (${limit} === 902) text.value = text.value.replace('world caller {',
        'fn maximum() -> u32 { return limit }\\nexample { maximum() == 902 }\\n\\nworld caller {');
      text.dispatchEvent(new Event('input', { bubbles: true }));
    }`);
    const said = await until('the edit', async () => /plan \w+ (accepted|refused).*|error [A-Z]\d+.*/.exec((await log()).slice(had))?.[0]);
    if (said.startsWith('error ')) throw new Error(said);
    holds(`the world takes another type in its state: ${said}`, said.includes('accepted'));
  }
  await look(`{
    const line = document.querySelector('[aria-label="A command of puckc"]');
    line.value = 'check /worlds/caller --one-way';
    line.dispatchEvent(new Event('input', { bubbles: true }));
    line.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
  }`);
  const checked = await until('the check of the edited example', async () => {
    const words = (await log()).split('puckc check /worlds/caller --one-way')[1];
    return words && /as WebAssembly|ran only in the interpreter|ended with|error [A-Z]\d+/.test(words) && words;
  });
  holds('the browser runs the edited example in the interpreter and as WebAssembly',
    checked.includes('All checks passed. Ran 1 example.') && checked.includes('ran in the interpreter and as WebAssembly'));
};

// Somebody types in one file and shows another one before the edit went on.
const other_file = async () => {
  await visit('');
  await played();
  await look(`{
    const text = document.querySelector('[aria-label=Source]'), world = document.querySelector('[aria-label=World]');
    text.value += '// typed last\\n';
    text.dispatchEvent(new Event('input', { bubbles: true }));
    world.value = 'reader';
    world.dispatchEvent(new Event('change', { bubbles: true }));
  }`);
  await until('the delayed edit', async () =>
    (await files_kept()).get('/worlds/caller/caller.puck')?.endsWith('// typed last\n'));
  const files = await files_kept(), typed = files.get('/worlds/caller/caller.puck') ?? '';
  holds('an edit goes to the file in which it was typed', typed.includes('world caller') && typed.endsWith('// typed last\n'));
  holds('and to no other one', !files.has('/worlds/reader/reader.puck'));
};

// The bridge has to carry an empty text as well as bytes that need escaping in JSON.
const blank = async () => {
  await visit('');
  await played();
  const path = '/worlds/caller/caller.puck';
  await look(`{
    const source = document.querySelector('[aria-label=Source]');
    source.value = '';
    source.dispatchEvent(new Event('input', { bubbles: true }));
  }`);
  await until('an empty source file', async () => (await files_kept()).get(path) === '');
  holds('an empty edit is saved as zero bytes', (await files_kept()).get(path) === '');
};

// Compare the canvas of an interface with the PNG that its native painter made on the same first view.
const pixels = async name => {
  await command('Emulation.setDeviceMetricsOverride', { width: 1280, height: 800, deviceScaleFactor: 1, mobile: false });
  await command('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value: 'light' }] });
  await command('Page.navigate', { url: new URL('/', home).href });
  await until('the interface', () => look(`location.protocol === 'http:' && document.readyState === 'complete'`));
  const result = await look(`(async () => {
    const { show } = await import('./canvas.js');
    const program = await WebAssembly.compileStreaming(fetch('./${name}_canvas.wasm'));
    const file = await fetch('./${name}.png');
    const picture = await createImageBitmap(await file.blob(), { colorSpaceConversion: 'none' });
    const { width, height } = picture;
    const reference = new OffscreenCanvas(width, height).getContext('2d');
    reference.drawImage(picture, 0, 0);
    const canvas = document.createElement('canvas');
    canvas.style.cssText = 'width:' + width + 'px;height:' + height + 'px;position:fixed;inset:0';
    document.body.append(canvas);
    const page = await show(program, canvas);
    page.paint();
    const values = ctx => new Uint32Array(ctx.getImageData(0, 0, width, height).data.buffer);
    const expected = values(reference), got = values(canvas.getContext('2d'));
    let different = 0;
    for (let i = 0; i < expected.length; i++) if (expected[i] !== got[i]) different++;
    return { different, count: expected.length, size: canvas.width === width && canvas.height === height,
      content: expected.some(value => value !== expected[0]) };
  })()`);
  holds(`canvas and native picture agree for ${name} (${result.different} of ${result.count} pixels differ)`,
    result.size && result.content && result.different === 0);
};

let code = 1;
try {
  await connect();
  if (picture) await pixels(picture);
  else {
    await seeds();
    await network();
    await steps();
    await data();
    version();
    await edits();
    await other_file();
    await blank();
  }
  code = failed ? 1 : 0;
} catch (error) {
  console.log(`FAIL  ${error.message}`);
} finally {
  if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify({ id: ++last, method: 'Browser.close' }));
  await sleep(500);
  browser.kill();
  server.kill();
  rmSync(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
}
process.exit(code);
