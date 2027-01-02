// What the workshop does beside writing and playing: worlds and files of one's own, pausing, and taking a world out. The
// decisions are those of `site_workshop.puck`, and what happens to the files is in `site_files.puck`.

import { Files, sameSource, unpack } from './system.js';
import { toolchain } from './toolchain.js';
import { github } from './github.js';
import { titleOf } from './names.js';
export { page } from './site_workshop.js';

const encode = text => new TextEncoder().encode(text), decode = bytes => new TextDecoder().decode(bytes);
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

// What stays in the browser of what somebody sets, by a name. A browser can refuse that, and then it lasts as long as the tab.
function stored(name) {
  try { return JSON.parse(localStorage.getItem(name)); } catch { return null; }
}
function store(name, value) {
  try { localStorage.setItem(name, JSON.stringify(value)); return true; } catch { return false; }
}

// The switches of the sheet `Settings`.
function settings({ page, hear, editor, has_map, defaults }) {
  const name = 'puck.workshop.defaults', saved = stored(name);
  let sets = {
    pauseOnLoad: saved?.pauseOnLoad !== false, expandHovers: saved?.expandHovers !== false, browserMenu: saved?.browserMenu === true,
  };
  const show = () => page.tell('sets', sets.expandHovers, has_map(), sets.pauseOnLoad, sets.browserMenu);
  hear('prefers', ({ text }) => {
    const [expandHovers, minimap, pauseOnLoad, browserMenu] = [...text].map(one => one === '1');
    sets = { pauseOnLoad, expandHovers, browserMenu };
    defaults({ ...sets, minimap });
    page.tell('forgets_sets', !store(name, sets));
    show();
  });
  editor.addEventListener('sets', show);
  defaults({ ...sets, minimap: has_map() });
  show();
}

// How the panes stand, which `workshop.js` has shown already.
function docks({ page, hear }) {
  const saved = stored('puck.workshop.layout');
  if (Array.isArray(saved)) page.tell('docks', saved.join(' '));
  const keep = () => store('puck.workshop.cells', [...document.querySelectorAll('.panes > section')].map(one => one.dataset.at ?? ''));
  hear('arranges', ({ text }) => {
    const [side, order, ...sizes] = text.split(' ');
    store('puck.workshop.layout', [side, order, ...sizes.map(Number)]);
    keep();
  });
  keep();
}

// Whether fingers write here. Then the code is only read until somebody asks for the keyboard, so that a tap can select.
function fingers({ page, hear, editor, editable }) {
  const coarse = matchMedia('(pointer: coarse)'), viewport = window.visualViewport;
  let has = coarse.matches, path;
  // Some phones shrink only the visual viewport when their keyboard opens. Leave pinch zoom alone, and keep what lies at
  // the lower edge within reach.
  const fit = () => {
    if (has && viewport?.scale === 1) document.body.style.maxHeight = viewport.height + 'px';
    else document.body.style.removeProperty('max-height');
  };
  const turn = now => {
    has = now;
    page.tell('fingers', has);
    editor.tell('reading', has);
    fit();
  };
  coarse.onchange = () => turn(coarse.matches);
  editor.shadowRoot.addEventListener('pointerdown', event => {
    if (!has && event.pointerType === 'touch') turn(true);
    else if (has && !coarse.matches && event.pointerType === 'mouse') turn(false);
  }, true);
  hear('edits', ({ is_yes }) => {
    // A phone may have focused the code already. It opens the keyboard only for a focus that this tap gives.
    editor.shadowRoot.activeElement?.blur();
    editor.tell('reading', has && !is_yes);
    if (is_yes) editor.tell('focus');
  });
  viewport?.addEventListener('resize', fit);
  turn(has);
  return file => {
    if (file === path) return;
    path = file;
    page.tell('editable', editable(file));
    editor.tell('reading', has);
  };
}

// The list of commands is that of the editor, and the page shows it.
function commands({ page, hear, editor }) {
  editor.addEventListener('commands', event => {
    event.stopPropagation();
    page.tell('commands', event.detail.text);
  });
  editor.tell('picker', 'header');
  hear('commands', () => editor.tell('picker', 'commands'));
  hear('filters', ({ text }) => editor.tell('command', 'filter', text));
  hear('takes_command', ({ line }) => editor.tell('command', 'take', String(line)));
  hear('leaves_commands', () => editor.tell('picker', 'dismiss'));
}

