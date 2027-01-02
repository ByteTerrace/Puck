// From the checkout root, run `node src/temp/workshop.mjs`. In the directory it prints,
// build the site as in src/site/README.md. Serve the result on loopback only.
// Open workshop.html?source&world=game, venture or doom. Use separate ports to
// edit simultaneously. Choose the game data in the browser. Never ship this build.
import { execFileSync } from 'node:child_process';
import { copyFileSync, mkdirSync, mkdtempSync, readFileSync } from 'node:fs';
import { dirname } from 'node:path';

// Prepare a private build tree. None of the larger reservations belong in ordinary games.
const paths = execFileSync('git', ['ls-files', '-z', '--', 'bootstrap/seed', 'explain', 'programs',
  'spec', 'src', 'targets', 'tools/site', 'tools/interfaces', 'worlds', 'README.md'],
  { encoding: 'utf8', maxBuffer: 8 << 20 }).split('\0').filter(Boolean);
const worlds = [
  ['n64/000', 'rogue', 'games.puck'],
  ['gcn/000/play', 'pikmin', 'ventures.puck'],
  ['pc/000', 'doom', 'doom.puck'],
];
mkdirSync('out', { recursive: true });
const root = mkdtempSync('out/workshop-');
const copies = new Map(paths.filter(file => !file.startsWith('src/temp/')).map(file => [file, file]));
for (const [from, folder, entry] of worlds) {
  const prefix = 'src/temp/' + from + '/';
  const dest = 'worlds/' + folder + '/';
  if (paths.some(file => file.startsWith(dest))) throw Error('World already exists: ' + folder);
  for (const path of paths) {
    if (!path.startsWith(prefix)) continue;
    const file = path.slice(prefix.length);
    if (file.includes('/') || !file.endsWith('.puck')) continue;
    // The cartridge tests have independent entry points alongside the game.
    if (file !== entry && /^world\s/m.test(readFileSync(path, 'utf8'))) continue;
    copies.set(path, dest + file);
  }
  if (!copies.has(prefix + entry)) throw Error('Missing ' + prefix + entry);
}
for (const [file, to] of copies) {
  mkdirSync(root + '/' + dirname(to), { recursive: true });
  copyFileSync(file, root + '/' + to);
}
execFileSync('git', ['apply', '--directory=' + root, 'src/temp/workshop.patch']);
console.log(root);
