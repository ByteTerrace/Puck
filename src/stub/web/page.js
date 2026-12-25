// The page: it loads the parts, keeps what is to stay in the browser, hands on what the player does, and shows what the
// programs say. Playing is `puck run`, the launcher that `src/stub` is on every system, on the thread of the page. What
// an author does is `puckc`, in a worker for each command, and `puckc run` takes edits into the world that plays.

import { Card } from './card.js';
import { Files, Program, isolated, unpack } from './system.js';

const at = id => document.getElementById(id), log = at('log'), canvas = at('canvas');
const asks = new URLSearchParams(location.search), only = asks.get('play');
const encode = text => new TextEncoder().encode(text), decode = bytes => new TextDecoder().decode(bytes);

const report = 1, wrong = 2, own_word = 3;
const say = (kind, text) => {
  const line = document.createElement('span');
  line.className = { [wrong]: 'wrong', [own_word]: 'own' }[kind] ?? '';
  line.textContent = text;
  log.append(line);
  while (log.childNodes.length > 2000) log.firstChild.remove();
  log.scrollTop = log.scrollHeight;
};
const say_error = error => say(wrong, `${error?.stack ?? error}\n`);

// ---- What stays in the browser

const done_of = ask => new Promise((done, fail) => {
  ask.onsuccess = () => done(ask.result);
  ask.onerror = () => fail(ask.error);
});

// Files by their paths in IndexedDB, which each browser has. All that one turn changed goes in one step, so what is
// there is what the files were at one moment.
class Kept {
  static async open() {
    const kept = new Kept();
    // Two pages of one game would write over each other's saves: the second one keeps nothing.
    const { locks, storage } = navigator;
    kept.mine = !locks || await new Promise(done => {
      locks.request('puck', { ifAvailable: true }, lock => {
        done(lock !== null);
        return lock && new Promise(() => {});
      });
    });
    try {
      const ask = indexedDB.open('puck', 1);
      ask.onupgradeneeded = () => ask.result.createObjectStore('files');
      kept.base = await done_of(ask);
    } catch { kept.mine = false; }
    if (!kept.mine) {
      say(wrong, 'This page keeps nothing: another one has the game open, or the browser gives no place for it.\n');
    }
    storage?.persist?.();
    return kept;
  }

  range(front) { return IDBKeyRange.bound(front, front + '\uffff'); }

  // The files whose paths begin with [front].
  async read(front) {
    if (!this.base) return [];
    const files = this.base.transaction('files').objectStore('files'), range = this.range(front);
    const [names, all] = await Promise.all([done_of(files.getAllKeys(range)), done_of(files.getAll(range))]);
    return names.map((name, k) => [name, all[k]]);
  }

  change(work) {
    if (!this.mine) return;
    const change = this.base.transaction('files', 'readwrite', { durability: 'relaxed' });
    work(change.objectStore('files'));
    change.commit?.();
    change.onabort = () => say(wrong, `The browser kept no save: ${change.error?.message}\n`);
  }

  write(all) {
    this.change(files => {
      for (const [path, bytes] of all) if (bytes) files.put(bytes, path); else files.delete(path);
    });
  }

  clear(front) { this.change(files => files.delete(this.range(front))); }
}

// ---- What the player does

// What the page tells of, as `Hands.Heard` has it: what it is, whether it begins (0), goes on (1) or ends (2), its
// number, the time, the place, the shorter side of the picture, and the buttons of a pad.
const sorts = { key: 1, finger: 2, pad: 3, leave: 4 }, begins = 0, moves = 1, ends = 2, every_key = 0xffffffff;
const heard = [], heard_words = 8;
let bells = [], keys = [];
const tell = (sort, way, id = 0, x = 0, y = 0, buttons = 0) => {
  heard.push([sort, way, id, performance.now(), x, y, Math.min(canvas.clientWidth, canvas.clientHeight), buttons]);
  for (const [program, word] of bells.splice(0)) if (!program.dead) program.ring(word);
};
const events = (program, to, most, bell) => {
  const some = heard.splice(0, most);
  const out = new Int32Array(program.memory.buffer, Number(to), heard_words * some.length);
  some.forEach((one, k) => out.set(one, heard_words * k));
  bells = [[program, bell]];
  return some.length;
};

