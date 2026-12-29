// The page: it loads the parts, keeps what is to stay in the browser, hands on what the player does, and shows what the
// programs say. Playing is `puck run`, the host that `src/host` is on every system, on the thread of the page. What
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
  // What the browser has not said it keeps: by path, the path with its bytes, or with null for a file that is gone.
  waiting = new Map();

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

  change(work, then, failed = () => {}, durability = 'relaxed') {
    const change = this.base.transaction('files', 'readwrite', { durability });
    change.oncomplete = then;
    change.onabort = () => {
      say(wrong, `The browser kept no save: ${change.error?.message}\n`);
      failed(change.error);
    };
    work(change.objectStore('files'));
    change.commit?.();
  }

  // A step that the browser gives up, as where there is no room, has files that a later one can name. So each step has all
  // that waits.
  write(all, then = () => {}, failed, durability) {
    if (!this.mine) return;
    for (const one of all) this.waiting.set(one[0], one);
    const step = [...this.waiting.values()];
    this.change(files => {
      for (const [path, bytes] of step) if (bytes) files.put(bytes, path); else files.delete(path);
    }, () => {
      for (const one of step) if (this.waiting.get(one[0]) === one) this.waiting.delete(one[0]);
      then();
    }, failed, durability);
  }

  // The same for who waits until the browser says that all of it lies on the disk, as far as it asks its system for that.
  // Resolves to 0, or to a number of Linux for why not (`Files.keeper`).
  store(all) {
    if (!this.mine) return Promise.resolve(95);
    return new Promise(done => {
      this.write(all, () => done(0), error => done(error?.name === 'QuotaExceededError' ? 28 : 5), 'strict');
    });
  }

  clear(front) {
    if (!this.mine) return;
    for (const path of [...this.waiting.keys()]) if (path.startsWith(front)) this.waiting.delete(path);
    this.change(files => files.delete(this.range(front)));
  }
}

// ---- What the player does

// What the page tells of, as `WebInput.Heard` has it: what it is, how it goes on, its number, when it was, where, and what
// else there is to say of a gamepad.
const sorts = { key: 1, touch: 2, gamepad: 3, leave: 4, mouse: 5, text: 6, compose: 7, letter: 8, size: 9 };
const begins = 0, moves = 1, ends = 2, turns = 3, cancels = 4, places = 5, every_key = 0xffffffff;
const heard = [], heard_words = 10;
// What the world wants of the player, as `InputRequests.Requests` has it.
const wants_keys = 1, wants_mouse = 2, wants_text = 8;
let bells = [], keys = new Map(), requests = 0;
const tell = (sort, way, id = 0, x = 0, y = 0, { more = 0, buttons = 0, triggers = 0, device = 0, at = performance.now() } = {}) => {
  heard.push([sort, way, id, at, x, y, more, buttons, triggers, device]);
  for (const [program, word] of bells.splice(0)) if (!program.dead) program.ring(word);
};
const events = (program, to, most, bell) => {
  const some = heard.splice(0, most), now = performance.now();
  const out = new Int32Array(program.memory.buffer, Number(to), heard_words * some.length);
  // The program has a clock of its own, so it hears how many microseconds ago each thing was.
  some.forEach((one, k) => out.set(one.with(3, Math.max(0, Math.min(1e8, (now - one[3]) * 1000))), heard_words * k));
  bells = [[program, bell]];
  return some.length;
};
const tell_size = () => tell(sorts.size, begins, 0, canvas.clientWidth, canvas.clientHeight);
new ResizeObserver(tell_size).observe(canvas);