// Which files differ from what they were. Saving is another matter: a file leaves the list when it has its first bytes
// again, even if the browser still has an edit for it.
function changes(at) {
  const { page, hear, worlds, originals } = at, states = new Map();
  let scope = '', drafts = [], compared;
  const draw = () => {
    const world = worlds.get(at.picked());
    if (!world) return;
    const front = '/worlds/' + world.folder + '/';
    const all = scope ? (drafts ?? []).map(path => 'M ' + path)
      : [...states].filter(([path]) => path.startsWith(front)).map(([path, state]) => state + ' ' + path);
    page.tell('changes', all.sort((a, b) => a.slice(2) < b.slice(2) ? -1 : 1).join('\n'));
  };
  const own = {
    // What a file was and is, or nothing where that is the same.
    read: () => undefined,
    show(path) {
      compared = path;
      const { before, after, label } = own.read(path) ?? { label: '' };
      const text = bytes => bytes ? new TextDecoder('utf-8', { ignoreBOM: true }).decode(bytes) : '';
      try { page.tell('compared', path, label, !!before, text(before), !!after, text(after)); }
      catch { page.tell('notice', 'This file is too long to compare.', false, false); }
    },
    updated: path => { if (path === compared) own.show(path); },
    changed(all) {
      let is_other = false;
      for (const [path, bytes] of all) {
        if (!path.endsWith('.puck')) continue;
        const old = originals.get(path);
        const state = old && !bytes ? 'D' : !old && bytes ? 'A' : old && !sameSource(bytes, old) ? 'M' : undefined;
        if (states.get(path) !== state) {
          if (state) states.set(path, state); else states.delete(path);
          is_other = true;
        }
        own.updated(path);
      }
      if (is_other && !scope) draw();
    },
    browse(name, paths) { scope = name; drafts = paths; draw(); },
    // New and imported worlds start without changes. A move carries the first version with it.
    begin(name, sources) {
      const front = '/worlds/' + name + '/';
      for (const path of originals.keys()) if (path.startsWith(front)) originals.delete(path);
      for (const path of states.keys()) if (path.startsWith(front)) states.delete(path);
      for (const [path, bytes] of sources) originals.set(path, bytes);
    },
    draw,
  };
  hear('compares', ({ file }) => own.show(file));
  own.changed(at.edits);
  return own;
}

