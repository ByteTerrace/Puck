// What the workshop of the website makes of a world for each platform that has a build of its own: the compiler of the
// site packages it, the checks of `studio.js` read the files, and `site_files.wasm` packs them, all under node. README.md
// says how to run it. It says what it held, and ends with 1 and the reason otherwise.
import { spawnSync } from 'node:child_process';
import { mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, relative } from 'node:path';
import { inflateSync } from 'node:zlib';

const [site, puckc, world = 'pinball', kept] = process.argv.slice(2);
if (!puckc) throw Error('expected the folder of the website and the path of puckc');
const { Files, Program, unpack } = await import(new URL('../../src/host/web/system.js', import.meta.url));
const read = name => new Uint8Array(readFileSync(join(site, name)));
const decode = bytes => new TextDecoder().decode(bytes);
class Failed extends Error {}
const script = decode(read('studio.js'));
const begins = script.indexOf('const sha256 ='), ends = script.indexOf('export async function studio(', begins);
if (begins < 0 || ends < 0) throw Error('missing the checks of the workshop');
const { boot_files, desktop_files } = Function('Failed', 'decode',
  script.slice(begins, ends) + '\nreturn { boot_files, desktop_files };')(Failed, decode);
const [compiler, packer] = await Promise.all(['puckc.wasm', 'site_files.wasm'].map(name => WebAssembly.compile(read(name))));

// Runs a program over [given], and returns the files that are there behind it.
async function run(module, args, given) {
  const files = new Files();
  let said = '';
  files.take(given);
  const program = new Program(files, args, { say: (kind, text) => { said += text; }, shared: false });
  const code = await program.run(module);
  if (code !== 0) throw Error(`${args.join(' ')} ended with ${code}:\n${said.slice(-4000)}`);
  return files;
}

// The same sources as `native_game` of the workshop gives.
const base = unpack(inflateSync(read(`code/${world}.zlib`)), unpack(read('sources'))).list(), extra = unpack(read('desktop'));
if (decode(extra.get('/web/desktop-of')) !== decode(read('version'))) throw Error('`desktop` is of another build');
const sources = [...base.filter(([path]) => path.startsWith('/src/')), ...extra.list(),
  ...base.filter(([path]) => path.startsWith(`/worlds/${world}/`))];
const refused = async (what, work) => {
  const why = await work.then(() => 'nothing', error => { if (!(error instanceof Failed)) throw error; return error.message; });
  if (why === 'nothing') throw Error(`${what} was taken for a game`);
};
// Changes the file that ends in [end], or leaves it out.
const without = (files, end) => files.filter(([path]) => !path.endsWith(end));
const changed = (files, end, at, to) => files.map(([path, bytes]) => {
  if (!path.endsWith(end)) return [path, bytes];
  const other = bytes.slice();
  other[at(bytes)] = to(other[at(bytes)]);
  return [path, other];
});
// The seed of a new world is chance, and names its entries. The folder itself and what holds a store are not of a game.
const is_same = path => !/(^|\/)(index-[ab]\/.*|lock|open|running|puck-made|puck-lock)$/.test(path) && !/(^|\/)tmp(\/|$)/.test(path);

const work = mkdtempSync(join(tmpdir(), 'puck-exports-'));
let code = 1;
try {
  for (const platform of ['windows', 'linux', 'uefi']) {
    const since = performance.now(), out = '/out/package';
    const files = await run(compiler, ['puckc', 'package', '/worlds/' + world, '--platform', platform, '--out', out, '--cache-read-only'], sources);
    const took = ((performance.now() - since) / 1000).toFixed(1);
    const made = files.list().filter(([path]) => path.startsWith(out + '/run/'));
    const checked = files => platform === 'uefi' ? boot_files(files) : desktop_files(world, platform, files);
    const all = await checked(made);

    // What the checks are for: each of these would be a ZIP that starts nothing.
    const program = { windows: '/launcher.exe', linux: '/launcher', uefi: '/EFI/BOOT/BOOTx64.EFI' }[platform];
    const host = { windows: '/puck.exe', linux: '/puck', uefi: program }[platform];
    await refused('a build without its program', checked(without(made, program)));
    await refused('a store without its record', checked(without(made, '/install-a')));
    await refused('a store without code', checked(made.filter(([path]) => !path.includes('/code/'))));
    await refused('a program that is none', checked(changed(made, program, () => 0, byte => byte ^ 1)));
    await refused('another host than the record names', checked(changed(made, host, bytes => bytes.length - 1, byte => byte ^ 1)));
    if (platform === 'uefi') {
      await refused('a folder without arguments', checked(without(made, '/arguments.txt')));
      const subsystem = bytes => new DataView(bytes.buffer, bytes.byteOffset).getUint32(60, true) + 92;
      await refused('a program for a console', checked(changed(made, program, subsystem, () => 3)));
      const tops = new Set(all.map(([path]) => path.split('/')[2]));
      if ([...tops].sort().join(' ') !== 'EFI puck') throw Error('the top of the medium has ' + [...tops].join(' '));
    }

    // The same bytes as `puckc package` writes here.
    const folder = join(work, platform);
    const native = spawnSync(puckc, ['package', 'worlds/' + world, '--platform', platform, '--out', folder], { encoding: 'utf8' });
    if (native.status !== 0) throw Error(`puckc package --platform ${platform} ended with ${native.status}:\n${native.stderr}`);
    const there = new Map(readdirSync(join(folder, 'run'), { recursive: true, withFileTypes: true }).filter(one => one.isFile())
      .map(one => join(one.parentPath, one.name)).map(path => [relative(join(folder, 'run'), path).replaceAll('\\', '/'), readFileSync(path)]));
    const here = new Map(made.map(([path, bytes]) => [path.slice((out + '/run/').length), bytes]));
    let compared = 0;
    for (const path of new Set([...there.keys(), ...here.keys()])) {
      if (!is_same(path)) continue;
      if (!there.has(path) || !here.has(path)) throw Error(`${platform}: only ${here.has(path) ? 'the page' : 'puckc'} made ${path}`);
      if (!there.get(path).equals(here.get(path))) throw Error(`${platform}: ${path} differs from that of puckc`);
      compared++;
    }
    if (![...there.keys()].some(path => path.endsWith(program) && is_same(path))) throw Error(`${platform}: no program was compared`);

    const zip = (await run(packer, ['site_files', 'pack'], all)).get('/out/packed.zip');
    if (!zip?.length) throw Error('no ZIP was packed');
    if (kept) writeFileSync(join(kept, `${world}_${platform}_x86-64.zip`), zip);
    console.log(`held  ${platform}: ${compared} files as puckc makes them, built in ${took} s, ${zip.length} bytes as a ZIP`);
  }
  code = 0;
} catch (error) {
  console.log(`FAIL  ${error.stack}`);
} finally {
  rmSync(work, { recursive: true, force: true });
}
process.exit(code);
