// The page: it loads the parts, keeps what is to stay in the browser, hands on what the player does, and shows what the
// programs say. Playing is `puck run`, the launcher that `src/stub` is on every system, on the thread of the page. What
// an author does is `puckc`, in a worker for each command, and `puckc run` takes edits into the world that plays.

import { Card } from './card.js';
import { Files, Program, isolated, unpack } from './system.js';

const at = id => document.getElementById(id), log = at('log'), canvas = at('canvas');
const asks = new URLSearchParams(location.search), only = asks.get('play');
const encode = text => new TextEncoder().encode(text), decode = bytes => new TextDecoder().decode(bytes);
const say = (kind, text) => {
  const line = document.createElement('span');
  line.className = kind === 2 ? 'wrong' : kind === 3 ? 'own' : ''; line.textContent = text;
  log.append(line);
  while (log.childNodes.length > 2000) log.firstChild.remove();
  log.scrollTop = log.scrollHeight;
};

// ---- What stays in the browser

// Files by their paths in IndexedDB, which each browser has. All that one turn changed goes in one step, so what is
// there is what the files were at one moment.
class Kept {
  static async open() {
    const kept = new Kept();
    // Two pages of one game would write over each other's saves: the second one keeps nothing.
    kept.mine = !navigator.locks || await new Promise(done => navigator.locks.request('puck', { ifAvailable: true }, lock => { done(lock !== null); return lock && new Promise(() => {}); }));
    try { kept.base = await new Promise((done, fail) => { const ask = indexedDB.open('puck', 1); ask.onupgradeneeded = () => ask.result.createObjectStore('files'); ask.onsuccess = () => done(ask.result); ask.onerror = () => fail(ask.error); }); } catch { kept.mine = false; }
    if (!kept.mine) say(2, 'This page keeps nothing: another one has the game open, or the browser gives no place for it.\n');
    navigator.storage?.persist?.();
    return kept;
  }
  // The files whose paths begin with [front].
  read(front) {
    if (!this.base) return [];
    return new Promise((done, fail) => {
      const range = IDBKeyRange.bound(front, front + '\uffff'), files = this.base.transaction('files').objectStore('files'), names = files.getAllKeys(range), all = files.getAll(range);
      all.onsuccess = () => done(names.result.map((name, k) => [name, all.result[k]])); all.onerror = () => fail(all.error);
    });
  }
  write(all) {
    if (!this.mine) return;
    const change = this.base.transaction('files', 'readwrite', { durability: 'relaxed' }), files = change.objectStore('files');
    for (const [path, bytes] of all) if (bytes) files.put(bytes, path); else files.delete(path);
    change.commit?.();
    change.onabort = () => say(2, `The browser kept no save: ${change.error?.message}\n`);
  }
  clear(front) { if (this.mine) this.base.transaction('files', 'readwrite').objectStore('files').delete(IDBKeyRange.bound(front, front + '\uffff')); }
}

// ---- What the player does

// The events of devices, as `Devices.Event` has them: 1 an axis, 2 a button, 7 the window, 8 a device that comes or goes.
const heard = [];
let bell = [];
const tell = (kind, code, device, value) => { heard.push([kind, code, device, value]); for (const [program, word] of bell.splice(0)) if (!program.dead) program.ring(word); };
const events = (program, to, most, word) => {
  const count = Math.min(most, heard.length), out = new Int32Array(program.memory.buffer, Number(to), 4 * count);
  heard.splice(0, count).forEach((one, k) => out.set(one, 4 * k));
  bell = [[program, word]];
  return count;
};

