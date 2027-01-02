// Whether the compiler of a page takes what it built before, by the page's own `system.js`, with no browser. README.md
// says how to run it. It says nothing if all holds, and throws what does not. A compiler that the linker gave no digest
// keeps nothing ([OwnCode]), and then each build of a page is the first one.
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';

const [page, world = 'pinball'] = process.argv.slice(2);
const { Program, unpack } = await import(new URL('../../src/host/web/system.js', import.meta.url));
const [compiler, host, sources, bundle] = await Promise.all(['puckc.wasm', 'host.wasm', 'sources', 'worlds']
  .map(name => readFile(join(page, name))));
const module = await WebAssembly.compile(compiler);
const source = `/worlds/${world}/${world}.puck`;
const is_kept = path => path.startsWith('/out/cache/');

// Builds [world] over the files [kept], with [behind] at the end of its source. Returns what was said of the cache, the
// files that the build left, and the objects of its store.
async function build(kept, behind = '') {
  const files = unpack(bundle, unpack(sources));
  files.put('/web/host.wasm', host);
  const path = files.get(source) ? source : files.list().find(([one]) => one.startsWith(`/worlds/${world}/`))?.[0];
  if (!path) throw Error(`the page has no world ${world}`);
  files.put(path, new TextEncoder().encode(new TextDecoder().decode(files.get(path)) + behind));
  files.take(kept);
  let said = '', asked = false;
  const program = new Program(files, ['puckc', 'run', `/worlds/${world}`, '--out', '/out', '--headless', '--seed', '7',
    '--cache-report'], { say: (kind, text) => { said += text; }, shared: false, run: async () => { asked = true; return 0; } });
  await program.run(module);
  if (!asked) throw Error('the world is not built: ' + said);
  const all = files.list();
  return {
    said, kept: all.filter(([one]) => is_kept(one)),
    objects: all.map(([one]) => one).filter(one => one.includes('/objects/')).sort().join('\n'),
  };
}

const first = await build([]);
if (!first.said.includes(`the plan of ${world} made`)) throw Error('the first build made no plan: ' + first.said);
const again = await build(first.kept);
if (!again.said.includes(`the plan of ${world} taken`)) throw Error('the same build again made all anew: ' + again.said);
if (again.objects !== first.objects) throw Error('a build from the cache has other objects');
// An edit makes its plan anew and proves no line that was proved.
const edited = await build(first.kept, '\nexample { 1 + 1 == 2 }\n');
if (!/ known to hold, 0 decided anew/.test(edited.said)) throw Error('an edit proved lines anew: ' + edited.said);