const press = (event, way) => {
  const is_typing = /^(TEXTAREA|INPUT|SELECT|BUTTON)$/.test(event.target.tagName), key = keys.indexOf(event.code);
  if (is_typing || event.ctrlKey || event.metaKey || event.altKey || key < 0) return;
  event.preventDefault();
  if (!event.repeat) tell(sorts.key, way, key);
};
addEventListener('keydown', event => press(event, begins));
addEventListener('keyup', event => press(event, ends));
addEventListener('blur', () => tell(sorts.key, ends, every_key));

const point = way => event => tell(sorts.finger, way, event.pointerId, event.clientX, event.clientY);
canvas.addEventListener('pointerdown', event => {
  canvas.focus();
  canvas.setPointerCapture(event.pointerId);
  point(begins)(event);
});
canvas.addEventListener('pointermove', event => { if (event.buttons) point(moves)(event); });
canvas.addEventListener('pointerup', point(ends));
canvas.addEventListener('pointercancel', point(ends));

// A browser says nothing when a pad changes, so it is asked for each picture.
const pads = new Map();
const poll = () => {
  for (const pad of navigator.getGamepads?.() ?? []) {
    if (!pad?.connected) continue;
    const [x, y] = [pad.axes[0] ?? 0, pad.axes[1] ?? 0].map(one => Math.round(one * 32767));
    const buttons = pad.buttons.reduce((all, one, k) => (one.pressed && k < 32 ? all | 1 << k : all), 0);
    const now = `${x} ${y} ${buttons}`;
    if (pads.get(pad.index) !== now) tell(sorts.pad, begins, pad.index, x, y, buttons);
    pads.set(pad.index, now);
  }
  requestAnimationFrame(poll);
};
addEventListener('gamepaddisconnected', ({ gamepad }) => {
  if (pads.delete(gamepad.index)) tell(sorts.pad, ends, gamepad.index);
});

// ---- The parts

const load = async path => {
  const got = await fetch(path);
  if (!got.ok) throw new Error(`the server has no ${path}: ${got.status}`);
  return new Uint8Array(await got.arrayBuffer());
};
const later = work => { let made; return () => made ??= work(); };
const launcher_bytes = later(() => load('launcher.wasm'));
// A browser keeps the code that it made of a module which it compiled as it came. Not every server says what it is.
const compiler = () => WebAssembly.compileStreaming(fetch('puckc.wasm'))
  .catch(async () => WebAssembly.compile(await load('puckc.wasm')));
// What only an author needs comes when somebody edits or asks.
const author_parts = later(async () => {
  const [module, sources, worlds] = await Promise.all([compiler(), load('sources'), load('worlds')]);
  const files = unpack(worlds, unpack(sources));
  files.put('/web/launcher.wasm', await launcher_bytes());
  return { module, files };
});

// ---- Playing

let card, player, kept;

// What draws nothing, for a run without a picture.
const no_picture = Object.fromEntries(['program', 'pipeline', 'made', 'next', 'draw'].map(name => [name, () => 0]));
no_picture.begin = () => 2;

// What of a store says how it runs now, and not where the worlds are.
const is_passing = path => path.endsWith('/running') || path.endsWith('/log.txt');

// The program that plays the store [name] under /out/run, whose files are [files]. The one that the page [shows] has
// the picture, if there is one, hears the player, and is kept for the next visit.
class Player {
  constructor(name, files, shows) {
    this.name = name;
    this.files = files;
    this.root = '/out/run/' + name;
    this.shows = shows;
    if (shows) files.listeners.push(all => kept.write(all.filter(([path]) => !is_passing(path))));
  }

  start(words) {
    const drawn = this.shows ? card : undefined;
    const program = this.program = new Program(this.files, ['puck', ...words], {
      say, most: 4096, shared: isolated && !asks.has('alone'), low: asks.has('low'),
      events: this.shows ? events : undefined, keys: names => { keys = names; }, stopping: () => drawn?.release(),
      imports: { gpu: drawn ? drawn.calls(() => program) : no_picture },
    });
    this.ended = launcher_bytes().then(bytes => program.run(bytes)).catch(error => { say_error(error); return 1; });
    this.ended.then(code => {
      this.over = true;
      if (code !== 0) say(wrong, `the world ended with ${code}\n`);
    });
    return this.ended;
  }

  async stop() {
    if (!this.program || this.over) return;
    this.program.stop();
    await Promise.race([this.ended, new Promise(done => setTimeout(done, 4000))]);
    this.files.tell();
    this.program.stop(true);
    this.over = true;
  }
}

