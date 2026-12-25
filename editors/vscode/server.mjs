// Puts into `server` what the extension brings along: this checkout's compiler, linked for each platform by the seed,
// and the library that it reads. The compiler looks for the library in the folders above itself.
import { execFileSync } from 'node:child_process';
import { cpSync, mkdirSync, rmSync, statSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const root = join(here, '../..');
const seed = join(root, 'bootstrap/seed', process.platform === 'win32' ? 'puckc.exe' : 'puckc');
const stub = one => `src/stub/${one}`;
const parts = ['src/puckc', 'src/compiler', 'src/std', ...['gates', 'faults', 'cas', 'installs', 'terminal'].map(one => stub(`${one}.puck`)), stub('test-root/root.puck')];

rmSync(join(here, 'server'), { recursive: true, force: true });
for (const [platform, system, name] of [['linux', 'linux-x64/puckc', 'linux'], ['windows', 'win32-x64/puckc.exe', 'win']]) {
  const to = join(here, 'server', system);
  mkdirSync(dirname(to), { recursive: true });
  execFileSync(seed, ['link', ...parts, stub(name), '--platform', platform, '--out', to], { cwd: root, stdio: 'inherit' });
  console.log(`${system}: ${statSync(to).size} bytes`);
}
// What the lines with `=>` of the library follow from, which takes seconds to find out anew.
mkdirSync(join(here, 'server/bootstrap/seed'), { recursive: true });
cpSync(join(root, 'bootstrap/seed/lines'), join(here, 'server/bootstrap/seed/lines'));
cpSync(join(root, 'src/std'), join(here, 'server/src/std'), { recursive: true, filter: from => !from.endsWith('.md') });
