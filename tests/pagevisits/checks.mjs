// Has the compiler of a page that `puckc page` made build worlds and check them, by the page's own `system.js`, with no
// browser:
//
//     puckc page --out out/page
//     node tests/pagevisits/checks.mjs out/page <folder of a world> ...
//
// Node 24 needs `--experimental-wasm-jspi` in front of the path, and node 26 has no such option and needs none.
//
// Each world gets what `page.js` gives its worker: the files of the bundles `worlds` and `sources`, and the host. It is
// built by `puckc run`, which is over once it asks the page to play, and then checked. What both commands say goes to
// standard output, each behind a line with a NUL in front, which no command writes:
//
//     <NUL>build <world>    what `run` says follows
//     <NUL>built <asked>    1 if it asked the page to play, else 0: a build that fails asks for nothing
//     <NUL>check <world>    what `check` says follows
//     <NUL>checked <code>
//
// It ends with 0 if it came to its end. Whether that is what a native compiler says is for who reads it (`puckc land`).

import { readFile } from 'node:fs/promises';
import { join } from 'node:path';

if (!WebAssembly.Suspending) {
  console.log('this node lets no WebAssembly wait: give it --experimental-wasm-jspi in front of the path, or take a newer one');
  process.exit(2);
}
const [page, ...worlds] = process.argv.slice(2);
const { Program, unpack } = await import(new URL('../../src/host/web/system.js', import.meta.url));

const [compiler, host, sources, bundle] = await Promise.all(['puckc.wasm', 'host.wasm', 'sources', 'worlds']
  .map(name => readFile(join(page, name))));
const module = await WebAssembly.compile(compiler);

const out = text => new Promise(done => process.stdout.write(text, done));

// Runs `puckc` with [args] as the worker of the page does, and returns its exit code and whether it asked to play.
async function puckc(args) {
  const files = unpack(bundle, unpack(sources)), said = [];
  files.put('/web/host.wasm', host);
  let asked = 0, code;
  const program = new Program(files, ['puckc', ...args], {
    say: (kind, text) => said.push(text), shared: false, run: async () => { asked = 1; return 0; },
  });
  try { code = await program.run(module); } catch (error) { said.push(`${error?.stack ?? error}\n`); code = 1; }
  await out(said.join(''));
  return { code, asked };
}

for (const world of worlds) {
  await out(`\n\0build ${world}\n`);
  const built = await puckc(['run', `/worlds/${world}`, '--out', '/out', '--headless']);
  await out(`\n\0built ${built.asked}\n\0check ${world}\n`);
  const checked = await puckc(['check', `/worlds/${world}`, '--one-way']);
  await out(`\n\0checked ${checked.code}\n`);
}
process.exit(0);