// What is written goes through a field that nobody sees, so that a phone shows its keyboard, and an input method shows its
// choices beside the caret of the world.
const writer = document.createElement('textarea');
Object.assign(writer, { tabIndex: -1, autocapitalize: 'sentences', autocomplete: 'off', spellcheck: false });
writer.setAttribute('aria-label', 'What is written in the world');
writer.style.cssText = 'position:fixed;left:0;top:0;width:1px;height:1em;opacity:0;border:0;padding:0;resize:none;pointer-events:none';
canvas.after(writer);
const write_text = text => { for (const one of text) tell(sorts.text, begins, one === '\n' ? 0 : one.codePointAt(0)); };
const compose = (text, caret = text.length) => {
  tell(sorts.compose, begins, new TextEncoder().encode(text.slice(0, caret)).length);
  for (const one of text) tell(sorts.compose, moves, one.codePointAt(0));
};
let is_composing = false;
writer.addEventListener('compositionstart', () => { is_composing = true; });
writer.addEventListener('compositionupdate', event => compose(event.data ?? ''));
writer.addEventListener('compositionend', event => {
  is_composing = false;
  compose('');
  write_text(event.data ?? '');
  writer.value = '';
});
writer.addEventListener('input', event => {
  if (is_composing || event.isComposing) return;
  // compositionend already committed and emptied the field. A trailing input can repeat its data.
  if (writer.value && event.inputType !== 'insertFromComposition') write_text(writer.value);
  writer.value = '';
});
const write_at = (x, y, height) => {
  const box = canvas.getBoundingClientRect();
  Object.assign(writer.style, {
    left: `${box.left + x * box.width / 65535}px`, top: `${box.top + y * box.height / 65535}px`,
    height: `${Math.max(1, height * box.height / 65535)}px`, fontSize: `${Math.max(1, height * box.height / 65535)}px`,
  });
};
const steers = target => target === canvas || target === writer || target === document.body;
const focus = () => (requests & wants_text ? writer : canvas).focus({ preventScroll: true });

const press = (event, way) => {
  const key = keys.get(event.code);
  // With a seat for the keyboard, Ctrl and Alt are keys as the others are.
  const is_command = event.metaKey || (!(requests & wants_keys) && (event.ctrlKey || event.altKey));
  if (!steers(event.target) || is_command || !key) return;
  // An input method has taken it.
  if (event.isComposing || event.key === 'Process') return;
  // What a key writes is left to the field.
  const writes = requests & wants_text && !event.ctrlKey && (event.key.length === 1 || event.key === 'Dead');
  if (!writes) event.preventDefault();
  if (event.repeat) return;
  if (way === begins) speaker.wake();
  // Whoever types steers, so the browser gives the mouse again.
  if (event.code === 'Escape') escaped = performance.now(); else if (way === begins) take_mouse();
  tell(sorts.key, way, key, 0, 0, { at: event.timeStamp });
};
addEventListener('keydown', event => press(event, begins));
addEventListener('keyup', event => press(event, ends));
addEventListener('blur', () => tell(sorts.key, ends, every_key));

// Which letter each key writes. Chrome and Edge say it, and others do not.
const tell_letters = async () => {
  const letters = await navigator.keyboard?.getLayoutMap?.().catch(() => undefined);
  for (const [code, letter] of letters ?? []) if (keys.has(code)) tell(sorts.letter, begins, keys.get(code), letter.codePointAt(0));
};

