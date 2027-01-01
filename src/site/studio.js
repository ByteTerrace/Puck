// What the workshop does beside writing and playing: worlds and files of one's own, pausing, and taking a world out. The
// decisions are those of `site_workshop.puck`, and what happens to the files is in `site_files.puck`.

import { Files, Program, unpack } from './system.js';
import { desk, settings } from './desk.js';
import { toolchain } from './toolchain.js';
export { page } from './site_workshop.js';

const encode = text => new TextEncoder().encode(text), decode = bytes => new TextDecoder().decode(bytes);
// What a page needs that only plays. The program of it is `site_game.puck`.
const game_parts = [
  'page.js', 'system.js', 'card.js', 'interface.js', 'host.wasm', 'panel.js', 'site_game.js', 'site_game.css',
  'site_game.wasm', 'puck-32.png',
];

const is_new = new URLSearchParams(location.search).has('new');
const shows_all = new URLSearchParams(location.search).has('worlds');
// A world in the address: `#world=<name>.<its sources as a ZIP, in base64url>`. It is read before the address changes.
const brought = /^#world=([a-z][a-z0-9_]*)\.([\w-]+)$/.exec(location.hash);
const to_text = bytes => {
  let text = '';
  for (let at = 0; at < bytes.length; at += 8192) text += String.fromCharCode(...bytes.subarray(at, at + 8192));
  return btoa(text).replaceAll('+', '-').replaceAll('/', '_').replaceAll('=', '');
};
const from_text = text => Uint8Array.from(atob(text.replaceAll('-', '+').replaceAll('_', '/')), c => c.charCodeAt(0));
// Messengers cut a link that is much longer.
const long_link = 8000;

// What the dialog tells whoever asked. Anything else that goes wrong is a mistake of the page, for its console.
class Failed extends Error {}

// Browsers can reuse a disclosure at the same position for a different directory.
// Remember the path within its source list. Filtering only expands it temporarily.
function folders(hear) {
  const tree = document.querySelector('.desk .files'), filter = document.querySelector('.desk .filter');
  const scope = document.querySelector('.desk .scope'), opened = new Map();
  const restore = file => {
    const chosen = file?.replace(/^\/(worlds\/)?/, '');
    const searching = !!filter.value.trim();
    for (const folder of tree.querySelectorAll('details')) {
      const summary = folder.firstElementChild, parent = folder.parentElement;
      const path = (parent === tree ? '' : parent.dataset.path) + summary.textContent + '/';
      folder.dataset.path = path;
      const key = scope.value + '/' + path;
      const count = folder.querySelectorAll('button').length;
      summary.title = path + ' · ' + count + (count === 1 ? ' file' : ' files');
      summary.dataset.count = String(count);
      if (chosen?.startsWith(path)) opened.set(key, true);
      folder.open = searching || (opened.get(key) ?? parent === tree);
    }
    if (file) tree.querySelector('button[aria-pressed=true]')?.scrollIntoView({ block: 'nearest' });
  };
  tree.addEventListener('toggle', ({ target }) => {
    if (filter.value.trim() || target.tagName !== 'DETAILS' || !target.dataset.path) return;
    opened.set(scope.value + '/' + target.dataset.path, target.open);
  }, true);
  tree.addEventListener('keydown', event => {
    const row = event.target;
    if (event.altKey || event.ctrlKey || event.metaKey || !row.matches('button, summary')) return;
    const folder = row.closest('details');
    if (!folder) return;
    if (!['ArrowRight', 'ArrowLeft', 'ArrowUp', 'ArrowDown', 'Home', 'End'].includes(event.key)) return;
    const isFolder = row.tagName === 'SUMMARY';
    // Closed details can still give their children layout boxes. Only the summary is reachable.
    const rows = document.createTreeWalker(tree, NodeFilter.SHOW_ELEMENT, node => {
      if (node.tagName === 'SUMMARY') return NodeFilter.FILTER_ACCEPT;
      if (node.parentElement !== tree && !node.parentElement.open) return NodeFilter.FILTER_REJECT;
      if (node.tagName === 'DETAILS') return node.querySelector('button') ? NodeFilter.FILTER_SKIP : NodeFilter.FILTER_REJECT;
      return node.tagName === 'BUTTON' ? NodeFilter.FILTER_ACCEPT : NodeFilter.FILTER_REJECT;
    });
    rows.currentNode = row;
    let next;
    switch (event.key) {
      case 'ArrowRight':
        if (isFolder && !folder.open) folder.open = true;
        else if (isFolder) next = rows.nextNode();
        break;
      case 'ArrowLeft':
        if (isFolder && folder.open) folder.open = false;
        else next = (isFolder ? folder.parentElement.closest('details') : folder)?.firstElementChild;
        break;
      case 'ArrowUp': next = rows.previousNode(); break;
      case 'ArrowDown': next = rows.nextNode(); break;
      case 'Home': rows.currentNode = tree; next = rows.firstChild(); break;
      case 'End': rows.currentNode = tree; next = rows.lastChild(); break;
      default: return;
    }
    event.preventDefault();
    next?.focus();
  });
  filter.addEventListener('input', () => queueMicrotask(() => restore()));
  // World files also change on initial load, rename, import and deletion.
  new MutationObserver(() => restore()).observe(tree, { childList: true, subtree: true, characterData: true });
  hear('shows', ({ file }) => restore(file));
  hear('browses', () => restore());
  return restore;
}

