// What the workshop does beside writing and playing: worlds and files of one's own, pausing, and taking a world out. The
// decisions are those of `site_workshop.puck`, and what happens to the files is in `site_files.puck`.

import { Files, Program } from './system.js';
import { desk } from './desk.js';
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

// The browser can reuse a disclosure at the same position for a different directory. Remember the
// path, including its source, rather than the element. Filtering reveals results temporarily.
function folders(hear) {
  const tree = document.querySelector('.desk .files'), filter = document.querySelector('.desk .filter');
  const scope = document.querySelector('.desk .scope'), closed = new Set();
  const key = folder => scope.value + '/' + folder.querySelector('summary').textContent.trim() + '/';
  const restore = file => {
    const chosen = file && scope.value + '/' + file.replace(/^\/(worlds\/)?/, '');
    const searching = !!filter.value.trim();
    // The catalog groups descendants right after their parent. Keep nested closures on reopening it.
    let parent;
    for (const folder of tree.querySelectorAll('details')) {
      const path = key(folder);
      if (chosen?.startsWith(path)) closed.delete(path);
      if (parent && !path.startsWith(parent)) parent = undefined;
      folder.hidden = !!parent;
      folder.open = searching || !closed.has(path);
      if (!parent && !folder.open) parent = path;
    }
  };
  tree.addEventListener('toggle', ({ target }) => {
    if (filter.value.trim() || target.tagName !== 'DETAILS') return;
    const path = key(target);
    if (target.open === !closed.has(path)) return;
    if (target.open) closed.delete(path); else closed.add(path);
    restore();
  }, true);
  filter.addEventListener('input', () => restore());
  hear('shows', ({ file }) => restore(file));
  hear('browses', () => restore());
  return restore;
}

export async function studio(at) {
  const { page, hear, say, worlds, kept } = at;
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

  const packed = async all => (await work(['pack'], all)).written.find(([path]) => path === '/packed.zip')[1];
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
  does('exports', async () => {
    const name = at.picked(), store = await at.store_of();
    if (!store) throw new Failed('The world has an error. Put it right first.');
    const made = await work(['game', name, last(store.path)], store.files.map(([path, bytes]) => ['/store' + path.slice(store.path.length), bytes]));
    const parts = await Promise.all(game_parts.map(async path => [`/pack/${path}`, await at.load(path)]));
    // Another export is another release, for whoever played the one before.
    const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', made.written.find(([path]) => path === `/pack/play/${name}`)[1]));
    const release = [['/pack/version', encode([...digest].map(one => one.toString(16).padStart(2, '0')).join(''))]];
    const title = decode(await at.load('play.html')).replace(/<title>[^<]*/, () => `<title>${name}`).replace('<body', '<body data-alone');
    save_as(`${name}_web.zip`, await packed([...made.written, ...parts, ...release, ['/pack/index.html', encode(title)]]));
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
  hear('steps', () => at.program()?.step(1000 / 60));
  hear('fills', () => at.canvas.parentElement.requestFullscreen?.().then(() => at.canvas.focus()).catch(at.say_error));
  hear('goes', ({ file, line }) => at.editor.tell('go', file, line, 1));
  return toolchain({ ...at, save_as, restore_folders }, desk());
}