// The mouse of a world that wants it for itself. A browser gives it back at the key Escape and tells the page nothing of
// that key, so the page says so to the world.
let escaped = 0, gives_back = false;
const has_mouse = () => document.pointerLockElement === canvas;
const take_mouse = () => {
  if (!(requests & wants_mouse) || has_mouse()) return;
  // Not every browser gives the way of the mouse as it is.
  canvas.requestPointerLock({ unadjustedMovement: true })?.catch?.(() => canvas.requestPointerLock()?.catch?.(() => {}));
};
document.addEventListener('pointerlockchange', () => {
  const key = keys.get('Escape'), was_told = performance.now() - escaped < 100;
  if (!has_mouse() && !gives_back && requests & wants_mouse && document.hasFocus() && !was_told) {
    tell(sorts.key, begins, key);
    setTimeout(() => tell(sorts.key, ends, key), 60);
  }
  gives_back = false;
});
const use_keys = (names, wants) => {
  const had = requests;
  keys = new Map(Array.from({ length: names.length >> 1 }, (_, k) => [names[2 * k], Number(names[2 * k + 1])]));
  requests = wants;
  tell_size();
  if (wants & wants_keys && !(had & wants_keys)) tell_letters();
  if ((had ^ wants) & wants_text && steers(document.activeElement)) {
    if (is_composing) compose('');
    is_composing = false;
    focus();
  }
  if (!(wants & wants_mouse) && has_mouse()) {
    gives_back = true;
    document.exitPointerLock();
  }
};
const place_of = event => {
  const box = canvas.getBoundingClientRect();
  return [Math.round(event.clientX - box.left), Math.round(event.clientY - box.top)];
};
canvas.addEventListener('mousemove', event => {
  if (has_mouse()) tell(sorts.mouse, moves, 0, event.movementX, event.movementY, { at: event.timeStamp });
  else tell(sorts.mouse, places, 0, ...place_of(event), { at: event.timeStamp });
});
// A wheel that tells lines or pages has three lines, or one page, to a step, and one that tells pixels has 100.
let wheel_x = 0, wheel_y = 0;
canvas.addEventListener('wheel', event => {
  if (!(requests & wants_keys)) return;
  event.preventDefault();
  const step = [100, 3, 1][event.deltaMode] ?? 100;
  wheel_x += event.deltaX / step * 120;
  wheel_y -= event.deltaY / step * 120;
  const x = Math.trunc(wheel_x), y = Math.trunc(wheel_y);
  wheel_x -= x;
  wheel_y -= y;
  if (x || y) tell(sorts.mouse, turns, 0, x, y, { at: event.timeStamp });
}, { passive: false });
const click = way => event => {
  event.preventDefault();
  focus();
  if (requests & wants_mouse && !has_mouse()) {
    if (way === begins) take_mouse();
    return;
  }
  tell(sorts.mouse, places, 0, ...place_of(event), { at: event.timeStamp });
  tell(sorts.mouse, way, event.button, 0, 0, { at: event.timeStamp });
};
canvas.addEventListener('mousedown', click(begins));
addEventListener('mouseup', event => { if (event.target === canvas || event.buttons === 0) click(ends)(event); });
canvas.addEventListener('contextmenu', event => event.preventDefault());

// Fingers and pens. The mouse is told above. A device that does not say how hard it is touched says 0 or a half.
const point = way => event => {
  if (event.pointerType === 'mouse') return;
  const force = event.pressure === 0 || event.pressure === 0.5 ? 65535 : Math.round(event.pressure * 65534);
  const more = { more: force, buttons: event.pointerType === 'pen' ? 3 : 2, at: event.timeStamp };
  tell(sorts.touch, way, event.pointerId, ...place_of(event), more);
};
canvas.addEventListener('pointerdown', event => {
  if (event.pointerType !== 'mouse') {
    // Without this a browser makes a mouse of the finger behind it.
    event.preventDefault();
    focus();
  }
  // A browser refuses this for a mouse that is locked, and the mouse is told by its own events.
  if (event.pointerType !== 'mouse') canvas.setPointerCapture(event.pointerId);
  point(begins)(event);
});
canvas.addEventListener('pointermove', event => { if (event.buttons) point(moves)(event); });
canvas.addEventListener('pointerup', point(ends));
canvas.addEventListener('pointercancel', point(cancels));
for (const sort of ['touchstart', 'touchend']) canvas.addEventListener(sort, event => event.preventDefault(), { passive: false });