// A portable store is rooted at the launcher. Keep the install records and their relative
// paths together. A compiler that stopped after writing only some of them has no game to ship.
async function desktop_files(name, platform, files) {
  const windows = platform === 'windows', suffix = windows ? '.exe' : '';
  const root = files.find(([path]) => path.endsWith('/launcher' + suffix))?.[0].split('/').slice(0, -1).join('/');
  if (!root) throw new Failed('The compiler did not produce a launcher.');
  const store = new Map(files.filter(([path]) => path.startsWith(root + '/'))
    .map(([path, bytes]) => [path.slice(root.length + 1), bytes]));
  const paths = [...store.keys()];
  const host = paths.find(path => path.startsWith('hosts/') && path.endsWith('/puck' + suffix));
  if (!host || !store.get('install-a')?.length || !paths.some(path => path.startsWith('objects/')) ||
      !paths.some(path => path.startsWith('code/x86-64/'))) throw new Failed('The game store is incomplete.');
  for (const path of [host, 'launcher' + suffix]) {
    const bytes = store.get(path);
    const header = new DataView(bytes.buffer, bytes.byteOffset, bytes.length);
    const pe = windows && bytes.length >= 64 && header.getUint16(0) === 0x4d5a ? header.getUint32(60, true) : -1;
    const valid = windows ? pe >= 0 && pe + 6 <= bytes.length && header.getUint32(pe, true) === 0x4550 &&
      header.getUint16(pe + 4, true) === 0x8664 : bytes.length >= 20 && header.getUint32(0) === 0x7f454c46 &&
      bytes[4] === 2 && bytes[5] === 1 && header.getUint16(18, true) === 62;
    if (!valid) throw new Failed('Unexpected executable format for ' + path + '.');
  }
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', store.get(host)));
  if (Array.from(digest, n => n.toString(16).padStart(2, '0')).join('') !== host.split('/')[1]) {
    throw new Failed('The host does not match the build.');
  }
  return [...store].filter(([path]) => !['running', 'open', 'lock'].includes(path))
    .map(([path, bytes]) => [`/pack/${name}/${path}`, bytes]);
}

