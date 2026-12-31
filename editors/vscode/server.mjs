// Puts into `server` what the extension brings along: the seed of this checkout for each platform and the sources that it
// builds with (`Checkouts.list_library`). The compiler looks for them in the folders above itself.
import { cpSync, rmSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const root = join(here, '../..');
// Another folder with what `puckc seed` makes can be named.
const seed = process.argv[2] ?? join(root, 'bootstrap/seed');
// And another folder to put it into.
const to = process.argv[3] ?? join(here, 'server');

rmSync(to, { recursive: true, force: true });
cpSync(join(seed, 'puckc'), join(to, 'linux-x64/puckc'));
cpSync(join(seed, 'puckc.exe'), join(to, 'win32-x64/puckc.exe'));
cpSync(join(root, 'src/std'), join(to, 'src/std'), { recursive: true, filter: from => !from.endsWith('.md') });
cpSync(join(root, 'src/compiler/shader_math.puck'), join(to, 'src/compiler/shader_math.puck'));