// A browser says nothing when a gamepad changes, so it is asked often while there is one. It says neither how a gamepad is held
// nor what its battery has, and shows a gamepad only once one of its buttons was pressed.
const gamepads = new Map();
const device_of = id => {
  const [, vendor, product] = /vendor:\s*([0-9a-f]{4})\s*product:\s*([0-9a-f]{4})/i.exec(id) ?? /^([0-9a-f]{1,4})-([0-9a-f]{1,4})-/i.exec(id) ?? [];
  return vendor ? (parseInt(vendor, 16) << 16) | parseInt(product, 16) : 0;
};
const poll = () => {
  for (const gamepad of navigator.getGamepads?.() ?? []) {
    if (!gamepad?.connected) continue;
    const [x, y, u, v] = [0, 1, 2, 3].map(k => Math.round((gamepad.axes[k] ?? 0) * 32767));
    const pressed = gamepad.buttons.reduce((all, one, k) => (one.pressed && k < 32 ? all | 1 << k : all), 0);
    const [left, right] = [6, 7].map(k => Math.round((gamepad.buttons[k]?.value ?? 0) * 32767));
    const more = (u & 0xffff) | v << 16, now = `${x} ${y} ${more} ${pressed} ${left} ${right}`;
    if (gamepads.get(gamepad.index) !== now) {
      const at = Math.min(performance.now(), gamepad.timestamp || Infinity);
      tell(sorts.gamepad, begins, gamepad.index, x, y, { more, buttons: pressed, triggers: left | right << 16, device: device_of(gamepad.id), at });
    }
    gamepads.set(gamepad.index, now);
  }
  if (gamepads.size) setTimeout(poll, 4); else requestAnimationFrame(poll);
};
const shaking = new Map();
const stop_renewal = index => {
  clearTimeout(shaking.get(index));
  shaking.delete(index);
};
addEventListener('gamepaddisconnected', ({ gamepad }) => {
  stop_renewal(gamepad.index);
  if (gamepads.delete(gamepad.index)) tell(sorts.gamepad, ends, gamepad.index);
});
// The motors stop by themselves after 5 seconds, so whoever goes on is told again before that.
const shake = (index, low, high, left, right) => {
  stop_renewal(index);
  const pad = navigator.getGamepads?.()[index], motors = pad?.vibrationActuator;
  if (!pad?.connected || !motors) return;
  if (low || high || left || right) shaking.set(index, setTimeout(shake, 4000, index, low, high, left, right));
  const how = {
    duration: low || high || left || right ? 5000 : 0, startDelay: 0, strongMagnitude: low / 255, weakMagnitude: high / 255,
    leftTrigger: left / 255, rightTrigger: right / 255,
  };
  const has_triggers = motors.effects?.includes?.('trigger-rumble') && (left || right);
  motors.playEffect?.(has_triggers ? 'trigger-rumble' : 'dual-rumble', how)?.catch?.(() => {});
};

// ---- What the player hears

// The samples of the world, one piece behind the other. A browser plays nothing before the player has touched the page.
const speaker = {
  ahead: 0.08,         // Known to src/os/web/web.puck too.
  end: 0,
  wake() { if (this.context?.state === 'suspended') this.context.resume().catch(() => {}); },
  open(rate) {
    if (this.context?.sampleRate === rate) return;
    this.context?.close();
    this.context = new AudioContext({ sampleRate: rate, latencyHint: 'interactive' });
    this.end = 0;
  },
  // How many samples are to come, so that so much of a second waits.
  room(rate) {
    try { this.open(rate); } catch { return 0; }
    if (this.context.state !== 'running') return 0;
    const waits = Math.max(0, this.end - this.context.currentTime);
    return Math.max(0, Math.round((this.ahead - waits) * rate));
  },
  play(samples, rate) {
    const count = samples.length / 2, { context } = this, buffer = context.createBuffer(2, count, rate);
    for (let side = 0; side < 2; side++) {
      const to = buffer.getChannelData(side);
      for (let k = 0; k < count; k++) to[k] = samples[2 * k + side] / 32768;
    }
    if (this.end < context.currentTime) this.end = context.currentTime + 0.02;
    const source = context.createBufferSource();
    source.buffer = buffer;
    source.connect(context.destination);
    source.start(this.end);
    this.end += count / rate;
  },
};
addEventListener('pointerdown', () => speaker.wake());

