// Visits a page as a player does, in a Chrome that nobody sees and that has a profile of its own. The README beside it has
// the commands. It takes nothing but node:
//
//     node tests/pagevisits/visits.mjs <puckc> <folder of the page> [<chrome>]

import { spawn } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const [,, puckc, folder, given] = process.argv;
const chrome = given ?? (process.platform === 'win32' ? 'C:/Program Files/Google/Chrome/Application/chrome.exe' : 'google-chrome');
const port = 18600 + Math.floor(Math.random() * 400), home = `http://127.0.0.1:${port}/?world=caller`;
const sleep = time => new Promise(done => setTimeout(done, time));
// For how long nothing may come of a step: the first edit has the compiler come.
const most = 90000;
const until = async (what, look) => {
  for (const end = Date.now() + most; Date.now() < end; await sleep(50)) {
    try { const found = await look(); if (found) return found; } catch { /* The page is not there yet. */ }
  }
  throw new Error(`waited in vain for ${what}`);
};

let failed = 0;
const holds = (what, is_so) => {
  console.log(`${is_so ? 'held' : 'FAIL'}  ${what}`);
  if (!is_so) failed++;
};

// ---- The browser

const profile = mkdtempSync(join(tmpdir(), 'visits-'));
const server = spawn(puckc, ['page', '--out', folder, '--made', '--port', `${port}`], { stdio: 'ignore' });
const browser = spawn(chrome, ['--headless=new', '--no-first-run', '--no-default-browser-check', '--remote-debugging-port=0',
  '--enable-unsafe-webgpu', `--user-data-dir=${profile}`, 'about:blank'], { stdio: 'ignore' });
let socket, last = 0;
const answers = new Map(), sockets = [];
const command = (method, params = {}) => new Promise(done => {
  answers.set(++last, done);
  socket.send(JSON.stringify({ id: last, method, params }));
});
const connect = async () => {
  const [at] = await until('Chrome', () => readFileSync(join(profile, 'DevToolsActivePort'), 'utf8').split('\n'));
  const tab = await until('a tab', async () => (await (await fetch(`http://127.0.0.1:${at}/json`)).json()).find(one => one.type === 'page'));
  socket = new WebSocket(tab.webSocketDebuggerUrl);
  await new Promise(done => { socket.onopen = done; });
  socket.onmessage = ({ data }) => {
    const { id, method, params, result } = JSON.parse(data);
    if (id) answers.get(id)(result);
    else if (method === 'Network.webSocketCreated') sockets.push(params.url);
  };
  for (const part of ['Runtime', 'Page', 'Network']) await command(`${part}.enable`);
  await until('the server', async () => (await fetch(home)).ok);
};

// What [code] gives in the page.
const look = async code => (await command('Runtime.evaluate', { expression: code, returnByValue: true })).result.value;
const log = () => look(`document.getElementById('log').textContent`);
const panel = () => look(`document.getElementById('panel').hidden ? '' : document.getElementById('panel').textContent`);
const press = text => look(`[...document.querySelectorAll('#panel button')].find(one => one.textContent === '${text}').click()`);

// Opens the page with [more] behind its address, and waits until it asks something or plays. Returns what it asks.
const visit = async more => {
  await look('window.was = true');
  await command('Page.navigate', { url: home + more });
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

// ---- What an author changes

const edits = async () => {
  await visit('');
  const before = await played();
  // The world begins anew, and has no save yet when the edit comes.
  await look(`document.getElementById('fresh').click()`);
  await until('another world', async () => (await log()).replaceAll(before.id, '').match(/world caller \w+: plan \w+ accepted 0/));
  for (const limit of [901, 902]) {
    const had = (await log()).length;
    await look(`{
      const text = document.getElementById('text');
      text.value = text.value.replace(/const limit = \\d+/, 'const limit = ${limit}');
      text.dispatchEvent(new Event('input'));
    }`);
    const said = await until('the edit', async () => /plan \w+ (accepted|refused).*/.exec((await log()).slice(had))?.[0]);
    holds(`the world takes another type in its state: ${said}`, said.includes('accepted'));
  }
};

let code = 1;
try {
  await connect();
  await seeds();
  await network();
  await edits();
  code = failed ? 1 : 0;
} catch (error) {
  console.log(`FAIL  ${error.message}`);
} finally {
  if (socket) command('Browser.close');
  await sleep(500);
  browser.kill();
  server.kill();
  rmSync(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
}
process.exit(code);
