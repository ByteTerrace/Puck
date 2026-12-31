// A page has the sources of the compiler, `tree`, only if `puckc page` was asked for them. README.md beside this has the
// command. It takes nothing but node:
//
//     node tests/pagevisits/holds.mjs <puckc> <folder for the page> [<options of puckc> ...]
//
// It runs in the checkout. Both pages are made in one folder, so that the second has to take away what the first wrote.

import { spawnSync } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';

const [puckc, folder, ...options] = process.argv.slice(2);
if (!folder) throw new Error('expected puckc and a folder for the page');

const make = words => {
  const made = spawnSync(puckc, ['page', ...words, '--out', folder, ...options], { encoding: 'utf8', maxBuffer: 1 << 26 });
  if (made.status === 0) return;
  console.log(`FAIL  puckc page ${words.join(' ')} ended with ${made.status}:\n${`${made.stdout}${made.stderr}`.slice(-2000)}`);
  process.exit(1);
};
const fail = text => {
  console.log(`FAIL  ${text}`);
  process.exit(1);
};
const tree = join(folder, 'tree');

make(['--compiler-sources']);
if (!existsSync(tree)) fail('a page made with --compiler-sources has no tree');
const version = readFileSync(join(folder, 'version'), 'utf8');
if (!readFileSync(tree, 'utf8').startsWith(`/web/tree-of ${version.length}\n${version}`)) fail('tree is not that of its page');
make([]);
if (existsSync(tree)) fail('a page made without --compiler-sources has a tree');