// ---- Datagrams

// What a world sends and gets (`Datagrams.Batch`) goes by a WebSocket to the server of the page, which has a UDP socket for it.
// Only `?network` lets a world do that, once the player took it. A batch has 8 bytes and then 16 datagrams of 128, whose first
// 8 say whom and how long.
const datagrams_most = 16, datagram_bytes = 128, bytes_most = 120;
const datagrams = {
  came: [], asked: '',
  send(batch) {
    const view = new DataView(batch.buffer, batch.byteOffset, batch.byteLength), port = view.getUint16(0, true);
    const asked = port ? `port=${port}${view.getUint8(2) ? '&near' : ''}` : '';
    // WebDatagramSockets polls the same request until the relay answers. The node owns the retry interval.
    if (asked !== this.asked) this.open(asked);
    if (this.socket?.readyState === WebSocket.CONNECTING) return 2;
    if (this.socket?.readyState !== WebSocket.OPEN) return 0;
    let result = 1;
    for (let k = 0; k < Math.min(view.getUint32(4, true), datagrams_most); k++) {
      const from = 8 + datagram_bytes * k, long = Math.min(view.getUint16(from + 6, true), bytes_most);
      if (!view.getUint16(from + 4, true)) { result = 3; continue; }
      const one = new Uint8Array(6 + long), head = new DataView(one.buffer);
      head.setUint32(0, view.getUint32(from, true));
      head.setUint16(4, view.getUint16(from + 4, true));
      one.set(batch.subarray(from + 8, from + 8 + long), 6);
      this.socket.send(one);
    }
    return result;
  },
  open(asked) {
    this.socket?.close();
    const came = [];
    Object.assign(this, { asked, came, socket: null });
    if (!asked) return;
    this.socket = new WebSocket(`ws://${location.host}/datagrams?${asked}`);
    this.socket.binaryType = 'arraybuffer';
    this.socket.onmessage = ({ data }) => {
      if (data.byteLength >= 6 && data.byteLength <= 6 + bytes_most && came.length < 256) came.push(new Uint8Array(data));
    };
  },
  receive(batch) {
    const view = new DataView(batch.buffer, batch.byteOffset, batch.byteLength), some = this.came.splice(0, datagrams_most);
    some.forEach((one, k) => {
      const to = 8 + datagram_bytes * k, head = new DataView(one.buffer, one.byteOffset, one.byteLength);
      view.setUint32(to, head.getUint32(0), true);
      view.setUint16(to + 4, head.getUint16(4), true);
      view.setUint16(to + 6, one.length - 6, true);
      batch.set(one.subarray(6), to + 8);
    });
    view.setUint32(4, some.length, true);
    return this.socket?.readyState === WebSocket.OPEN ? some.length : -1;
  },
};

// ---- The parts

const load = async path => {
  const got = await fetch(path);
  if (!got.ok) throw new Error(`the server has no ${path}: ${got.status}`);
  return new Uint8Array(await got.arrayBuffer());
};
const later = work => { let made; return () => made ??= work(); };
const host_bytes = later(() => load('host.wasm'));
// A browser keeps the code that it made of a module which it compiled as it came. Not every server says what it is.
const compiler = () => WebAssembly.compileStreaming(fetch('puckc.wasm'))
  .catch(async () => WebAssembly.compile(await load('puckc.wasm')));
// What only an author needs comes when somebody edits or asks.
const author_parts = later(async () => {
  const [module, sources, worlds] = await Promise.all([compiler(), load('sources'), load('worlds')]);
  const files = unpack(worlds, unpack(sources));
  files.put('/web/host.wasm', await host_bytes());
  return { module, files };
});

// ---- Playing

let card, player, kept;

// What draws nothing, for a run without a picture.
const no_picture = Object.fromEntries(['program', 'pipeline', 'made', 'next', 'draw', 'release'].map(name => [name, () => 0]));
no_picture.begin = () => 2;

