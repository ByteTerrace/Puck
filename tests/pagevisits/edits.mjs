// What `puckc format` of a page does with a source that is edited, and stays as long as it was, between its reading and
// its writing, by the page's own `system.js`, with no browser. README.md says how to run it. It says nothing if all
// holds, and throws what does not.
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';

const [page] = process.argv.slice(2);
const { Program, unpack } = await import(new URL('../../src/host/web/system.js', import.meta.url));
const [compiler, sources] = await Promise.all(['puckc.wasm', 'sources'].map(name => readFile(join(page, name))));
const module = await WebAssembly.compile(compiler);

const path = '/worlds/bad/bad.puck';
const text = digit => new TextEncoder().encode(`module Bad\n\nexample {   1 + 1 == ${digit} }\n`);
const files = unpack(sources), said = [];
files.put(path, text(2));
// The edit comes as the command asks a second time which version the file has.
const stamp = files.stamp.bind(files);
let asked = 0;
files.stamp = at => {
  if (at === path && ++asked === 2) files.put(path, text(3));
  return stamp(at);
};
const program = new Program(files, ['puckc', 'format', path], { say: (kind, text) => said.push(text), shared: false });
const code = await program.run(module);
const now = new TextDecoder().decode(files.get(path));
if (asked < 2) throw Error(`the version was asked for ${asked} times:\n${said.join('')}`);
if (now !== new TextDecoder().decode(text(3))) throw Error(`the edit is written over, ${code}:\n${now}${said.join('')}`);
