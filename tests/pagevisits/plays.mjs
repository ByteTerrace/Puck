// Plays each world of a page that `puckc page` made as the page does, by the same `system.js`, with no browser and no
// picture:
//
//     puckc page --out out/page
//     node tests/pagevisits/plays.mjs out/page [<folder of a world> ...]
//
// Node 24 needs `--experimental-wasm-jspi` in front of the path, and node 26 has no such option and needs none.
//
// A page that would not start fails here, for the images of the node and the worlds are placed and called as WebAssembly.
// `run --platform web` and `states` make machine code of them again, so they see neither what an image is given of
// others, nor by which names it is found, nor with which signature it is called. It ends with 0 if every world played.

import { readFile } from 'node:fs/promises';
import { join } from 'node:path';

if (!WebAssembly.Suspending) {
  console.log('this node lets no WebAssembly wait: give it --experimental-wasm-jspi in front of the path, or take a newer one');
  process.exit(2);
}
const page = process.argv[2], ticks = 60;
const { Program, unpack } = await import(new URL('../../src/host/web/system.js', import.meta.url));

// A run without a card, as page.js has it.
const no_picture = Object.fromEntries(['program', 'pipeline', 'made', 'next', 'draw', 'release'].map(name => [name, () => 0]));
no_picture.begin = () => 2;

const host = await readFile(join(page, 'host.wasm'));
const plays = (await readFile(join(page, 'plays'), 'utf8')).trim().split('\n').map(line => line.split(' '));
const wanted = process.argv.slice(3), unknown = wanted.filter(one => !plays.some(([folder]) => folder === one));
for (const one of unknown) console.log(`FAIL ${one}: the page has no such world`);

let wrong = unknown.length;
for (const [folder, name] of new Map(plays)) {
  if (wanted.length && !wanted.includes(folder)) continue;
  const files = unpack(await readFile(join(page, 'play', folder))), said = [];
  const program = new Program(files, ['puck', 'run', `/out/run/${name}`, '--ticks', String(ticks)], {
    say: (kind, text) => said.push(text), shared: false, imports: { gpu: no_picture },
  });
  let code;
  try { code = await program.run(host); } catch (error) { said.push(`${error.stack}\n`); code = 1; }
  // A world that stops does not end the run, and one that never began says no time.
  const text = said.join(''), stopped = text.includes('stopped after tick'), ran = text.includes(`${ticks} instants took`);
  if (code === 0 && ran && !stopped) { console.log(`ok   ${folder}`); continue; }
  wrong++;
  console.log(`FAIL ${folder}: it ended with ${code}\n${text}`);
}
process.exit(wrong ? 1 : 0);