// What of a store says how it runs now, and not where the worlds are.
const is_passing = path => path.endsWith('/running') || path.endsWith('/log.txt') || path.endsWith('/records.txt');

// The program that plays the store [name] under /out/run, whose files are [files]. The one that the page [shows] has
// the picture, if there is one, hears the player, and is kept for the next visit.
class Player {
  constructor(name, files, shows) {
    this.name = name;
    this.files = files;
    this.root = '/out/run/' + name;
    this.shows = shows;
    if (shows && !asks.has('replay')) {
      const lasting = all => all.filter(([path]) => !is_passing(path));
      files.listeners.push(all => kept.write(lasting(all)));
      files.keeper = (all, path) => (is_passing(path) ? 95 : kept.store(lasting(all)));
    }
  }

  start(words) {
    const drawn = this.shows ? card : undefined;
    const program = this.program = new Program(this.files, ['puck', ...words], {
      say, most: 4096, shared: isolated && !asks.has('alone'), low: asks.has('low'),
      events: this.shows ? events : undefined, keys: use_keys, write_at, shake, sound: this.shows ? speaker : undefined,
      datagrams: is_networked() ? datagrams : undefined,
      imports: { gpu: drawn ? drawn.calls(() => program) : no_picture },
    });
    this.ended = host_bytes().then(bytes => program.run(bytes)).catch(error => { say_error(error); return 1; });
    this.ended.then(code => {
      this.over = true;
      if (code !== 0) say(wrong, `the world ended with ${code}\n`);
    });
    return this.ended;
  }

  async stop() {
    this.stopped = true;
    if (!this.program || this.over) return;
    this.program.stop();
    await Promise.race([this.ended, new Promise(done => setTimeout(done, 4000))]);
    this.files.tell();
    this.program.stop(true);
    this.over = true;
  }
}

// ---- What the player gives a world (`spec/release.md` §4)

// A file of lines that have a name, a blank and what belongs to it.
const pairs_of = bytes => {
  const lines = decode(bytes ?? new Uint8Array()).split('\n').filter(line => line);
  return new Map(lines.map(line => line.split(' ')));
};
const lines_of = pairs => encode([...pairs].map(one => one.join(' ') + '\n').join(''));
// The names of the data that the world in the store at [root] asks for, each with the digest of what it has.
const data_of = (files, root) => pairs_of(files.get(root + 'data'));
const digest_of = async bytes => {
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
  return [...digest].map(one => one.toString(16).padStart(2, '0')).join('');
};
async function give(files, root, name, bytes) {
  const names = data_of(files, root), digest = bytes.length ? await digest_of(bytes) : '';
  names.set(name, digest);
  const all = [[root + 'data', lines_of(names)]];
  if (digest) all.push([`${root}objects/${digest}`, bytes]);
  files.take(all);
  // A replay leaves nothing in the browser, and so does what it was given.
  if (!asks.has('replay')) kept.write(all);
}

// Shows a panel with [text] and a field for each of [names], and resolves to what was chosen: bytes by name. The fields
// begin with the words that [offered] has for them. With [other] there is a second button to say no, for which this
// resolves to null, and Enter presses that one.
const ask = (text, names, press, offered = new Map(), other = '') => new Promise(done => {
  const panel = at('panel'), form = document.createElement('form'), button = document.createElement('button');
  const no = document.createElement('button');
  const rows = names.map(name => {
    const row = document.createElement('label'), file = document.createElement('input');
    const words = document.createElement('input');
    Object.assign(file, { type: 'file', name });
    Object.assign(words, { name: name + '.words', placeholder: 'or words', value: offered.get(name) ?? '' });
    row.append(name, file, words);
    return { name, row, file, words };
  });
  button.textContent = press;
  Object.assign(no, { type: 'button', textContent: other });
  form.append(text, ...rows.map(one => one.row), button, ...(other ? [no] : []));
  panel.replaceChildren(form);
  panel.hidden = false;
  (other ? no : button).focus();
  const end = async (more, is_no = false) => {
    const chosen = is_no ? null : new Map(more);
    for (const { name, file, words } of is_no ? [] : rows) {
      if (file.files[0]) chosen.set(name, new Uint8Array(await file.files[0].arrayBuffer()));
      else if (words.value) chosen.set(name, encode(words.value));
    }
    panel.hidden = true;
    panel.ondrop = panel.ondragover = null;
    canvas.focus();
    done(chosen);
  };
  form.onsubmit = event => {
    event.preventDefault();
    speaker.wake();
    end();
  };
  no.onclick = () => {
    speaker.wake();
    end([], true);
  };
  // A file that is dropped is the first one.
  panel.ondragover = event => event.preventDefault();
  panel.ondrop = async event => {
    event.preventDefault();
    const [file] = event.dataTransfer.files;
    if (file && names.length) end([[names[0], new Uint8Array(await file.arrayBuffer())]]);
  };
});