// ---- Authoring

// Runs `puckc` with [args] in a worker over [files], whose worlds [player] plays when it wants a run. [changed] hears
// of the files that it wrote. Returns the worker and a promise of its exit code.
async function puckc(args, files, player, changed) {
  const { module } = await author_parts();
  const worker = new Worker(new URL('system.js', import.meta.url), { type: 'module' });
  const play = async words => {
    const code = await (player.program && !player.over ? player.ended : player.start(words));
    player.files.tell();
    worker.postMessage({ ended: code });
  };
  const done = new Promise(end => {
    worker.onmessage = ({ data }) => {
      if (data.text !== undefined) say(data.kind, data.text);
      else if (data.files) changed(data.files);
      else if (data.run) play(data.run);
      else if (data.end) player.program?.stop(data.end === 'hard');
      else if ('code' in data) { worker.terminate(); end(data.code); }
    };
    worker.onerror = event => { say(wrong, `${event.message}\n`); end(1); };
  });
  worker.postMessage({ command: { module, args: ['puckc', ...args], files } });
  return { worker, done };
}

async function start() {
  kept = await Kept.open();
  const [plays, version] = (await Promise.all([load('plays'), load('version')])).map(decode);
  const worlds = new Map(plays.trim().split('\n').map(line => line.split(' ')));
  if (only) document.body.classList.add('only');
  poll();

  // What an older release kept of its work says nothing to this one. The saves stay.
  const was = decode((await kept.read('/version'))[0]?.[1] ?? new Uint8Array()), is_new = was !== version;
  if (is_new) {
    kept.clear('/out/c/');
    kept.write([['/version', encode(version)]]);
  }
  // Edits of the sources that the browser kept.
  const edits = new Map(await kept.read('/worlds/'));
  let session, turn = 0, folder;

  const open_card = async () => {
    try { card = await Card.open(canvas, say); } catch (error) {
      card = undefined;
      say(wrong, `${error.message}. The worlds go on without a picture.\n`);
      return;
    }
    // Another program can make the card reset. The world has saved by then, and goes on from there.
    card.gone = async () => {
      say(report, 'The card is lost. The world begins again from its save.\n');
      await player?.stop();
      await open_card();
      if (folder) await play(folder);
    };
  };

  // Has `puckc run` build the world, and give it to the one that plays or start it. It takes every edit from then on.
  const author = async (...more) => {
    const mine = turn, own = player, { files } = await author_parts();
    const all = [...files.list(), ...edits, ...own.files.list(), ...await kept.read('/out/c/')];
    if (mine !== turn) return;
    const words = ['run', '/worlds/' + folder, '--out', '/out', ...more, ...(card ? [] : ['--headless'])];
    const made = await puckc(words, all, own, changed => {
      const of_store = changed.filter(([path]) => path.startsWith(own.root));
      own.files.take(of_store);
      kept.write(changed.filter(([path]) => path.startsWith('/out/c/')));
      kept.write(of_store.filter(([path]) => !path.endsWith('/running')));
    });
    if (mine !== turn) { made.worker.terminate(); return; }
    session = made;
    own.files.listeners.push(all => { if (session === made) made.worker.postMessage({ files: all }); });
    made.done.then(() => { if (session === made) session = undefined; });
  };

  const play = async (next, fresh = false) => {
    const mine = ++turn;
    session?.worker.terminate();
    session = undefined;
    await player?.stop();
    if (mine !== turn) return;
    folder = next;
    const name = worlds.get(folder), root = `/out/run/${name}/`;
    if (fresh) kept.clear(root);
    const files = unpack(await load(`play/${folder}`)), saved = fresh ? [] : await kept.read(root);
    files.take(saved);
    player = new Player(name, files, true);
    // A save of an older release goes over to this one by way of its sources, and so does one that an author changed.
    const is_changed = [...edits.keys()].some(path => path.startsWith(`/worlds/${folder}/`)), seed = asks.get('seed');
    if (seed) await author('--fresh', '--seed', seed);
    else if ((saved.length && is_new) || is_changed) await author();
    else player.start(['run', `/out/run/${name}`, '--follow']);
    let last = 0, before = performance.now();
    const count = () => {
      if (mine !== turn) return;
      const now = performance.now(), frames = card?.frames ?? 0;
      at('frames').textContent = `${name}: ${((frames - last) * 1000 / (now - before)).toFixed(0)} frames a second`;
      last = frames;
      before = now;
      setTimeout(count, 1000);
    };
    count();
  };

  // A page that is left has only what waits already: the world saves on hearing it, and each file goes to the browser
  // at once.
  const leave = () => {
    if (!player) return;
    player.files.hurries = true;
    tell(sorts.leave, begins);
    player.files.tell();
  };
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) leave(); else if (player) player.files.hurries = false;
  });
  addEventListener('pagehide', leave);

  await open_card();
  // The page begins with the world that stands first.
  const wanted = only ?? asks.get('world'), first = worlds.has(wanted) ? wanted : [...worlds.keys()][0];
  if (!only) await open_editor();
  await play(first);

  // ---- What an author sees

  async function open_editor() {
    const files = unpack(await load('worlds')), made_there = new Files(), lines = [];
    for (const [path, bytes] of edits) files.put(path, bytes);
    for (const world of worlds.keys()) at('world').add(new Option(world));
    const read = () => { at('text').value = decode(files.get(at('file').value) ?? new Uint8Array()); };
    const show = () => {
      const front = `/worlds/${at('world').value}/`;
      const own = [...files.all.keys()].filter(path => path.startsWith(front) && path.endsWith('.puck')).sort();
      const main = own.find(path => /^world /m.test(decode(files.get(path)))) ?? own[0];
      at('file').replaceChildren(...own.map(path => new Option(path.split('/').pop(), path)));
      at('file').value = main;
      read();
    };

    // An edit goes on to the world that plays, a moment after the last key.
    let waiting;
    const soon = (work, time = 0) => { clearTimeout(waiting); waiting = setTimeout(work, time); };
    const edit = (path, bytes) => {
      files.put(path, bytes);
      edits.set(path, bytes);
      kept.write([[path, bytes]]);
      if (session) session.worker.postMessage({ files: [[path, bytes]] }); else soon(() => author().catch(say_error));
    };

    // A command of `puckc`. What it changes in the sources counts as an edit, and what it writes under /out stays for
    // the next one. A run plays without a picture.
    const command = async line => {
      say(own_word, `puckc ${line}\n`);
      const words = (line.match(/"[^"]*"|\S+/g) ?? []).map(word => word.replace(/^"|"$/g, ''));
      // The one word that is no command of `puckc`: it shows a file that one wrote.
      if (words[0] === 'show') {
        const bytes = made_there.get(words[1] ?? '');
        say(bytes ? report : wrong, bytes ? decode(bytes) : 'there is no such file\n');
        return;
      }
      const all = await author_parts(), own = new Player('', new Files(), false);
      own.files.take(made_there.list());
      const made = await puckc(words, [...all.files.list(), ...edits, ...made_there.list()], own, changed => {
        own.files.take(changed.filter(([path]) => path.startsWith('/out/')));
        for (const [path, bytes] of changed) {
          const is_source = path.startsWith('/worlds/') && bytes;
          if (is_source && decode(bytes) !== decode(files.get(path) ?? new Uint8Array())) edit(path, bytes);
        }
        read();
      });
      own.files.listeners.push(changed => made.worker.postMessage({ files: changed }));
      const code = await made.done;
      made_there.take(own.files.list());
      if (code !== 0) say(own_word, `ended with ${code}\n`);
    };

    at('text').oninput = () => {
      const path = at('file').value;
      soon(() => edit(path, encode(at('text').value)), 250);
    };
    at('text').onkeydown = event => {
      if (event.key !== 'Tab' || event.shiftKey) return;
      event.preventDefault();
      document.execCommand('insertText', false, '  ');
    };
    at('world').onchange = () => { show(); play(at('world').value).catch(say_error); };
    at('file').onchange = read;
    at('fresh').onclick = () => play(at('world').value, true).catch(say_error);
    at('fix').onclick = () => command(`check --fix /worlds/${at('world').value}`).catch(say_error);
    at('command').onkeydown = event => {
      const box = at('command');
      if (event.key === 'ArrowUp') { box.value = lines.at(-1) ?? ''; return; }
      if (event.key !== 'Enter' || !box.value.trim()) return;
      lines.push(box.value);
      command(box.value.trim().replace(/^puckc /, '')).catch(say_error);
      box.value = '';
    };
    at('world').value = first;
    show();
  }
}

start().catch(say_error);