const full = 32767, south = 0x130;
// A device and what it told last.
class Device {
  constructor(number) { this.number = number; this.axes = [0, 0]; this.buttons = 0; this.here = false; }
  set(x, y, buttons) {
    const axes = [x, y].map(one => Math.round(Math.max(-1, Math.min(1, one)) * full));
    if (!this.here) { if (!axes[0] && !axes[1] && !buttons) return; this.come(); }
    axes.forEach((one, k) => { if (one !== this.axes[k]) tell(1, k, this.number, one); });
    for (let bit = 0; bit < 16; bit++) if ((buttons ^ this.buttons) >> bit & 1) tell(2, south + bit, this.number, buttons >> bit & 1);
    this.axes = axes; this.buttons = buttons;
  }
  come() { if (!this.here) { this.here = true; tell(8, 0, this.number, 1); } }
  go() { if (this.here) tell(8, 0, this.number, 0); this.here = false; this.axes = [0, 0]; this.buttons = 0; }
}

// Keys: the stick, and buttons by their bits in `Gamepads.Gamepad`.
const sticks = { ArrowLeft: [-1, 0], KeyA: [-1, 0], ArrowRight: [1, 0], KeyD: [1, 0], ArrowUp: [0, -1], KeyW: [0, -1], ArrowDown: [0, 1], KeyS: [0, 1] };
const buttons = { Space: 0, Enter: 1, KeyE: 3, KeyQ: 4, ShiftLeft: 6, ShiftRight: 7, KeyZ: 8, KeyC: 9, Backspace: 10, Escape: 11 };
// The keys and a finger are one device, as they are of one player.
const hands = new Device(1), pads = new Map(), held = new Set();
const parts = { keys: [0, 0, 0], touch: [0, 0, 0] };
const hand = (part, x, y, bits) => { parts[part] = [x, y, bits]; const { keys, touch } = parts; hands.set(keys[0] + touch[0], keys[1] + touch[1], keys[2] | touch[2]); };
const typed = () => {
  let x = 0, y = 0, bits = 0;
  for (const code of held) { x += sticks[code]?.[0] ?? 0; y += sticks[code]?.[1] ?? 0; if (code in buttons) bits |= 1 << buttons[code]; }
  hand('keys', x, y, bits);
};
const press = (event, down) => {
  if (/^(TEXTAREA|INPUT|SELECT|BUTTON)$/.test(event.target.tagName) || event.ctrlKey || event.metaKey || event.altKey || !(event.code in sticks || event.code in buttons)) return;
  event.preventDefault();
  if (down) held.add(event.code); else held.delete(event.code);
  typed();
};
addEventListener('keydown', event => press(event, true)); addEventListener('keyup', event => press(event, false));
addEventListener('blur', () => { held.clear(); typed(); });

// A finger or the mouse is a stick around the place where it went down. A short tap is the south button, and a second
// finger the east one.
const fingers = new Map();
const touched = extra => {
  const [first] = fingers.values(), reach = Math.max(40, Math.min(canvas.clientWidth, canvas.clientHeight) / 8);
  hand('touch', first ? (first.x - first.from[0]) / reach : 0, first ? (first.y - first.from[1]) / reach : 0, (fingers.size > 1 ? 2 : 0) | (extra ?? 0));
};
canvas.addEventListener('pointerdown', event => { canvas.focus(); canvas.setPointerCapture(event.pointerId); fingers.set(event.pointerId, { from: [event.clientX, event.clientY], x: event.clientX, y: event.clientY, time: performance.now() }); touched(); });
canvas.addEventListener('pointermove', event => { const one = fingers.get(event.pointerId); if (one) { one.x = event.clientX; one.y = event.clientY; touched(); } });
const lift = event => {
  const one = fingers.get(event.pointerId);
  if (!fingers.delete(event.pointerId)) return;
  const taps = performance.now() - one.time < 250 && Math.hypot(one.x - one.from[0], one.y - one.from[1]) < 8;
  touched(taps ? 1 : 0);
  if (taps) setTimeout(() => touched(), 100);
};
canvas.addEventListener('pointerup', lift); canvas.addEventListener('pointercancel', lift);