// ---- What a link says

// Anybody can write a link, so what it says of the world beside its data is asked for too, unless the player took the same
// before. After a no the page goes on as if the link had not said it. What the player took lies beside the world as the
// file `link`.
const taken_by = async (text, press, other, name) => {
  if (await ask(`The link that you followed ${text}`, [], press, undefined, other)) return true;
  asks.delete(name);
  return false;
};
// Whether worlds send and get datagrams. A replay has its own, and sends none.
const is_networked = () => asks.has('network') && !asks.has('replay');
const is_seed = text => /^[0-9a-f]{1,32}$/i.test(text);
// Zeros behind a seed say nothing.
const seed_of = text => text.toLowerCase().replace(/0+$/, '');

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
    kept.clear('/out/cache/');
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
    const all = [...files.list(), ...edits, ...own.files.list(), ...await kept.read('/out/cache/')];
    if (mine !== turn) return;
    // The worlds of a store that plays here take edits of what plays.
    if (own.program && !own.over) more.push('--joins');
    const how = [...(is_networked() ? ['--network'] : []), ...(card ? [] : ['--headless'])];
    const words = ['run', '/worlds/' + folder, '--out', '/out', ...more, ...how];
    const made = await puckc(words, all, own, changed => {
      const of_store = changed.filter(([path]) => path.startsWith(own.root));
      own.files.take(of_store);
      kept.write(changed.filter(([path]) => path.startsWith('/out/cache/')));
      kept.write(of_store.filter(([path]) => !path.endsWith('/running')));
    });
    if (mine !== turn) { made.worker.terminate(); return; }
    session = made;
    own.files.listeners.push(all => { if (session === made) made.worker.postMessage({ files: all }); });
    made.done.then(() => { if (session === made) session = undefined; });
  };

  const play = async (next, fresh = false, asks_data = false) => {
    const mine = ++turn;
    session?.worker.terminate();
    session = undefined;
    await player?.stop();
    if (mine !== turn) return;
    folder = next;
    const name = worlds.get(folder), root = `/out/run/${name}/`;
    const files = unpack(await load(`play/${folder}`)), was_there = await kept.read(root);
    let saved = fresh ? [] : was_there;
    if (fresh) kept.clear(root);
    const replay = asks.get('replay'), took = pairs_of(was_there.find(([path]) => path === root + 'link')?.[1]);
    const has_save = saved.some(([path]) => path.startsWith(root + 'saves/'));
    let seed = replay ? null : asks.get('seed');
    if (seed && !is_seed(seed)) {
      say(wrong, `\`${seed}\` is no seed, which has 1 to 32 hexadecimal digits, so nothing begins again.\n`);
      seed = null;
    }
    if (seed && has_save) {
      const text = `begins ${name} again with the seed ${seed}. What you played of it is gone then.`;
      if (took.get('seed') === seed_of(seed) || !await taken_by(text, 'Begin again', 'Go on', 'seed')) seed = null;
      if (mine !== turn) return;
    }
    if (is_networked() && !took.has('network')) {
      const text = `lets ${name} send datagrams to other machines and get theirs.`;
      if (await taken_by(text, 'Allow', 'Play without', 'network')) took.set('network', 'yes');
      if (mine !== turn) return;
    }
    // The save goes in one step with the word that the player took this. The data of the world stays.
    const stays = ([path]) => !seed || path === root + 'data' || path.startsWith(root + 'objects/');
    if (seed) took.set('seed', seed_of(seed)); else if (fresh) took.delete('seed');
    const gone = saved.filter(one => !stays(one)).map(([path]) => [path, null]);
    kept.write([...gone, [root + 'link', took.size ? lines_of(took) : null]]);
    saved = saved.filter(stays);
    files.take(saved);
    const has = data_of(files, root), names = [...has.keys()], offered = new Map();
    // Anybody can write a link. What it brings for the world is only offered, unless the player took the same before.
    for (const one of names) {
      const words = asks.get(one);
      if (words && await digest_of(encode(words)) !== has.get(one)) offered.set(one, words);
    }
    // A world is asked for once, unless the author wants to give it something else.
    const is_asked = asks_data || offered.size > 0 || (names.length && names.every(one => !has.get(one)));
    if (is_asked) {
      const by_link = offered.size ? ` The link that you followed brings ${[...offered.keys()].join(' and ')}.` : '';
      const stays = asks.has('replay') ? 'They are gone after the replay.' : 'They stay in this browser.';
      const chosen = await ask(`${name} takes these from you. ${stays}${by_link}`, names, 'Play', offered);
      for (const [one, bytes] of chosen) await give(files, root, one, bytes);
    }
    if (mine !== turn) return;
    at('data').hidden = !names.length;
    const own = player = new Player(name, files, true);
    // A save of an older release goes over to this one by way of its sources, and so does one that an author changed.
    // A replay plays apart from the world that the browser keeps, and leaves that as it is.
    const is_changed = !replay && [...edits.keys()].some(path => path.startsWith(`/worlds/${folder}/`));
    if (seed) await author('--seed', seed);
    else if (!replay && ((saved.length && is_new) || is_changed)) await author();
    else {
      const how = replay ? ['--replay', `${root}replays/${replay}.replay`]
        : ['--follow', ...(is_networked() ? ['--network'] : [])];
      const words = ['run', `/out/run/${name}`, ...how];
      // A world that ends by itself can be played again.
      player.start(words).then(async () => {
        if (mine !== turn || own.stopped || session) return;
        await ask(`${name} has ended.`, [], 'Play again');
        if (mine === turn) play(next).catch(say_error);
      });
    }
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

    // What was typed since the last edit and in which file, until it goes on as one. The box shows another file next, so its
    // text is taken as it is typed.
    let typed;
    const settle = () => {
      const [path, text] = typed ?? [];
      typed = undefined;
      if (path) edit(path, encode(text));
    };

    // A command of `puckc`. What it changes in the sources counts as an edit, and what it writes under /out stays for
    // the next one. A run plays without a picture.
    const command = async line => {
      settle();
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
        settle();
        read();
      });
      own.files.listeners.push(changed => made.worker.postMessage({ files: changed }));
      const code = await made.done;
      made_there.take(own.files.list());
      if (code !== 0) say(own_word, `ended with ${code}\n`);
    };

    at('text').oninput = () => {
      typed = [at('file').value, at('text').value];
      soon(settle, 250);
    };
    at('text').onkeydown = event => {
      if (event.key !== 'Tab' || event.shiftKey) return;
      event.preventDefault();
      document.execCommand('insertText', false, '  ');
    };
    at('world').onchange = () => { settle(); show(); play(at('world').value).catch(say_error); };
    at('file').onchange = () => { settle(); read(); };
    at('fresh').onclick = () => play(at('world').value, true).catch(say_error);
    at('data').onclick = () => play(at('world').value, false, true).catch(say_error);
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