export async function studio(at) {
  const { page, hear, say, worlds, kept } = at;
  settings(at.defaults);
  const restore_folders = folders(hear);
  // One that did not come is asked for again.
  const code = () => studio.code ??= WebAssembly.compileStreaming(fetch('site_files.wasm')).catch(error => { studio.code = undefined; throw error; });

  // Runs `site_files` over [given], and returns the files that it wrote and what it said.
  const work = async (words, given) => {
    const files = new Files(), written = [], said = [], wrong = [];
    files.take(given);
    files.listeners.push(all => written.push(...all));
    const program = new Program(files, ['site_files', ...words], { say: (kind, text) => (kind === 1 ? said : wrong).push(text) });
    const ended = await program.run(await code());
    files.tell();
    if (ended !== 0) throw new Failed(wrong.join('').trim() || 'That did not work.');
    return { written, said: said.join('') };
  };
  const sources_of = name => at.list().filter(([path]) => path.startsWith(`/worlds/${worlds.get(name).folder}/`) && path.endsWith('.puck'));
  const save_as = (name, bytes) => {
    const link = document.createElement('a');
    link.href = URL.createObjectURL(new Blob([bytes]));
    link.download = name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 60000);
  };
  // One thing after the other, and each says when it is over.
  let before = Promise.resolve();
  const leaves = ['packs', 'exports', 'links'];
  const does = (name, act) => hear(name, detail => {
    before = before.then(() => {
      // What a later step made is not for an earlier undo.
      if (!leaves.includes(name)) tells('');
      return act(detail);
    }).catch(error => {
      page.tell('failed', error instanceof Failed ? error.message : 'That did not work. The console says more.');
      if (!(error instanceof Failed)) at.say_error(error);
    }).finally(() => page.tell('done', name));
  });
  const take = (name, made) => {
    at.add_own(name);
    at.change(made.written, true);
    at.tell_worlds();
    at.go(name);
  };

  // What the last step can be taken back with. A later step takes its place, and so does an edit unless [stays].
  let back = null;
  const tells = (text, undo = null, stays = false) => { back = undo; page.tell('notice', text, !!undo, stays); };
  // How the sources of the world are now, to have them like that again.
  const stand = (begins = false) => {
    const name = at.picked(), { own } = worlds.get(name), all = sources_of(name);
    return () => {
      if (own) at.add_own(name);
      at.change([...sources_of(name).filter(([path]) => !all.some(([other]) => other === path)).map(([path]) => [path, null]), ...all], begins);
      at.tell_worlds();
      return name;
    };
  };
  const last = path => path.split('/').pop();
  // The editor shows files of other worlds and of the library too, and those are not for renaming or deleting.
  const only_own = path => {
    const { folder, own } = worlds.get(at.picked());
    if (!own || !path.startsWith(`/worlds/${folder}/`)) throw new Failed('This file is not one of this world.');
  };
  hear('undoes', () => {
    const undo = back;
    back = null;
    if (undo) before = before.then(undo).catch(at.say_error);
  });

  // ---- Worlds

  does('makes', async ({ file, text }) => {
    if (text) take(file, await work(['copy', worlds.get(text).folder, file], sources_of(text)));
    else take(file, await work(['new', file], [['/starter.puck', await at.load('starter.puck')]]));
  });
  // The world moves with its save. Its sources stay as they are.
  does('names', async ({ file, text }) => {
    const name = at.picked(), from = `/worlds/${name}/`, root = at.own_root(name);
    await at.stop();
    const own = sources_of(name), saves = await kept.read(root);
    at.drop_own(name);
    at.add_own(text);
    at.change([...own.map(([path]) => [path, null]), ...own.map(([path, bytes]) => [`/worlds/${text}/${path.slice(from.length)}`, bytes])], true);
    kept.write([...saves.map(([path]) => [path, null]), ...saves.map(([path, bytes]) => [at.own_root(text) + path.slice(root.length), bytes])]);
    at.tell_worlds();
    at.go(text);
  });
  does('deletes', async () => {
    const name = at.picked(), undo = stand(true);
    await at.stop();
    const saves = await kept.read(`/out/own/${name}/`);
    at.change(sources_of(name).map(([path]) => [path, null]), true);
    kept.clear(`/out/own/${name}/`);
    at.drop_own(name);
    at.tell_worlds();
    at.go([...worlds.keys()][0]);
    tells(`Deleted the world ${name}.`, () => { kept.write(saves); at.go(undo()); }, true);
  });
  // The sources as the page has them take the place of the edits.
  does('restores', async () => {
    const front = `/worlds/${worlds.get(at.picked()).folder}/`;
    const first = at.first_sources().list().filter(([path]) => path.startsWith(front));
    const gone = sources_of(at.picked()).filter(([path]) => !first.some(([other]) => other === path)).map(([path]) => [path, null]);
    const undo = stand(true);
    at.restore([...gone, ...first]);
    // What was built of the edits is in the browser still.
    at.go(at.picked(), true);
    tells(`${at.picked()} is the sample again.`, () => at.go(undo()));
  });

  // ---- Files

  does('adds', async ({ file }) => {
    const made = await work(['file', file], []);
    at.change(made.written);
    at.show(file);
  });
  // The module goes by the new name too, in all sources of the world, if it had the name of the file. The compiler then
  // also moves the file, to a name that follows from the module, and here it goes where the author wants it.
  does('moves', async ({ file, text, was, name }) => {
    only_own(file);
    const all = () => sources_of(at.picked()), before = all();
    const told = await work(['module', file], before), undo = stand();
    if (told.said === was && was !== name) await at.command(`rename ${was} ${name} /worlds/${worlds.get(at.picked()).folder}`);
    const moved = all().find(([path]) => !before.some(([other]) => other === path));
    const bytes = (moved ?? all().find(([path]) => path === file))?.[1];
    if (!bytes) return;
    at.change([...(moved ? [[moved[0], null]] : []), [file, null], [text, bytes]]);
    at.show(text);
    const others = all().filter(([path, bytes]) => path !== text && before.some(([other, were]) => other === path && decode(were) !== decode(bytes)));
    const too = others.length ? `, and the module in ${others.length} other file${others.length > 1 ? 's' : ''}` : '';
    tells(`Renamed ${last(file)} to ${last(text)}${too}.`, () => { undo(); at.show(file); });
  });
  does('drops', async ({ file }) => {
    only_own(file);
    const name = at.picked(), bytes = at.list().find(([path]) => path === file)[1];
    at.change([[file, null]]);
    const left = at.sources();
    if (left.length) at.show(left[0]);
    // The file alone comes back, and the edits of others since then stay.
    tells(`Deleted ${last(file)}.`, () => {
      at.change([[file, bytes]]);
      if (at.picked() !== name) at.go(name);
      at.show(file);
    }, true);
  });

  // ---- Out and in

  const packed = async all => (await work(['pack'], all)).written.find(([path]) => path === '/out/packed.zip')[1];
  const packed_sources = name => packed(sources_of(name).map(([path, bytes]) => [`/pack/${name}/${last(path)}`, bytes]));
  does('packs', async () => save_as(`${at.picked()}.zip`, await packed_sources(at.picked())));
  does('links', async () => {
    const name = at.picked(), front = location.origin + location.pathname, is_edited = sources_of(name).some(([path]) => at.is_edited(path));
    // A sample as the page has it needs no more than its name.
    const link = is_edited ? `${front}#world=${name}.${to_text(await packed_sources(name))}` : `${front}?world=${name}`;
    try { await navigator.clipboard.writeText(link); } catch { throw new Failed('The browser did not let me copy the link.'); }
    const many = link.length > long_link ? ` It has ${link.length.toLocaleString('en')} characters, which some messengers cut. A ZIP file always arrives whole.` : '';
    tells(`Copied a link to ${name} as it is now.${many}`);
  });
  let cancel_export, download;
  const ready = (name, bytes) => {
    download = { name, bytes };
    page.tell('download', name);
  };
  hear('downloads', () => { if (download) save_as(download.name, download.bytes); });
  hear('forgets_export', () => { download = null; });
  hear('cancels_export', () => cancel_export?.());
  const desktop = async platform => {
    const name = at.picked(), folder = '/worlds/' + worlds.get(name).folder;
    const sources = at.list().filter(([path]) => path.startsWith(folder + '/'));
    const build = tools.active;
    const resume = at.suspend_editing();
    const started = performance.now();
    let stage;
    const status = step => {
      stage = step;
      const seconds = Math.floor((performance.now() - started) / 1000);
      page.tell('exporting', step + ' · ' + Math.floor(seconds / 60) + ':' + String(seconds % 60).padStart(2, '0'));
    };
    const clock = setInterval(() => status(stage), 1000);
    let job, timer, transcript = '';
    const stopped = new Promise((_, reject) => {
      cancel_export = () => reject(new Failed('Build cancelled.'));
      timer = setTimeout(() => reject(new Failed('The desktop build timed out.')), 10 * 60 * 1000);
    });
    const wait = task => Promise.race([task, stopped]);
    try {
      status('Loading desktop sources…');
      const [{ files }, extra] = await wait(Promise.all([at.author_parts(), at.load('desktop').then(bytes => unpack(bytes))]))
        .catch(error => { throw error instanceof Failed ? error : new Failed('Could not load desktop sources. Retry or reload the page.'); });
      if (decode(extra.get('/web/desktop-of')) !== at.version) throw new Failed('Sources changed. Reload this page.');
      const library = files.list().filter(([path]) => path.startsWith('/src/'));
      const output = new Files(), out = '/out/package';
      const args = ['package', folder, '--platform', platform, '--out', out, '--cache-read-only'];
      status('Starting the compiler…');
      job = await at.compile(args, [...library, ...extra.list(), ...sources], changes => {
        output.take(changes.filter(([path]) => path.startsWith(out + '/run/')));
      }, (kind, text) => {
        transcript += text;
        if (/^Building the (game|runtime node|native host|launcher)$/.test(text.trim())) status(text.trim() + '…');
      }, build);
      const result = await wait(job.done);
      if (result) {
        const lines = transcript.trim().split('\n');
        const first = lines.find(line => /: error\b|^error\b|^refused|^RuntimeError|memory/i.test(line)) ?? lines.at(-1);
        page.tell('tool_log', 2, transcript.slice(-4096));
        if (/could not allocate memory|too little memory/i.test(transcript)) {
          throw new Failed('The browser ran out of memory. Close unused tabs and reopen the workshop.');
        }
        throw new Failed(first || 'Desktop build failed. See Console.');
      }
      for (const line of new Set(transcript.split('\n').filter(line => line.includes('not judged whole')))) {
        page.tell('tool_log', 2, line + '\n');
      }
      status('Checking the game files…');
      const all = await wait(desktop_files(name, platform, output.list()));
      status('Packing the ZIP…');
      let bytes, problem = '';
      job = at.run_command(await wait(code()), ['site_files', 'pack'], all, changes => {
        for (const [path, data] of changes) if (path === '/out/packed.zip') bytes = data;
      }, (_, text) => { problem += text; });
      if (await wait(job.done) || !bytes?.length) throw new Failed(problem.trim() || 'Could not pack the game files.');
      ready(`${name}_${platform}_x86-64.zip`, bytes);
      page.tell('tool_log', at.own_word, `Packed ${all.length} files for ${platform} (${bytes.length} bytes).\n`);
    } finally {
      clearInterval(clock);
      clearTimeout(timer);
      job?.worker.terminate();
      cancel_export = null;
      resume();
    }
  };
  does('exports', async ({ text }) => {
    if (text) return desktop(text);
    page.tell('exporting', 'Building the web game…');
    const name = at.picked(), store = await at.store_of();
    if (!store) throw new Failed('The world has an error. Put it right first.');
    const made = await work(['game', name, last(store.path)], store.files.map(([path, bytes]) => ['/store' + path.slice(store.path.length), bytes]));
    const parts = await Promise.all(game_parts.map(async path => [`/pack/${path}`, await at.load(path)]));
    // Another export is another release, for whoever played the one before.
    const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', made.written.find(([path]) => path === `/pack/play/${name}`)[1]));
    const release = [['/pack/version', encode([...digest].map(one => one.toString(16).padStart(2, '0')).join(''))]];
    const title = decode(await at.load('play.html')).replace(/<title>[^<]*/, () => `<title>${name}`).replace('<body', '<body data-alone');
    ready(`${name}_web.zip`, await packed([...made.written, ...parts, ...release, ['/pack/index.html', encode(title)]]));
  });
  // A ZIP of sources, or one source.
  does('takes', async ({ file }) => {
    const given = page.files.get('source');
    if (!given) throw new Failed('Choose a file first.');
    const bytes = new Uint8Array(await given.arrayBuffer());
    take(file, await (/\.puck$/i.test(given.name) ? work(['single', file], [['/given.puck', bytes]]) : work(['unpack', file], [['/given.zip', bytes]])));
    page.files.clear();
  });

  does('brings', async ({ file }) => {
    let bytes;
    try { bytes = from_text(brought[2]); } catch { throw new Failed('The link is not whole.'); }
    take(file, await work(['unpack', file], [['/given.zip', bytes]]));
  });
  // What each world is, in the first sentence of its source.
  let are_told = false;
  hear('lists', () => {
    if (are_told) return;
    are_told = true;
    work(['tell', ...[...worlds].filter(([, { own }]) => !own).map(([name]) => name)], at.list().filter(([path]) => path.startsWith('/worlds/')))
      .then(({ said }) => page.tell('about', said)).catch(at.say_error);
  });
  hear('forgets', () => page.files.clear());
  const fault = at.picture_fault();
  if (fault) tells(`${fault}. The game runs, and nobody sees it.`);
  // The first page leads here to begin a world, and a link brings one.
  if (brought) page.tell('brought', brought[1]);
  else if (is_new) page.tell('new');
  else if (shows_all) page.tell('all');
  for (const name of ['focusin', 'focusout']) document.addEventListener(name, () => setTimeout(() => page.tell('played', at.is_played())));
  page.tell('played', at.is_played());

  // ---- The world that plays

  hear('holds', ({ is_yes }) => at.hold(is_yes));
  hear('focuses', () => at.focus());
  // The game and the editor keep their keys from the panel, and F6 is for it also there.
  document.addEventListener('keydown', event => {
    if (event.key !== 'F6' || (!at.is_played() && event.target !== at.editor)) return;
    event.preventDefault();
    event.stopPropagation();
    at.hold(!at.held());
    // The way out of a game that has all keys.
    if (at.held() && at.is_played()) at.editor.tell('focus');
    page.tell('held', at.held());
  }, true);
  hear('steps', at.step);
  hear('fills', () => at.canvas.parentElement.requestFullscreen?.().then(() => at.canvas.focus()).catch(at.say_error));
  hear('goes', ({ file, line }) => at.editor.tell('go', file, line, 1));
  const tools = toolchain({ ...at, save_as, restore_folders }, desk());
  return tools;
}