// The buttons of a standard gamepad by their bits: those of a pad on Linux, which the engine has for all systems.
const standard = [0, 1, 3, 4, 6, 7, 8, 9, 10, 11, 13, 14, , , , , 12];
const poll = () => {
  for (const pad of navigator.getGamepads?.() ?? []) {
    if (!pad?.connected) continue;
    let own = pads.get(pad.index), bits = 0;
    if (!own) pads.set(pad.index, own = new Device(100 + pad.index));
    own.come();
    pad.buttons.forEach((one, k) => { if (one.pressed && standard[k] !== undefined) bits |= 1 << standard[k]; });
    const cross = k => pad.buttons[k]?.pressed ? 1 : 0;
    own.set((pad.axes[0] ?? 0) + cross(15) - cross(14), (pad.axes[1] ?? 0) + cross(13) - cross(12), bits);
  }
};
addEventListener('gamepaddisconnected', ({ gamepad }) => pads.get(gamepad.index)?.go());

// ---- The parts

const load = async path => { const got = await fetch(path); if (!got.ok) throw new Error(`the page has no ${path}`); return new Uint8Array(await got.arrayBuffer()); };
const later = work => { let made; return () => made ??= work(); };
// What only an author needs comes when somebody edits or asks.
const author_parts = later(async () => {
  // A browser keeps the code that it made of a module which it compiled as it came. Not every server says what it is.
  const [module, sources] = await Promise.all([WebAssembly.compileStreaming(fetch('puckc.wasm')).catch(async () => WebAssembly.compile(await load('puckc.wasm'))), load('sources')]);
  const files = unpack(sources);
  files.put('/web/launcher.wasm', await launcher_bytes());
  return { module, files };
});
const launcher_bytes = later(() => load('launcher.wasm'));

// ---- Playing

let card, player, kept;

// The world of the store [name] under /out/run, and the program that plays it: with a picture, and kept for the next
// visit, unless it is only a run of a command.
class Player {
  constructor(name, files, card) {
    this.name = name; this.files = files; this.root = '/out/run/' + name; this.card = card;
    if (card !== null) files.listeners.push(all => kept.write(all.filter(([path]) => !path.endsWith('/running') && !path.endsWith('/log.txt'))));
  }
  async start(words) {
    const { card } = this;
    const program = this.program = new Program(this.files, ['puck', ...words], {
      most: 4096,
      shared: isolated && !asks.has('alone'), low: asks.has('low'), say, events: card === null ? undefined : events, imports: { gpu: card ? card.calls(() => program) : { ...Object.fromEntries(['program', 'pipeline', 'made', 'next', 'draw'].map(name => [name, () => 0])), begin: () => 2 } }, stopping: () => card?.release(),
    });
    this.ended = program.run(await launcher_bytes()).catch(error => { say(2, `${error.stack ?? error}\n`); return 1; });
    this.ended.then(code => { this.over = true; if (code !== 0) say(2, `the world ended with ${code}\n`); });
    return this.ended;
  }
  async stop() { if (!this.program || this.over) return; this.program.stop(); await Promise.race([this.ended, new Promise(done => setTimeout(done, 4000))]); this.files.tell(); this.program.stop(true); this.over = true; }
}

// ---- Authoring

// Runs `puckc` with [args] in a worker over [files]. [on] hears its messages. Returns the worker and a promise of its end.
async function puckc(args, files, on = {}) {
  const { module } = await author_parts(), worker = new Worker(new URL('system.js', import.meta.url), { type: 'module' });
  const done = new Promise(end => { worker.onmessage = ({ data }) => { if (data.text !== undefined) say(data.kind, data.text); else if (data.files) on.files?.(data.files); else if (data.run) on.run?.(data.run); else if (data.end) on.end?.(data.end); else if ('code' in data) { worker.terminate(); end(data); } }; worker.onerror = event => { say(2, `${event.message}\n`); end({ code: 1 }); }; });
  worker.postMessage({ command: { module, args: ['puckc', ...args], files, tells: true, variables: asks.has('tells') ? { PUCK_KEPT: '1', PUCK_MEMORY: '1' } : {} } });
  return { worker, done };
}

const all_of = files => [...files.all].map(([path, file]) => [path, file.bytes.slice(0, file.count)]);

