// Runs the trials of `src/system` in a page of a Chrome that nobody sees. `page_of_system.puck` has the commands. It takes
// nothing but node:
//
//     node tests/systemtrials/page.mjs <folder of trials.wasm> [<chrome>]
//
// The profile of the browser lies in that folder too, and goes at the end. It ends with 0 if all held.

import { spawn } from 'node:child_process';
import { mkdirSync, readFileSync, rmSync } from 'node:fs';
import { createServer } from 'node:http';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const [,, folder, given] = process.argv;
const chrome = given ?? (process.platform === 'win32' ? 'C:/Program Files/Google/Chrome/Application/chrome.exe' : 'google-chrome');
const profile = resolve(folder, 'profile');
rmSync(profile, { recursive: true, force: true });
mkdirSync(profile);

// The page keeps files as that of the engine does (`Kept` of src/host/web/page.js), in a database of its own.
const page = `<!doctype html><meta charset="utf-8"><script type="module">
import { Files, Program } from '/system.js';
const word = location.hash.slice(1), files = new Files();
const base = await new Promise((done, fail) => {
  const ask = indexedDB.open('trials', 1);
  ask.onupgradeneeded = () => ask.result.createObjectStore('files');
  ask.onsuccess = () => done(ask.result);
  ask.onerror = fail;
});
const some = base.transaction('files').objectStore('files'), names = some.getAllKeys(), all = some.getAll();
await new Promise(done => { all.onsuccess = done; });
files.take(names.result.map((name, k) => [name, all.result[k]]));
if (word !== 'none') files.keeper = step => new Promise(done => {
  const change = base.transaction('files', 'readwrite', { durability: 'strict' }), store = change.objectStore('files');
  change.oncomplete = () => done(0);
  change.onabort = () => done(28);
  for (const [path, bytes] of step) if (bytes) store.put(bytes, path); else store.delete(path);
  if (word === 'full') change.abort();
});
let text = '';
const program = new Program(files, ['trials', word], { say: (kind, more) => { text += more; } });
let code;
try { code = await program.run(new Uint8Array(await (await fetch('/trials.wasm')).arrayBuffer())); }
catch (error) { text += error.stack; code = 99; }
window.said = { text, code };
</script>`;
const served = {
  '/': ['text/html', () => page],
  '/system.js': ['text/javascript', () => readFileSync(fileURLToPath(new URL('../../src/host/web/system.js', import.meta.url)))],
  '/trials.wasm': ['application/wasm', () => readFileSync(join(folder, 'trials.wasm'))],
};
const server = createServer((ask, answer) => {
  const [type, bytes] = served[new URL(ask.url, 'http://here').pathname] ?? ['', () => null];
  answer.writeHead(type ? 200 : 404, { 'Content-Type': type });
  answer.end(bytes());
});
await new Promise(done => server.listen(0, '127.0.0.1', done));
const home = `http://127.0.0.1:${server.address().port}/`;

const browser = spawn(chrome, ['--headless=new', '--no-first-run', '--no-default-browser-check', '--remote-debugging-port=0',
  `--user-data-dir=${profile}`, 'about:blank'], { stdio: 'ignore' });
const until = async look => {
  for (const end = Date.now() + 60000; Date.now() < end; await new Promise(done => setTimeout(done, 50))) {
    try { const found = await look(); if (found) return found; } catch { /* It is not there yet. */ }
  }
  throw new Error('waited in vain for the browser');
};
let failed = 0;
try {
  const at = await until(() => readFileSync(join(profile, 'DevToolsActivePort'), 'utf8').split('\n')[0]);
  const ask = (path, method = 'GET') => fetch(`http://127.0.0.1:${at}/json/${path}`, { method });
  for (const word of ['all', 'none', 'full', 'store', 'look']) {
    // A tab for each. It is closed as soon as the program has ended, so nothing is kept that was not kept by then.
    const tab = await (await ask(`new?${encodeURIComponent(`${home}#${word}`)}`, 'PUT')).json();
    const socket = new WebSocket(tab.webSocketDebuggerUrl);
    await new Promise(done => { socket.onopen = done; });
    const said = await until(() => new Promise(done => {
      socket.onmessage = ({ data }) => done(JSON.parse(data).result?.result?.value);
      socket.send(JSON.stringify({ id: 1, method: 'Runtime.evaluate', params: { expression: 'window.said', returnByValue: true } }));
    }));
    socket.close();
    await ask(`close/${tab.id}`);
    console.log(`---- ${word}\n${said.text}`);
    if (said.code !== 0) { failed++; console.log(`FAIL it ended with ${said.code}`); }
  }
} finally {
  const gone = new Promise(done => browser.once('exit', done));
  browser.kill();
  await gone;
  server.close();
  for (let turn = 0; turn < 50; turn++) {
    try { rmSync(profile, { recursive: true, force: true }); break; } catch { await new Promise(done => setTimeout(done, 100)); }
  }
}
process.exit(failed ? 1 : 0);
