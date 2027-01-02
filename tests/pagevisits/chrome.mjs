// A Chrome that nobody sees, over a page that `puckc page` serves, for the visits that need one. It takes nothing but
// node.

import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';

const sleep = time => new Promise(done => setTimeout(done, time));

// The field of the page's editor, as code of the page, which is undefined until the editor is there.
export const source = `document.querySelector('puck-editor')?.shadowRoot?.querySelector('textarea')`;

// Has [puckc] serve the page in [folder] and starts [chrome] with an empty profile beside it. No step, and no command
// to the browser, waits for longer than [most] milliseconds. The profile lies in [under], beside the page unless a visit
// says where, Chrome also gets [flags], and [heard] gets each event of the protocol that the driver takes no note of.
export function browse({ puckc, folder, chrome, options, most, under = dirname(resolve(folder)), flags = [], heard }) {
  const port = 18600 + Math.floor(Math.random() * 400), home = `http://127.0.0.1:${port}/?world=`;
  let stopped;
  const until = async (what, look) => {
    let cause;
    for (const end = Date.now() + most; Date.now() < end; await sleep(50)) {
      if (stopped) throw stopped;
      try { const found = await look(); if (found) return found; } catch (error) { cause = error; }
    }
    throw new Error(`waited in vain for ${what}${cause ? ': ' + cause.message : ''}`);
  };

  const profile = mkdtempSync(join(under, 'visits-profile-'));
  const server = spawn(puckc, ['page', '--out', folder, '--serve-existing', '--port', `${port}`, ...options], { stdio: 'ignore' });
  const browser = spawn(chrome, ['--headless=new', '--no-first-run', '--no-default-browser-check', '--remote-debugging-port=0',
    '--disable-background-networking', '--enable-unsafe-webgpu', ...flags, `--user-data-dir=${profile}`, 'about:blank'], { stdio: 'ignore' });
  for (const child of [server, browser]) {
    child.once('error', error => { stopped = error; });
    child.once('exit', code => { stopped = new Error(`${child.spawnfile} ended with ${code}`); });
  }
  let socket, last = 0;
  const answers = new Map(), sockets = [];
  const fail = error => {
    stopped = error;
    for (const finish of answers.values()) finish(null, stopped);
  };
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
    socket.onclose = () => fail(new Error('Chrome disconnected'));
    await once(socket, 'open', { signal: AbortSignal.timeout(most) });
    socket.onmessage = ({ data }) => {
      const { id, method, params, result, error } = JSON.parse(data);
      if (id) answers.get(id)?.(result, error);
      else if (method === 'Network.webSocketCreated') sockets.push(params.url);
      else if (method === 'Inspector.targetCrashed') fail(new Error('the tab of Chrome crashed'));
      else heard?.(method, params);
    };
    for (const part of ['Runtime', 'Page', 'Network', 'Inspector']) await command(`${part}.enable`);
    // Else a field gets no event for its focus while another window of this machine has it.
    await command('Emulation.setFocusEmulationEnabled', { enabled: true });
    await until('the server', async () => (await fetch(home, { signal: AbortSignal.timeout(most) })).ok);
  };

  // What [code] gives in the page, or what comes of it later.
  const look = async code => {
    const { result, exceptionDetails } = await command('Runtime.evaluate',
      { expression: code, returnByValue: true, awaitPromise: true });
    if (exceptionDetails) throw new Error(exceptionDetails.exception?.description ?? exceptionDetails.text);
    return result.value;
  };

  const close = async () => {
    if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify({ id: ++last, method: 'Browser.close' }));
    await sleep(500);
    browser.kill();
    server.kill();
    rmSync(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
  };

  return { profile, home, sockets, command, connect, close, until, look };
}