async function start() {
  kept = await Kept.open();
  const [plays, version] = (await Promise.all([load('plays'), load('version')])).map(decode);
  const worlds = new Map(plays.trim().split('\n').map(line => line.split(' ')));
  if (only) document.body.classList.add('only');
  const open_card = async () => {
    card = await Card.open(canvas, say);
    // Another program can make the card reset. The world has saved by then, and goes on from there.
    card.gone = async () => { say(1, 'The card is lost. The world begins again from its save.\n'); await player?.stop(); try { await open_card(); } catch (error) { say(2, `${error.message}\n`); } await play(folder); };
  };
  try { await open_card(); } catch (error) { say(2, `${error.message}. The worlds go on without a picture.\n`); }
  globalThis.puck = { get player() { return player; }, get card() { return card; }, tell, Device, kept, isolated };
  const step = () => { poll(); requestAnimationFrame(step); };
  requestAnimationFrame(step);
  // A page that is left has only what waits already: the world saves on hearing it, and each file goes to the browser at once.
  const leave = () => { if (player) { player.files.hurries = true; tell(7, 3, 0, 1); player.files.tell(); } };
  document.addEventListener('visibilitychange', () => { if (document.hidden) leave(); else if (player) player.files.hurries = false; });
  addEventListener('pagehide', leave);

  // What an older release kept of its work says nothing to this one. The saves stay.
  const was = decode((await kept.read('/version'))[0]?.[1] ?? new Uint8Array());
  const is_new = was !== version;
  if (is_new) { kept.clear('/out/c/'); kept.write([['/version', encode(version)]]); }

  // Edits of the sources that the browser kept.
  const edits = new Map(await kept.read('/worlds/'));
  let session, turn = 0, folder;

  // Has `puckc run` build the world, and give it to the one that plays or start it. It takes every edit from then on.
  const author = async (...more) => {
    const mine = turn, own = player, { files } = await author_parts();
    const all = [...all_of(files), ...edits, ...all_of(own.files), ...await kept.read('/out/c/')];
    if (mine !== turn) return;
    const made = await puckc(['run', '/worlds/' + folder, '--out', '/out', ...more, ...(card ? [] : ['--headless'])], all, {
      files: all => {
        own.files.take(all.filter(([path]) => path.startsWith(own.root)));
        kept.write(all.filter(([path]) => path.startsWith('/out/c/') || (path.startsWith(own.root) && !path.endsWith('/running'))));
      },
      run: async ({ words }) => { const code = await (own.program && !own.over ? own.ended : own.start(words)); own.files.tell(); made.worker.postMessage({ ended: { code } }); },
      end: hard => own.program?.stop(hard === 'hard'),
    });
    if (mine !== turn) { made.worker.terminate(); return; }
    session = made;
    own.files.listeners.push(all => { if (session === made) made.worker.postMessage({ files: all }); });
    made.done.then(() => { if (session === made) session = undefined; });
  };

  const play = async (next, fresh = false) => {
    const mine = ++turn;
    session?.worker.terminate(); session = undefined;
    await player?.stop();
    if (mine !== turn) return;
    folder = next;
    const name = worlds.get(folder), root = `/out/run/${name}/`;
    if (fresh) kept.clear(root);
    const files = new Files(), saved = fresh ? [] : await kept.read(root);
    unpack(await load(`play/${folder}`), files);
    files.take(saved);
    player = new Player(name, files, card);
    // A save of an older release goes over to this one by way of its sources, and so does one that an author changed.
    const is_changed = [...edits.keys()].some(path => path.startsWith(`/worlds/${folder}/`));
    const seed = asks.get('seed');
    if (seed) await author('--fresh', '--seed', seed); else if ((saved.length && is_new) || is_changed) await author(); else player.start(['run', `/out/run/${name}`, '--follow', ...(card ? [] : ['--ticks', asks.get('ticks') ?? '36000'])]);
    let last = 0, before = performance.now();
    const count = () => { if (mine !== turn) return; const now = performance.now(), frames = card?.frames ?? 0; at('frames').textContent = `${name}: ${((frames - last) * 1000 / (now - before)).toFixed(0)} frames a second`; last = frames; before = now; setTimeout(count, 1000); };
    count();
  };

  const first = worlds.has(only ?? asks.get('world')) ? only ?? asks.get('world') : 'pinball';
  if (only) { await play(first); return; }

  const { files } = await Promise.resolve({ files: unpack(await load('worlds')) });
  for (const [path, bytes] of edits) files.put(path, bytes);
  for (const world of worlds.keys()) at('world').add(new Option(world));
  const show = () => {
    const own = [...files.all.keys()].filter(path => path.startsWith(`/worlds/${at('world').value}/`) && path.endsWith('.puck')).sort(), main = own.find(path => /^world /m.test(decode(files.get(path)))) ?? own[0];
    at('file').replaceChildren(...own.map(path => new Option(path.split('/').pop(), path)));
    at('file').value = main; read();
  };
  const read = () => { at('text').value = decode(files.get(at('file').value) ?? new Uint8Array()); };
  let waiting;
  // An edit goes on to the world that plays, a moment after the last key.
  const edit = (path, bytes) => {
    files.put(path, bytes); edits.set(path, bytes); kept.write([[path, bytes]]);
    if (session) session.worker.postMessage({ files: [[path, bytes]] }); else { clearTimeout(waiting); waiting = setTimeout(() => author().catch(error => say(2, `${error.stack}\n`))); }
  };
  at('text').oninput = () => { clearTimeout(waiting); const path = at('file').value; waiting = setTimeout(() => edit(path, encode(at('text').value)), 250); };
  at('text').onkeydown = event => { if (event.key === 'Tab' && !event.shiftKey) { event.preventDefault(); document.execCommand('insertText', false, '  '); } };
  at('world').onchange = () => { show(); play(at('world').value); };
  at('file').onchange = read;
  at('fresh').onclick = () => play(at('world').value, true);

  const made_there = new Files();
  // A command of `puckc`. What it changes in the sources counts as an edit.
  const command = async line => {
    say(3, `puckc ${line}\n`);
    // What a command wrote can be read by `show`.
    if (line.startsWith('show ')) { const bytes = made_there.get(line.slice(5).trim()); say(bytes ? 1 : 2, bytes ? decode(bytes) : 'there is no such file\n'); return bytes ? 0 : 1; }
    const parts = (line.match(/"[^"]*"|\S+/g) ?? []).map(word => word.replace(/^"|"$/g, '')), all = await author_parts();
    // A run plays without a picture. What commands write under /out stays for the next one.
    const own = new Player('', new Files(), null);
    own.files.take(all_of(made_there));
    own.files.listeners.push(changed => made.worker.postMessage({ files: changed }));
    const made = await puckc(parts, [...all_of(all.files), ...edits, ...all_of(made_there)], { files: changed => { own.files.take(changed.filter(([path]) => path.startsWith('/out/'))); for (const [path, bytes] of changed) if (path.startsWith('/worlds/') && bytes && decode(bytes) !== decode(files.get(path) ?? new Uint8Array())) edit(path, bytes); read(); }, run: async ({ words }) => { const code = await own.start(words); own.files.tell(); made.worker.postMessage({ ended: { code } }); }, end: hard => own.program?.stop(hard === 'hard') });
    const { code } = await made.done;
    made_there.take(all_of(own.files));
    if (code !== 0) say(3, `ended with ${code}\n`);
    return code;
  };
  at('fix').onclick = () => command(`check --fix /worlds/${at('world').value}`);
  const lines = [];
  at('command').onkeydown = event => {
    if (event.key === 'ArrowUp') { at('command').value = lines.at(-1) ?? ''; return; }
    if (event.key !== 'Enter' || !at('command').value.trim()) return;
    lines.push(at('command').value); command(at('command').value.trim().replace(/^puckc /, '')); at('command').value = '';
  };
  Object.assign(globalThis.puck, { command, edit, play });
  at('world').value = first; show();
  await play(first);
}

start().catch(error => say(2, `${error.stack ?? error}\n`));
