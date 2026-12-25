// Puts into `server` what the extension brings along: the seed of this checkout for each platform, what it knows of the
// library, and the library. The compiler looks for these in the folders above itself.
import { cpSync, rmSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const root = join(here, '../..');
// Another folder with what `puckc seed` makes can be named.
const seed = process.argv[2] ?? join(root, 'bootstrap/seed');
const to = join(here, 'server');

rmSync(to, { recursive: true, force: true });
cpSync(join(seed, 'puckc'), join(to, 'linux-x64/puckc'));
cpSync(join(seed, 'puckc.exe'), join(to, 'win32-x64/puckc.exe'));
cpSync(join(seed, 'lines'), join(to, 'bootstrap/seed/lines'));
cpSync(join(root, 'src/std'), join(to, 'src/std'), { recursive: true, filter: from => !from.endsWith('.md') });
