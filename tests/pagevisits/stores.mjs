// What the compiler of a page does with a store that has saves and lost its install record, by the page's own
// `system.js`, with no browser. README.md says how to run it. It says nothing if all holds, and throws what does not.
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';

const [page, world = 'harbor'] = process.argv.slice(2);
const { Program, unpack } = await import(new URL('../../src/host/web/system.js', import.meta.url));
const [compiler, host, sources, bundle] = await Promise.all(['puckc.wasm', 'host.wasm', 'sources', 'worlds']
  .map(name => readFile(join(page, name))));
const module = await WebAssembly.compile(compiler);

// Builds [world] over the files [kept], and returns what was said, whether it asked to play, and all files behind it.
async function build(kept) {
  const files = unpack(bundle, unpack(sources)), said = [];
  files.put('/web/host.wasm', host);
  files.take(kept);
  let asked = false;
  const program = new Program(files, ['puckc', 'run', `/worlds/${world}`, '--out', '/out', '--headless'], {
    say: (kind, text) => said.push(text), shared: false, run: async () => { asked = true; return 0; },
  });
  await program.run(module);
  return { said: said.join(''), asked, files: files.list() };
}

const first = await build([]);
if (!first.asked) throw Error('the world is not built: ' + first.said);
const record = path => /^\/out\/run\/[^/]+\/install/.test(path);
const out = first.files.filter(([path]) => path.startsWith('/out/'));
if (!out.some(([path]) => record(path))) throw Error('no install record in ' + out.map(one => one[0]).join(' '));
const root = /^\/out\/run\/[^/]+\//.exec(out.find(([path]) => record(path))[0])[0];
const save = [root + 'saves/00', new Uint8Array([1])];

// With its record a store takes a build however many saves it has.
const again = await build([...out, save]);
if (!again.asked) throw Error('a store with its record and a save is not built: ' + again.said);
// Without it nobody can tell whose the save is, so nothing is made over it.
const lost = await build([...out.filter(([path]) => !record(path)), save]);
if (lost.asked || !lost.said.includes('REL17')) throw Error('a save without a record was built over: ' + lost.said);
// Without a save the record is made again.
const empty = await build(out.filter(([path]) => !record(path)));
if (!empty.asked) throw Error('a store without a record and without saves is not built: ' + empty.said);