export async function studio(at) {
  const { page, hear, say, worlds, kept } = at;
  settings(at);
  docks(at);
  commands(at);
  const turn_to = fingers(at);
  // One that did not come is asked for again.
  const code = () => studio.code ??= WebAssembly.compileStreaming(fetch('site_files.wasm')).catch(error => { studio.code = undefined; throw error; });

  // Keep compression off the UI thread, including source backups and shared links.
  const work = async (words, given, task) => {
    const written = [], said = [], wrong = [];
    const module = await (task ? task.wait(code()) : code());
    const worker = at.run_command(module, ['site_files', ...words], given,
      all => written.push(...all), (kind, text) => (kind === 1 ? said : wrong).push(text));
    const ended = await (task ? task.run(worker) : worker.done);
    if (ended !== 0) throw new Failed(wrong.join('').trim() || 'The file operation failed.');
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
  const leaves = ['packs', 'links'];
  const does = (name, act) => hear(name, detail => {
    before = before.then(async () => {
      // What a later step made is not for an earlier undo.
      if (!leaves.includes(name)) tells('');
      await act(detail);
    }).catch(error => {
      page.tell('failed', error instanceof Failed ? error.message : 'The Workshop couldn’t finish this action. See Console for details.');
      if (!(error instanceof Failed)) at.say_error(error);
    }).finally(() => page.tell('done', name));
  });
  const take = (name, made, preferred) => {
    at.add_own(name);
    views.begin(name, made.written);
    at.change(made.written, true);
    at.tell_worlds();
    at.go(name, false, preferred);
  };
  const hub = github(at, take);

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
    if (!own || !path.startsWith(`/worlds/${folder}/`)) throw new Failed('Choose a file in a world you own.');
  };
  hear('undoes', () => {
    const undo = back;
    back = null;
    if (undo) before = before.then(undo).catch(at.say_error);
  });

  // ---- Worlds

  does('makes', async ({ file, text, was }) => {
    if (text) await at.prepare(worlds.get(text).folder);
    if (text) take(file, await work(['copy', worlds.get(text).folder, file], sources_of(text)), was);
    else take(file, await work(['new', file], [['/starter.puck', await at.load('starter.puck')]]));
  });
  // The world moves with its save. Its sources stay as they are.
  does('names', async ({ file, text }) => {
    const name = at.picked(), from = `/worlds/${name}/`, root = at.own_root(name);
    await at.stop();
    const own = sources_of(name), saves = await kept.read(root);
    at.drop_own(name);
    at.add_own(text);
    views.begin(text, [...at.originals].filter(([path]) => path.startsWith(from))
      .map(([path, bytes]) => [`/worlds/${text}/${path.slice(from.length)}`, bytes]));
    at.change([...own.map(([path]) => [path, null]), ...own.map(([path, bytes]) => [`/worlds/${text}/${path.slice(from.length)}`, bytes])], true);
    kept.write([...saves.map(([path]) => [path, null]), ...saves.map(([path, bytes]) => [at.own_root(text) + path.slice(root.length), bytes])]);
    await hub.moves(name, text);
    at.tell_worlds();
    at.go(text);
  });
  does('deletes', async () => {
    const name = at.picked(), undo = stand(true);
    await at.stop();
    const saves = [...await kept.read(`/out/own/${name}/`), ...await hub.files_of(name)];
    at.change(sources_of(name).map(([path]) => [path, null]), true);
    kept.clear(`/out/own/${name}/`);
    hub.drops(name);
    at.drop_own(name);
    at.tell_worlds();
    at.go([...worlds.keys()][0]);
    tells(`Deleted the world ${name}.`, () => { kept.write(saves); at.go(undo()); }, true);
  });
  // The sources as the page has them take the place of the edits.
  does('restores', async () => {
    const front = `/worlds/${worlds.get(at.picked()).folder}/`;
    const first = [...at.originals].filter(([path]) => path.startsWith(front));
    const gone = sources_of(at.picked()).filter(([path]) => !first.some(([other]) => other === path)).map(([path]) => [path, null]);
    const undo = stand(true);
    at.restore([...gone, ...first]);
    // What was built of the edits is in the browser still.
    at.go(at.picked(), true);
    tells(`Restored the built-in version of ${titleOf(at.picked())}.`, () => at.go(undo()));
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
    if (!bytes) throw new Failed('The file is no longer available.');
    at.change([...(moved ? [[moved[0], null]] : []), [file, null], [text, bytes]]);
    at.removed(file, text);
    const others = all().filter(([path, bytes]) => path !== text && before.some(([other, were]) => other === path && decode(were) !== decode(bytes)));
    const too = others.length ? `. Updated references in ${others.length} other file${others.length > 1 ? 's' : ''}` : '';
    tells(`Renamed ${last(file)} to ${last(text)}${too}.`, () => { undo(); at.show(file); });
  });
  does('drops', async ({ file }) => {
    only_own(file);
    const name = at.picked(), left = at.sources().filter(path => path !== file);
    if (!left.length) throw new Failed('A world needs at least one file.');
    const bytes = await at.bytes_of(file);
    if (!bytes) throw new Failed('The file is no longer available.');
    at.change([[file, null]]);
    at.removed(file, left[0]);
    // The file alone comes back, and the edits of others since then stay.
    tells(`Deleted ${last(file)}.`, () => {
      at.change([[file, bytes]]);
      if (at.picked() !== name) at.go(name);
      at.show(file);
    }, true);
  });

  // ---- Out and in

  const packed = async (all, task) => {
    const { written } = await work(['pack'], all, task);
    const bytes = written.find(([path]) => path === '/out/packed.zip')?.[1];
    if (!bytes?.length) throw new Failed('Could not pack the game files.');
    return bytes;
  };
  const packed_sources = name => packed(sources_of(name).map(([path, bytes]) => [`/pack/${name}/${last(path)}`, bytes]));
  does('packs', async () => save_as(`${at.picked()}.zip`, await packed_sources(at.picked())));
  does('links', async () => {
    const name = at.picked(), front = location.origin + location.pathname, is_edited = sources_of(name).some(([path]) => at.is_edited(path));
    // A sample as the page has it needs no more than its name.
    const link = is_edited ? `${front}#world=${name}.${to_text(await packed_sources(name))}` : `${front}?world=${name}`;
    try { await navigator.clipboard.writeText(link); } catch { throw new Failed('The browser blocked clipboard access.'); }
    const many = link.length > long_link ? ` Some messaging apps cut off links this long (${link.length.toLocaleString('en')} characters). Send the source ZIP instead.` : '';
    tells(`Copied a link to this version of ${titleOf(name)}.${many}`);
  });
  let cancel_export, download;
  const ready = (name, bytes) => {
    download = { name, bytes };
    page.tell('download', name);
  };
  hear('downloads', () => { if (download) save_as(download.name, download.bytes); });
  hear('forgets_export', () => { download = null; });
  hear('copies', async ({ text }) => {
    try { await navigator.clipboard.writeText(text); tells('Copied ' + text); } catch { tells('The browser blocked clipboard access.'); }
  });
  hear('saves', async ({ file }) => {
    const bytes = await at.bytes_of(file).catch(at.say_error);
    if (bytes) save_as(last(file), bytes); else tells('This file is no longer available.');
  });
  // What the sheet `Export` offers depends on whether the world has a repository.
  hear('shares', async () => {
    const name = at.picked();
    const is = await hub.has(worlds.get(name).folder).catch(at.say_error);
    if (name === at.picked()) page.tell('connected', !!is);
  });
  hear('cancels_export', () => cancel_export?.());
  // Independent of the file-operation queue. Every stage uses the same snapshot, even after a world switch.
  hear('exports', async ({ text: platform }) => {
    const name = at.picked(), folder = '/worlds/' + worlds.get(name).folder;
    const sources = at.list().filter(([path]) => path.startsWith(folder + '/'));
    const build = tools.active;
    const started = performance.now();
    let stage;
    const elapsed = () => {
      const seconds = Math.floor((performance.now() - started) / 1000);
      page.tell('exporting', stage + ' · ' + Math.floor(seconds / 60) + ':' + String(seconds % 60).padStart(2, '0'));
    };
    const status = step => {
      stage = step;
      elapsed();
    };
    const clock = setInterval(elapsed, 1000);
    let job, timer, transcript = '';
    const cancelled = new Failed('Build cancelled.');
    const stopped = new Promise((_, reject) => {
      cancel_export = () => reject(cancelled);
      timer = setTimeout(() => reject(new Failed('The build timed out.')), 10 * 60 * 1000);
    });
    const wait = task => Promise.race([task, stopped]);
    const run = task => { job = task; return wait(job.done); };
    const task = { wait, run };
    const pack = files => {
      status('Packing the ZIP…');
      return packed(files, task);
    };
    try {
      status('Loading runtime sources…');
      const [base, extra] = await wait(Promise.all([at.author_parts(), at.load('desktop').then(bytes => unpack(bytes))]))
        .catch(error => { throw error instanceof Failed ? error : new Failed('Could not load the runtime sources. Retry or reload the page.'); });
      if (decode(extra.get('/web/desktop-of')) !== at.version) throw new Failed('Sources changed. Reload this page.');
      const library = base.files.list().filter(([path]) => path.startsWith('/src/'));
      const output = new Files(), out = '/out/package';
      const args = ['package', folder, '--platform', platform, '--out', out, '--cache-read-only'];
      status('Starting the compiler…');
      job = at.compile(build ?? base, args, [...library, ...extra.list(), ...sources], changes => {
        output.take(changes.filter(([path]) => /^\/out\/package\/(run\/|play)/.test(path)));
      }, (kind, text) => {
        transcript += text;
        if (/^Building the (game|runtime node|native host|launcher)$/.test(text.trim())) status(text.trim() + '…');
      });
      const result = await wait(job.done);
      if (result) {
        const lines = transcript.trim().split('\n');
        const first = lines.find(line => /: error\b|^error\b|^refused|^RuntimeError|memory/i.test(line)) ?? lines.at(-1);
        page.tell('tool_log', 2, transcript.slice(-4096) || 'Build failed.\n');
        if (/could not allocate memory|too little memory/i.test(transcript)) {
          throw new Failed('The browser ran out of memory. Close unused tabs and reopen the workshop.');
        }
        throw new Failed(first || 'Build failed. See Console.');
      }
      for (const line of new Set(transcript.split('\n').filter(line => line.includes('not judged whole')))) {
        page.tell('tool_log', 2, line + '\n');
      }
      status('Packing the ZIP…');
      const made = output.list().map(([path, bytes]) => ['/made' + path.slice(out.length), bytes]);
      if (platform === 'web') made.push(['/game', await wait(at.load('game'))]);
      const { written } = await work(['export', name, platform], made, task);
      const bytes = written.find(([path]) => path === '/out/packed.zip')?.[1];
      if (!bytes?.length) throw new Failed('Could not pack the game files.');
      ready(platform === 'web' ? `${name}_web.zip` : `${name}_${platform}_x86-64.zip`, bytes);
      page.tell('tool_log', at.own_word, `Packed the game for ${platform} (${bytes.length} bytes).\n`);
    } catch (error) {
      const why = error instanceof Failed ? error.message : 'Export failed. See Console for details.';
      if (!(error instanceof Failed)) at.say_error(error);
      page.tell('export_error', error === cancelled ? '' : name + ' · ' + why);
    } finally {
      clearInterval(clock);
      clearTimeout(timer);
      job?.worker.terminate();
      cancel_export = null;
    }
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
    try { bytes = from_text(brought[2]); } catch { throw new Failed('The world link is invalid or incomplete.'); }
    take(file, await work(['unpack', file], [['/given.zip', bytes]]));
  });
  // What each world is, in the first sentence of its source.
  let are_told = false;
  const describe = () => {
    if (are_told) return;
    are_told = true;
    const builtins = [...worlds].filter(([, { own }]) => !own);
    Promise.all([...new Set(builtins.map(([, world]) => world.folder))].map(at.prepare))
      .then(() => work(['tell', ...builtins.map(([name]) => name)], at.list().filter(([path]) => path.startsWith('/worlds/'))))
      .then(({ said }) => page.tell('about', said)).catch(error => { are_told = false; at.say_error(error); });
  };
  hear('lists', describe);
  
  const views = changes(at);
  views.read = path => {
    const world = worlds.get(at.picked()), is_source = tools.sources.has(path);
    if (!is_source && !path.startsWith('/worlds/' + world.folder + '/')) return;
    const before = at.originals.get(path);
    const after = is_source ? tools.sources.get(path) : at.edits.get(path);
    if (!after && (!before || at.sources().includes(path))) return;
    if (before && after && sameSource(before, after)) return;
    return { before, after, label: is_source ? 'Bundled' : world.own ? 'Original' : 'Built-in' };
  };
  // What the file had when the user was asked, so that nothing goes that they did not see.
  const current = file => tools.sources.has(file) ? tools.sources.get(file) : at.edits.get(file);
  let reviewed;
  hear('reviews', ({ file }) => { reviewed = current(file); });
  does('reverts', ({ file }) => {
    const now = current(file);
    if (now && reviewed ? !sameSource(now, reviewed) : now !== reviewed) {
      throw new Failed('The file changed since you were asked. Look at it again before you revert it.');
    }
    const original = at.originals.get(file);
    if (tools.sources.has(file)) {
      tools.edit(file, original);
      at.refresh(new Map([[file, original]]));
    } else if (!at.revert_world_file(file, original)) {
      throw new Failed('A world needs at least one file. Restore another file first.');
    }
    tells('Reverted ' + last(file) + '.');
  });
  hear('forgets', () => page.files.clear());
  at.picture_fault.then(fault => {
    if (fault) tells(`${fault}. The game is running without graphics.`);
  });
  // A link can start a new world or bring its sources.
  if (brought) page.tell('brought', brought[1]);
  else if (is_new) page.tell('new');
  else if (shows_all) { page.tell('all'); describe(); }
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
  hear('paces', ({ line }) => at.speed(line / 100));
  hear('fills', () => at.canvas.parentElement.requestFullscreen?.().then(() => at.canvas.focus()).catch(at.say_error));
  hear('goes', ({ file, line }) => { at.editor.tell('go', file, line, 1); at.editor.tell('focus'); });
  hear('finds', () => at.editor.tell('picker', 'files'));
  const tools = toolchain({ ...at, save_as, views, turn_to });
  return tools;
}
