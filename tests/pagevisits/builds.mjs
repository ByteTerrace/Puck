// The compiler of a page builds that page, itself in it, and what it makes is held against the page that `puckc page`
// made of the same sources with `--compiler-sources`. README.md beside it has the commands. It takes nothing but node:
//
//     node tests/pagevisits/builds.mjs <folder of the page>
//     node tests/pagevisits/builds.mjs <puckc> <folder of the page> [<chrome>] [<options of puckc> ...]
//
// With one word the compiler of the page runs under node, by the page's own `system.js`, over the files that the page
// gives a command `page`, each folder listed in reverse. With `puckc` first, that command is typed into the page in
// headless Chrome. It ends with 0 if every file of the page was made again byte for byte, and with 1 and the names of
// those that were not. It reads nothing of the checkout but `system.js` and these scripts, so what the page lacks, the
// build lacks. Only the links of [links_deep] are given the systems of a desktop from there. A page builds no host and no node: `host.wasm` and the node in `sources` come out as the page had them.

import { createHash } from 'node:crypto';
import { readdirSync, readFileSync } from 'node:fs';
import { join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';
import { browse } from './chrome.mjs';

const words = process.argv.slice(2);
const puckc = words.length > 1 ? words.shift() : undefined;
const folder = words.shift();
if (!folder) throw new Error('expected the folder of a page');
if (!readdirSync(folder).includes('tree')) {
  console.log('FAIL  the page has no `tree`, the sources of the compiler: make it with `puckc page --compiler-sources`');
  process.exit(1);
}
const given = words.length !== 0 && !words[0].startsWith('--') ? words.shift() : undefined;
const chrome = given ?? (process.platform === 'win32' ? 'C:/Program Files/Google/Chrome/Application/chrome.exe' : 'google-chrome');
// The compiler that a page brings is not the one that made it: what it builds in lies under this.
const at = '/out/page/', own = 'work/';
// For how long the build may take in the browser.
const most = 30 * 60 * 1000;
const mib = 2 ** 20;
// The checkout takes about 2.2 GiB. Leave at least 1.5 GiB free in the 4 GiB that a page gives the compiler.
const ceiling = 2560 * mib;
const digest = bytes => createHash('sha256').update(bytes).digest('hex');
const seconds = since => `${((performance.now() - since) / 1000).toFixed(1)} s`;

// A WebAssembly memory never shrinks. Its size at the end includes the holes between live pieces.
function within_budget(bytes) {
  if (!Number.isSafeInteger(bytes) || bytes <= 0) throw new Error('no size for the memory of the compiler');
  if (bytes > ceiling) throw new Error(`the compiler took ${bytes / mib} MiB, above ${ceiling / mib} MiB`);
}

// How much stack a program may take is for the system that runs it to say. So the compiler of a page, which has 64 MiB
// itself, links one that takes about 100 MiB where a desktop runs it, and none that takes more than any system gives.
async function links_deep(module, tree, sources, { Files, Program, unpack }) {
  // A page brings no system of a desktop, so these files alone are those of the checkout.
  const root = new URL('../../', import.meta.url);
  const given = ['programs', 'targets', 'src/system', 'src/host'].flatMap(folder =>
    readdirSync(new URL(folder, root), { recursive: true, withFileTypes: true }).filter(one => one.isFile())
      .map(one => join(one.parentPath, one.name)));
  for (const [deep, platform, is_linked] of [[100, 'windows', true], [100, 'linux', true], [300, 'linux', false]]) {
    const files = unpack(tree, unpack(sources, new Files()));
    for (const path of given) files.put('/' + relative(fileURLToPath(root), path).replaceAll('\\', '/'), readFileSync(path));
    files.put('/deep.puck', new TextEncoder().encode(`module Deep
fn sink(n: u32) -> u32 depth ${deep} {
  let b = stack([u8; 1048576])
  b[n % 1048576] = 1
  if n == 0 { return u32(b[n % 1048576]) }
  let below = sink(n = n - 1)
  return wrap(below + u32(b[n % 1048575 + 1]))
}
entry(start: ptr) -> u32 { return unsafe { sink(n = if start == null then 1 else 2) } }
`));
    let said = '';
    const program = new Program(files, ['puckc', 'link', 'deep.puck', '--platform', platform, '--out-file', 'deep.out'], {
      say: (kind, text) => { said += text; }, shared: false, run: async () => 0,
    });
    const code = await program.run(module);
    const is_refused = code !== 0 && said.includes('bytes of stack, and a thread of a program has at most 268369920');
    if (is_linked ? code !== 0 : !is_refused) {
      throw new Error(`a program of ${deep} MiB of stack for ${platform}: the link ended with ${code}:\n${said.slice(-2000)}`);
    }
  }
  console.log('the compiler of the page holds a program to the stack of the system that it is for');
}

// The files that the compiler of the page made under node, by their paths in the page: each with its digest.
async function under_node() {
  if (!WebAssembly.Suspending) {
    console.log('this node lets no WebAssembly wait: give it --experimental-wasm-jspi in front of the path, or take a newer one');
    process.exit(2);
  }
  const { Files, Program, unpack } = await import(new URL('../../src/host/web/system.js', import.meta.url));
  const [compiler, host, sources, worlds, tree] = ['puckc.wasm', 'host.wasm', 'sources', 'worlds', 'tree']
    .map(name => readFileSync(join(folder, name)));
  const files = unpack(tree, unpack(worlds, unpack(sources, new Files())));
  files.put('/web/host.wasm', host);
  // A disk lists a folder in any order, and the page has to come out the same: here each comes with its last name first.
  const names_in = files.names_in;
  let turned = 0;
  files.names_in = (...of) => {
    const names = names_in.apply(files, of);
    if (names.length > 1) turned++;
    return names.reverse();
  };
  const module = await WebAssembly.compile(compiler);
  await links_deep(module, tree, sources, { Files, Program, unpack });
  let said = '';
  const program = new Program(files, ['puckc', 'page'], {
    say: (kind, text) => { said += text; }, shared: false, run: async () => 0,
  });
  const since = performance.now();
  let code = 1;
  try { code = await program.run(module); } catch (error) { said += `${error.stack}\n`; }
  const bytes = program.memory.buffer.byteLength;
  console.log(`node ${process.version}: the build ended with ${code} after ${seconds(since)}, in ${bytes / mib} MiB of memory`);
  if (code !== 0) throw new Error(`the compiler of the page does not build it:\n${said.slice(-4000)}`);
  within_budget(bytes);
  if (turned === 0) throw new Error('no folder was listed in reverse, so nothing shows that the order does not matter');
  return files.list().filter(([path]) => path.startsWith(at)).map(([path, bytes]) => [path.slice(at.length), digest(bytes)]);
}

// Installed in the worker of the command. The page ends the worker as soon as it gets the exit code.
function tell_size(Program) {
  const run = Program.prototype.run;
  Program.prototype.run = async function (...args) {
    const code = await run.apply(this, args);
    if (this.args[1] === 'page') postMessage({ pageBytes: this.memory.buffer.byteLength });
    return code;
  };
}

// The same, built in Chrome by the command `page` of the page.
async function in_chrome() {
  const { command, connect, close, until, look, home } = browse({
    puckc, folder, chrome, options: words, most,
  });
  try {
    await connect();
    await command('Page.addScriptToEvaluateOnNewDocument', { source: `{
      window.made = new Map();
      window.Worker = class extends Worker {
        constructor(url, options) {
          if (new URL(url, location.href).pathname !== '/system.js') {
            super(url, options);
            return;
          }
          const source = 'import { Program } from ' + JSON.stringify(String(url)) + ';'
            + ${JSON.stringify(`(${tell_size})(Program);`)};
          const wrapper = URL.createObjectURL(new Blob([source], { type: 'text/javascript' }));
          super(wrapper, options);
          URL.revokeObjectURL(wrapper);
          this.addEventListener('message', ({ data }) => {
            if ('pageBytes' in data) window.pageBytes = data.pageBytes;
            for (const [path, bytes] of data.files ?? []) if (bytes) made.set(path, bytes); else made.delete(path);
            if ('code' in data) window.ended = data.code;
          });
          this.addEventListener('error', event => { window.broke = event.message; window.ended = -1; });
        }
      };
    }` });
    await command('Page.navigate', { url: new URL('/', home).href });
    const log = `[...document.querySelectorAll('[role=log] p')].map(one => one.textContent + '\\n').join('')`;
    await until('a world and the editor', () => look(`!!document.querySelector('[aria-label="A command of puckc"]')
      && ${log}.includes(' accepted ')`));
    const since = performance.now();
    await look(`{
      const line = document.querySelector('[aria-label="A command of puckc"]');
      line.value = 'page';
      line.dispatchEvent(new Event('input', { bubbles: true }));
      line.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
    }`);
    // A command that the page does not start ends in the log alone.
    await until('the build', async () => await look(`window.ended !== undefined`)
      || await look(`/another build of this page|the server has no /.test(${log})`));
    const version = (await command('Browser.getVersion')).product;
    const code = await look(`window.ended ?? null`);
    const bytes = await look('window.pageBytes');
    console.log(`${version}: the build ended with ${code} after ${seconds(since)}, in ${bytes / mib} MiB of memory`);
    if (code !== 0) {
      throw new Error(`the compiler of the page does not build it: ${await look(`window.broke ?? ''`)}\n${
        await look(`${log}.slice(-4000)`)}`);
    }
    within_budget(bytes);
    return await look(`Promise.all([...made].filter(([path]) => path.startsWith('${at}')).map(async ([path, bytes]) =>
      [path.slice(${at.length}), Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256', bytes)),
        one => one.toString(16).padStart(2, '0')).join('')]))`);
  } finally {
    await close();
  }
}

let code = 1;
try {
  const made = new Map((await (puckc ? in_chrome() : under_node())).filter(([path]) => !path.startsWith(own)));
  const native = new Map(readdirSync(folder, { recursive: true, withFileTypes: true }).filter(one => one.isFile())
    .map(one => join(one.parentPath, one.name))
    .map(path => [relative(folder, path).replaceAll('\\', '/'), path])
    .filter(([name]) => !name.startsWith(own))
    .map(([name, path]) => [name, digest(readFileSync(path))]));
  let wrong = 0, compared = 0;
  const differs = text => { console.log(`FAIL  ${text}`); wrong++; };
  for (const [name, had] of native) {
    if (!made.has(name)) { differs(`${name}: the compiler of the page did not make it`); continue; }
    compared++;
    if (made.get(name) !== had) differs(`${name}: it has ${made.get(name)}, and the native one ${had}`);
  }
  for (const name of made.keys()) if (!native.has(name)) differs(`${name}: only the compiler of the page made it`);
  // A comparison of nothing holds nothing.
  if (!native.has('puckc.wasm') || !made.has('puckc.wasm')) differs('puckc.wasm was not compared');
  console.log(`${wrong ? 'FAIL' : 'held'}  ${compared} files compared, puckc.wasm ${made.get('puckc.wasm') ?? 'not made'}`);
  code = wrong || compared === 0 ? 1 : 0;
} catch (error) {
  console.log(`FAIL  ${error.message}`);
}
process.exit(code);
