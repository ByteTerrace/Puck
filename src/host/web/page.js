// The page: it loads the parts, keeps what is to stay in the browser, hands on what the player does, and shows what the
// programs say. Playing is `puck run`, the host that `src/host` is on every system, on the thread of the page. What
// an author does is `puckc`, in a worker for each command, and `puckc run` takes edits into the world that plays.

import { Card } from './card.js';
import { Files, Program, Sound, isolated, sameSource, unpack } from './system.js';

// What stands around the world is `panel.puck`. A browser without the program of it shows why in place of what others say.
const { page, studio, loadBundle, has_data_sheet } = await import('./panel.js').catch(error => {
  const log = document.querySelector('[role=log]') ?? document.body.appendChild(document.createElement('p'));
  log.textContent = String(error) + ' Try reopening the workshop in a new tab.';
  throw error;
});
const canvas = document.createElement('canvas');
canvas.tabIndex = 0;
canvas.setAttribute('aria-label', 'Game controls. Move with the arrow keys or WASD. Use Space, Enter, E, Q and Shift for actions.');
// It lies over its place and takes no part in the layout: its size follows from that of the place (`Card.next`), rounded to
// whole pixels, and would else push the place a little larger with each frame.
canvas.style.cssText = 'position:absolute;inset:0;width:100%;height:100%;display:block;touch-action:none;outline:none';
document.getElementById('world').style.position = 'relative';
document.getElementById('world').append(canvas);
// What the panel says is an event of its own (`Panel.Saying`).
const hear = (name, does) => document.addEventListener(name, ({ detail }) => does(detail));

// A page without a place for the editor only plays, as one that a studio hands out does.
const asks = new URLSearchParams(location.search), only = asks.has('play') || !document.getElementById('editor');
const encode = text => new TextEncoder().encode(text), decode = bytes => new TextDecoder().decode(bytes);

const report = 1, wrong = 2, own_word = 3;
const say = (kind, text) => page.tell('line', kind, text);
// A page that an author took out has one world and its store, and no compiler to build it anew.
const has_sources = !('alone' in document.body.dataset);
// What only the panel of a studio hears (`studio`).
const note = (name, ...values) => { if (studio && !only) page.tell(name, ...values); };
// What is to come before the world shows, or why it does not.
let loading = '';
const show_loading = text => { loading = text; note('loading', text); };
show_loading('Loading game…');
const finish_loading = (message = '') => {
  if (only) page.tell('frames', 'done');
  else show_loading(message);
};
const say_error = error => {
  const memory = error instanceof RangeError && /WebAssembly\.Memory|allocate memory/i.test(error.message);
  const message = memory ? 'This tab ran out of memory. Close it and reopen the game in a new tab.'
    : 'Couldn’t load the game. See Console for details.';
  if (only || loading) finish_loading(message);
  say(wrong, only && memory ? message + '\n' : `${error?.stack ?? error}\n`);
};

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
    // Pages that authors took out can stand side by side at one address, and each has its own.
    const { locks, storage } = navigator, name = has_sources ? 'puck' : `puck ${location.pathname}`;
    kept.mine = !locks || await new Promise(done => {
      locks.request(name, { ifAvailable: true }, lock => {
        done(lock !== null);
        return lock && new Promise(() => {});
      });
    });
    try {
      const ask = indexedDB.open(name, 1);
      ask.onupgradeneeded = () => ask.result.createObjectStore('files');
      kept.base = await done_of(ask);
    } catch { kept.mine = false; }
    if (!kept.mine) {
      say(wrong, 'This tab can’t save changes. Another tab may be using the same storage, or browser storage may be unavailable.\n');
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
      say(wrong, `The browser couldn’t save your changes. ${change.error?.message}\n`);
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
const sorts = { key: 1, touch: 2, gamepad: 3, leave: 4, mouse: 5, text: 6, compose: 7, letter: 8, size: 9, media: 10 };
const begins = 0, moves = 1, ends = 2, turns = 3, cancels = 4, places = 5, leaves = 6, every_key = 0xffffffff;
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
// A browser counts in CSS pixels, and says apart from that how many pixels of the display are one of those.
const tell_size = () => tell(sorts.size, begins, 0, canvas.clientWidth, canvas.clientHeight, { more: Math.round(devicePixelRatio * 96) });
new ResizeObserver(tell_size).observe(canvas);
const follow_density = () => matchMedia(`(resolution: ${devicePixelRatio}dppx)`).addEventListener('change', () => {
  tell_size();
  follow_density();
}, { once: true });
follow_density();
// What the player has chosen for all pages, with its bit in `Viewports.Media`.
const media = ['(prefers-color-scheme: light)', '(prefers-color-scheme: dark)', '(prefers-reduced-motion: reduce)', '(pointer: coarse)']
  .map(one => matchMedia(one));
const tell_media = () => tell(sorts.media, begins, media.reduce((all, one, k) => all | one.matches << k, 0));
for (const one of media) one.addEventListener('change', tell_media);

// What is written goes through a field that nobody sees, so that a phone shows its keyboard, and an input method shows its
// choices beside the caret of the world.
const writer = document.createElement('textarea');
writer.name = 'world-input';
Object.assign(writer, { tabIndex: -1, autocapitalize: 'sentences', autocomplete: 'off', spellcheck: false });
writer.setAttribute('aria-label', 'Game text input');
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
  tell_media();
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
canvas.addEventListener('mouseleave', event => tell(sorts.mouse, leaves, 0, 0, 0, { at: event.timeStamp }));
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
// A drag may finish outside the canvas. Releases belonging to the editor (in particular a native
// select popup) must never focus the game or send it a mouse event.
const game_buttons = new Set();
const click = way => event => {
  if (way === begins) {
    event.preventDefault();
    focus();
    if (requests & wants_mouse && !has_mouse()) {
      take_mouse();
      return;
    }
    game_buttons.add(event.button);
  } else if (!game_buttons.delete(event.button)) return;
  tell(sorts.mouse, places, 0, ...place_of(event), { at: event.timeStamp });
  tell(sorts.mouse, way, event.button, 0, 0, { at: event.timeStamp });
};
canvas.addEventListener('mousedown', click(begins));
addEventListener('mouseup', click(ends));
addEventListener('blur', event => {
  for (const button of game_buttons) tell(sorts.mouse, ends, button, 0, 0, { at: event.timeStamp });
  game_buttons.clear();
});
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

const speaker = new Sound();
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
// A site can serve one folder at a time. Standalone exports and plain puckc
// pages keep their original wire format. Only the compiler needs every folder.
const split_sources = has_sources && !!loadBundle;
const load_bundle = split_sources ? loadBundle : load;
const source_paths = later(async () => split_sources ? decode(await load('code/files')).trimEnd().split('\n') : []);
const bundles = new Map();
const source_bytes = folder => {
  const path = split_sources ? 'code/' + folder : 'worlds';
  if (!bundles.has(path)) bundles.set(path, load_bundle(path).catch(error => {
    bundles.delete(path);
    throw error;
  }));
  return bundles.get(path);
};
const all_sources = async () => {
  if (!split_sources) return [await source_bytes()];
  const folders = new Set((await source_paths()).map(path => path.split('/')[2]));
  return Promise.all([...folders].map(source_bytes));
};
// A browser keeps the code that it made of a module which it compiled as it came. Not every server says what it is.
const compiler = () => WebAssembly.compileStreaming(fetch('puckc.wasm'))
  .catch(async () => WebAssembly.compile(await load('puckc.wasm')));
// What only an author needs comes when somebody edits or asks.
const author_parts = later(async () => {
  const [module, sources, worlds] = await Promise.all([compiler(), load('sources'), all_sources()]);
  const files = unpack(sources);
  for (const bytes of worlds) unpack(bytes, files);
  files.put('/web/host.wasm', await host_bytes());
  return { module, files };
});
// The sources of the compiler come only for the one who has it build the page, itself in it. A page has them only if
// `puckc page` was asked for them: without them this is null.
const tree_parts = later(async () => {
  const got = await fetch('tree');
  if (got.status === 404) return null;
  if (!got.ok) throw new Error(`the server has no tree: ${got.status}`);
  return unpack(new Uint8Array(await got.arrayBuffer()));
});

// ---- Playing

let card, player, kept;
// Where it stands which store under [root] a world of one's own had last.
const store_path = root => `/settings/store${root}`;
// Whether the author holds the time of the world that plays, and of one that takes its place.
let is_held = false;
let previewRate = 1;
const display_step = 1000 / 60;

// What draws nothing, for a run without a picture.
const no_picture = Object.fromEntries(['program', 'pipeline', 'made', 'next', 'draw', 'release'].map(name => [name, () => 0]));
no_picture.begin = () => 2;

// What of a store says how it runs now, and not where the worlds are.
const is_passing = path => path.endsWith('/running') || path.endsWith('/log.txt') || path.endsWith('/records.txt');

// The program that plays the store [name] under /out/run, whose files are [files]. The one that the page [shows] has
// the picture, if there is one, hears the player, and is kept for the next visit.
class Player {
  constructor(name, files, shows, root = '/out/run/' + name) {
    this.name = name;
    this.files = files;
    this.root = root;
    this.shows = shows;
    if (shows && !asks.has('replay')) {
      const lasting = all => all.filter(([path]) => !is_passing(path));
      files.listeners.push(all => kept.write(lasting(all)));
      files.keeper = (all, path) => (is_passing(path) ? 95 : kept.store(lasting(all)));
    }
  }

  start(words) {
    const drawn = this.shows ? card : undefined;
    // A world may tick less often than the display. Allow up to one second of
    // program time for its first publication, then leave control with the author.
    let remaining = Math.ceil(1000 / display_step);
    const preview = is_held ? () => {
      if (this.stopped || player !== this || program.held === undefined || remaining < 0) return;
      if (remaining-- > 0) return program.step(display_step);
      const message = 'No preview after one second of game time. Press Resume to continue.';
      finish_loading(message);
      say(wrong, message + '\n');
    } : undefined;
    const program = this.program = new Program(this.files, ['puck', ...words], {
      say, most: 4096, shared: isolated && !asks.has('alone'), low: asks.has('low'),
      events: this.shows ? events : undefined, keys: use_keys, write_at, shake, sound: this.shows ? speaker : undefined,
      datagrams: is_networked() ? datagrams : undefined,
      imports: { gpu: drawn ? drawn.calls(() => program, preview, () => {
        if (!this.stopped && player === this) finish_loading();
      }) : no_picture },
    });
    if (this.shows) {
      if (drawn) show_loading('Starting game…');
      // The name of a world of one's own is that of its store, and the author can change it.
      if (this.root.startsWith('/out/own/') && words[1]?.startsWith(this.root + '/')) kept.write([[store_path(this.root), encode(words[1])]]);
      program.speed(previewRate);
      if (is_held) program.hold(true);
      note('began');
      this.onBuild?.(true);
    }
    this.ended = host_bytes().then(bytes => program.run(bytes)).catch(error => { say_error(error); return 1; });
    this.ended.then(code => {
      this.over = true;
      if (this.shows && !this.stopped) finish_loading(code ? 'Game stopped. See Console for details.' : '');
      if (code !== 0) {
        say(wrong, `the world ended with ${code}\n`);
        if (this.shows && !this.stopped) note('fell', code);
      }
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

// A press outside of the open dialog closes it. A drag from inside isn't one.
const shuts_outside = () => {
  const dialog = page.root.querySelector('dialog[open]');
  if (!dialog) return;
  if ('closedBy' in dialog) { dialog.closedBy = 'any'; return; }
  const outside = event => {
    const box = dialog.getBoundingClientRect();
    return event.target === dialog && (event.clientX < box.left || event.clientX >= box.right ||
      event.clientY < box.top || event.clientY >= box.bottom);
  };
  let backdrop = false;
  dialog.addEventListener('pointerdown', event => { backdrop = outside(event); });
  dialog.addEventListener('click', event => { if (backdrop && outside(event)) dialog.close(); });
};
// Asks [text] with a field for each of [names], and resolves to what was chosen: bytes by name. The fields begin with the
// words that [offered] has for them. With [other] there is a second button to say no, for which this resolves to null.
const words = new Map();
hear('words', ({ file, text }) => words.set(file, text));
const ask = (text, names, press, offered = new Map(), other = '') => new Promise((done, fail) => {
  page.files.clear();
  words.clear();
  page.tell('ask', text, press, other);
  for (const name of names) page.tell('field', name, offered.get(name) ?? '');
  // Leave one-answer prompts (Play again) alone.
  if (other) shuts_outside();
  document.addEventListener('answer', async ({ detail }) => {
    try {
      if (!detail.is_yes) return done(null);
      speaker.wake();
      const chosen = new Map();
      for (const name of names) {
        const file = page.files.get(name);
        if (file) chosen.set(name, new Uint8Array(await file.arrayBuffer()));
        else if (words.get(name)) chosen.set(name, encode(words.get(name)));
      }
      canvas.focus();
      done(chosen);
    } catch (error) {
      fail(error);
    } finally {
      page.files.clear();
      words.clear();
    }
  }, { once: true });
});
// Values of a few words fit inside the 64 bytes that the panel keeps of one. Do not retain binary files between runs.
const describe_input = bytes => bytes?.length
  ? { size: bytes.length, value: bytes.length <= 64 ? decode(bytes) : null } : null;
// What the dialog for the data of a world says: a file that the user chose, each row that changed, and that it is over.
const picked = new Map(), given = new Map();
let gives = null;
hear('chooses', ({ file, line }) => {
  const one = file && page.files.get(file);
  if (!one) return;
  picked.set(file, one);
  // The browser tells of no change when the same file is chosen again behind an undo.
  const field = [...page.root.querySelectorAll('dialog input[type=file]')].find(({ name }) => name === file);
  if (field) field.value = '';
  page.tell('picked', line, one.name, one.size);
});
hear('given', ({ file, text, is_yes }) => given.set(file, is_yes ? picked.get(file) : text));
hear('gives', ({ is_yes }) => gives?.(is_yes));
const ask_data = async (name, inputs, offered, again) => {
  const source = offered.size ? `Review text from the link for ${[...offered.keys()].join(' and ')}.` : '';
  const stays = asks.has('replay') ? 'Only for this replay' : 'Stays in this browser';
  const yes = studio && !only ? (again ? 'Apply and restart' : 'Apply data') : 'Play', no = again ? 'Cancel' : 'Skip for now';
  if (!has_data_sheet) return ask(`Add files or text for ${name}. ${stays}. ${source}`, [...inputs.keys()], yes, offered, no);
  page.files.clear();
  for (const all of [picked, given]) all.clear();
  page.tell('takes', name, yes, no, stays, source);
  for (const [key, has] of inputs) page.tell('row', key, !!has, has?.size ?? 0, has?.value ?? '', offered.get(key) ?? '');
  shuts_outside();
  const is_yes = await new Promise(done => { gives = done; });
  gives = null;
  let chosen = null;
  if (is_yes) {
    speaker.wake();
    chosen = new Map();
    for (const [key, one] of given) chosen.set(key, typeof one === 'string' ? encode(one) : new Uint8Array(await one.arrayBuffer()));
    canvas.focus();
  }
  page.files.clear();
  for (const all of [picked, given]) all.clear();
  return chosen;
};
const data_form = () => page.root.querySelector('dialog[open] .row input[type=file]')?.form;
// Each input has one value. Switching from a file to text (or back) must also clear the old choice in the panel.
for (const type of ['input', 'change']) document.addEventListener(type, ({ target }) => {
  if (!target.value || !target.form || target.form !== data_form()) return;
  const file = target.type === 'file';
  if (type !== (file ? 'change' : 'input')) return;
  const other = target.closest('.row')?.querySelector(file ? 'input[type=text]' : 'input[type=file]');
  if (!other?.value) return;
  other.value = '';
  other.dispatchEvent(new Event(file ? 'input' : 'change', { bubbles: true }));
});
// A drop fills just its own row. Never submit a multi-input form or guess which input takes the file.
const drop_form = () => page.root.querySelector('dialog[open] :is(.row, .data-row) input[type=file]')?.form;
let under = null;
const drags_over = place => {
  if (under !== place) under?.classList.remove('over');
  under = place;
  place?.classList.add('over');
};
document.addEventListener('dragover', event => {
  if (!drop_form()) return;
  event.preventDefault();
  drags_over(event.target.closest?.('.data-drop, .data-drop-small') ?? null);
});
document.addEventListener('dragleave', event => { if (!event.relatedTarget) drags_over(null); });
document.addEventListener('drop', event => {
  drags_over(null);
  const form = drop_form();
  if (!form || !event.dataTransfer.files.length) return;
  event.preventDefault();
  const field = event.target.closest('.row, .data-row')?.querySelector('input[type=file]') ??
    (form.querySelectorAll('input[type=file]').length === 1 && form.querySelector('input[type=file]'));
  if (!field || field.form !== form) return;
  field.files = event.dataTransfer.files;
  field.dispatchEvent(new Event('change', { bubbles: true }));
});

// ---- What a link says

// Anybody can write a link, so what it says of the world beside its data is asked for too, unless the player took the same
// before. After a no the page goes on as if the link had not said it. What the player took lies beside the world as the
// file `link`.
const taken_by = async (text, press, other, name) => {
  if (await ask(text, [], press, undefined, other)) return true;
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
// of the files that it wrote, and [rests] that nothing more comes of the last ones that it got. Returns the worker and a promise of its exit code.
async function puckc(args, files, player, changed, rests, build, log = say) {
  return compile(build ?? await author_parts(), args, files, changed, log, player, rests);
}

// Once the inputs are available, the caller owns the worker immediately, including on cancellation.
function compile({ module, library }, args, files, changed, log, player, rests) {
  if (library) files = [...files, ...library];
  return run_command(module, ['puckc', ...args], files, changed, log, player, rests);
}

// With [programs], which are pairs of a path and a module, the command can start these and what it builds itself.
function run_command(module, args, files, changed, log, player, rests, programs) {
  const worker = new Worker(new URL('system.js', import.meta.url), { type: 'module' });
  const play = async words => {
    const code = await (player.program && !player.over ? player.ended : player.start(words));
    player.files.tell();
    worker.postMessage({ ended: code });
  };
  const done = new Promise(end => {
    worker.onmessage = ({ data }) => {
      if (data.text !== undefined) log(data.kind, data.text);
      else if (data.files) changed(data.files);
      else if (data.run && player) play(data.run).catch(error => {
        log(wrong, String(error) + '\n');
        worker.postMessage({ ended: 1 });
      });
      else if (data.run) {
        worker.terminate();
        log(wrong, 'Unexpected request to run a game during a build.\n');
        end(1);
      }
      else if (data.rests) rests?.();
      else if (data.end) player?.program?.stop(data.end === 'hard');
      else if ('code' in data) { worker.terminate(); end(data.code); }
    };
    worker.onerror = event => { worker.terminate(); log(wrong, `${event.message}\n`); end(1); };
  });
  try { worker.postMessage({ command: { module, args, files, programs } }); }
  catch (error) { worker.terminate(); throw error; }
  return { worker, done };
}

async function start() {
  const [storage, catalog, release] = await Promise.all([Kept.open(), load('plays'), load('version')]);
  kept = storage;
  const plays = decode(catalog), version = decode(release);
  // Each world by its name, with the folder that it lies in and the store in which the worlds of that folder play
  // together.
  const worlds = new Map(plays.trim().split('\n').map(line => line.split(' '))
    .flatMap(([folder, store, ...names]) => names.map(name => [name, { folder, store }])));
  if (only) page.tell('alone');
  poll();

  // What an older release kept of its work says nothing to this one. The saves stay.
  const [previous, changes, personal, recent] = await Promise.all([
    kept.read('/version'), kept.read('/worlds/'), kept.read('/settings/own/'), studio && kept.read('/settings/world'),
  ]);
  const was = decode(previous[0]?.[1] ?? new Uint8Array()), is_new = was !== version;
  let begins_anew = is_new && !has_sources;
  if (is_new) {
    kept.clear('/out/cache/');
    kept.clear('/own/cache/');
    kept.write([['/version', encode(version)]]);
  }
  // Edits of the sources that the browser kept.
  const edits = new Map(changes);
  // What somebody began in this browser. Such a world is built here, and lies in a store apart from those of the page.
  // `/settings/own` has a file for each, since a later release can bring a sample of its name.
  const own_root = folder => `/out/own/${folder}/run/`;
  const add_own = folder => {
    worlds.set(folder, { folder, store: folder, own: true });
    kept.write([['/settings/own/' + folder, encode('own')]]);
  };
  const drop_own = folder => {
    worlds.delete(folder);
    kept.write([['/settings/own/' + folder, null]]);
  };
  const folders = new Set([...worlds.values()].map(one => one.folder));
  const begun = personal.map(([path]) => path), has_edits = name => [...edits.keys()].some(path => path.startsWith(`/worlds/${name}/`));
  // A page that only plays has none of them, and leaves their sources out.
  if (!studio) for (const path of begun) for (const one of edits.keys()) if (one.startsWith(`/worlds/${path.split('/').pop()}/`)) edits.delete(one);
  for (const path of studio ? begun : []) {
    const was = path.split('/').pop(), is_free = name => !folders.has(name) && !worlds.has(name) && !begun.includes('/settings/own/' + name) && !has_edits(name);
    if (!folders.has(was) && !worlds.has(was)) { add_own(was); continue; }
    let count = 2;
    while (!is_free(`${was}_${count}`)) count++;
    const now = `${was}_${count}`, moved = [];
    const move = (front, to, all) => { for (const [one, bytes] of all) if (one.startsWith(front)) moved.push([one, null], [to + one.slice(front.length), bytes]); };
    move(`/worlds/${was}/`, `/worlds/${now}/`, edits);
    move(own_root(was), own_root(now), await kept.read(own_root(was)));
    for (const [one, bytes] of moved) if (one.startsWith('/worlds/')) { if (bytes) edits.set(one, bytes); else edits.delete(one); }
    kept.write([...moved, [path, null]]);
    add_own(now);
    say(report, `Renamed your world to ${now} because a built-in world now uses the name ${was}.\n`);
  }
  let session, tries = 0, turn = 0, world, folder, picture_fault = '';

  const open_card = async () => {
    try { card = await Card.open(canvas, say); } catch (error) {
      card = undefined;
      picture_fault = error.message;
      finish_loading(picture_fault);
      say(wrong, `${error.message}. Games will run without graphics.\n`);
      return;
    }
    // Another program can make the card reset. The world has saved by then, and goes on from there.
    card.gone = async () => {
      say(report, 'Lost the graphics device. Restarting the world from its last save.\n');
      await player?.stop();
      await open_card();
      if (world) await play(world);
    };
  };

  // Has `puckc run` build the world, and give it to the one that plays or start it. It takes every edit from then on.
  let tools;
  const cache = async build => build ? [] : kept.read('/out/cache/');
  const author = async (...more) => {
    // An edit before the compiler is there has another one begin, over all edits.
    // While opening, play() will pick up the latest edits once the store arrives.
    if (!player || player.stopped) return;
    const mine = turn, one = ++tries, own = player, { files } = await author_parts();
    const build = tools?.active;
    if (mine !== turn || one !== tries) return;
    const cached = await cache(build);
    if (mine !== turn || one !== tries) return;
    const all = [...files.list(), ...edits, ...own.files.list(), ...cached];
    // Undo can leave an exact copy of a bundled file in storage. Only a fresh
    // launch confirms that the installed game has caught up with those sources.
    const restored = build || own.program || worlds.get(world).own ? [] : [...edits].filter(([path, bytes]) => {
      if (!path.startsWith('/worlds/' + folder + '/')) return false;
      const original = files.get(path);
      return original && sameSource(bytes, original);
    });
    // The worlds of a store that plays here take edits of what plays.
    if (own.program && !own.over) more.push('--joins');
    const how = [...(is_networked() ? ['--network'] : []), ...(card ? [] : ['--headless'])];
    const out = worlds.get(world).own ? ['/out/own/' + folder, '--cache-at', '/out/cache'] : ['/out'];
    const words = ['run', '/worlds/' + folder, '--out', ...out, ...more, ...how];
    // The compiler writes hints and errors to the same stream. In the player only
    // surface the diagnostic tail if the build exits or goes idle without a game.
    let diagnostics = '', reported = false;
    const failed = () => {
      if (reported || own.program || mine !== turn || one !== tries) return;
      reported = true;
      finish_loading('Build failed. See Problems for details.');
      if (only) say(wrong, diagnostics.trim() || 'The game could not be built.');
    };
    const made = await puckc(words, all, own, changed => {
      if (mine !== turn || one !== tries) return;
      const of_store = changed.filter(([path]) => path.startsWith(own.root));
      own.files.take(of_store);
      if (!build) kept.write(changed.filter(([path]) => path.startsWith('/out/cache/')));
      kept.write(of_store.filter(([path]) => !path.endsWith('/running')));
      // The world of an author can begin to take data, or has its store only now.
      if (of_store.some(([path, bytes]) => /\/run\/[^/]+\/data$/.test(path) && bytes?.length)) page.tell('data', true);
    }, () => {
      if (mine !== turn || one !== tries) return;
      if (!build) {
        const cleared = [['/settings/rebuild/' + world, null]];
        if (own.program && !own.over) for (const [path, bytes] of restored) {
          if (edits.get(path) !== bytes) continue;
          edits.delete(path);
          cleared.push([path, null]);
        }
        kept.write(cleared);
        if (cleared.length > 1) note('edited', has_edits(folder));
      }
      note('rested');
      if (!own.program) own.onBuild?.(false);
      failed();
    }, build, (kind, text) => {
      if (mine !== turn || one !== tries) return;
      if (!only) say(kind, text);
      else if (kind === wrong) diagnostics = (diagnostics + text).slice(-4096);
    });
    if (mine !== turn || one !== tries) { made.worker.terminate(); return; }
    session = made;
    const forward = all => { if (session === made) made.worker.postMessage({ files: all }); };
    own.files.listeners.push(forward);
    const detach = () => { own.files.listeners = own.files.listeners.filter(listener => listener !== forward); };
    made.stop = () => { detach(); made.worker.terminate(); };
    made.done.then(code => {
      detach();
      if (session !== made || mine !== turn || one !== tries) return;
      session = undefined;
      if (code) failed();
      if (!own.program) own.onBuild?.(false);
      note('built', code);
    });
  };

  // Only opening or restarting a world uses the workshop preference. A rebuild or a
  // replacement after device loss keeps the author's current choice of pause or play.
  let pause_on_load = false;
  let data_inputs = new Map();
  const open_world = (next, fresh = false, anew = false) => {
    is_held = pause_on_load;
    note('held', is_held);
    return play(next, fresh, false, anew);
  };

  // What the user applied for a world, until one that plays has it. Another start can come in between and take over.
  let applied;
  // With [anew] the compiler builds the world though no source is edited.
  const play = async (next, fresh = false, asks_data = false, anew = false, onBuild) => {
    // Ask before stopping the player. Cancel must leave the current run and its compiler session alone.
    let chosen;
    if (asks_data) {
      const previous = turn;
      chosen = await ask_data(next, data_inputs, new Map(), true);
      if (!chosen || (previous !== turn && world !== next)) return;
      applied = { next, chosen };
    }
    const mine = ++turn;
    show_loading('Loading game…');
    if (!onBuild) tools?.clearBuild?.();
    // One that was asked for before, and did not come to its end, counts too.
    const rebuilds = '/settings/rebuild/' + next;
    if (tools?.active) anew = true;
    if (anew) kept.write([[rebuilds, encode('yes')]]); else anew = (await kept.read(rebuilds)).length > 0;
    session?.stop();
    session = undefined;
    await player?.stop();
    if (mine !== turn) return;
    world = next;
    folder = worlds.get(world).folder;
    const { store: name, own: is_own } = worlds.get(world), front = is_own ? own_root(folder) : `/out/run/${name}/`;
    const [bundle, was_there] = await Promise.all([is_own ? null : load_bundle(`play/${folder}`), kept.read(front), graphics]);
    if (mine !== turn) return;
    if (!card) show_loading(picture_fault);
    const files = is_own ? new Files() : unpack(bundle);
    // The compiler names the store of a world that was built here after what is in it.
    const last_store = is_own ? decode((await kept.read(store_path(front.slice(0, -1))))[0]?.[1] ?? new Uint8Array()) + '/' : '';
    const has_last = last_store !== '/' && was_there.some(([path]) => path.startsWith(last_store));
    const root = !is_own ? front : has_last ? last_store : was_there.find(([path]) => path.endsWith('/install-a'))?.[0].slice(0, -9) ?? front;
    // A save goes over to another build of its world by the sources alone, and a page without them begins anew.
    if (begins_anew) fresh = true;
    begins_anew = false;
    let saved = fresh ? [] : was_there;
    if (fresh) kept.clear(front);
    const replay = asks.get('replay'), took = pairs_of(was_there.find(([path]) => path === root + 'link')?.[1]);
    const has_save = saved.some(([path]) => path.startsWith(root + 'saves/'));
    let seed = replay || !has_sources ? null : asks.get('seed');
    if (seed && !is_seed(seed)) {
      say(wrong, `Ignored invalid seed \`${seed}\`. A seed must contain 1 to 32 hexadecimal digits.\n`);
      seed = null;
    }
    if (seed && has_save) {
      const text = `This link restarts ${name} with seed ${seed}. Starting over deletes your saved progress. Continue with your save or begin again?`;
      if (took.get('seed') === seed_of(seed) || !await taken_by(text, 'Begin again', 'Go on', 'seed')) seed = null;
      if (mine !== turn) return;
    }
    if (is_networked() && !took.has('network')) {
      const text = `This link requests network access. Allow ${name} to send and receive datagrams over the network?`;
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
    if (mine !== turn) return;
    data_inputs = new Map(names.map(key => [key, describe_input(has.get(key) && files.get(root + 'objects/' + has.get(key)))]));
    const is_asked = offered.size > 0 || (names.length && names.every(one => !has.get(one)));
    if (applied?.next === next) chosen = applied.chosen;
    if (!chosen && is_asked) chosen = await ask_data(next, data_inputs, offered, false);
    if (mine !== turn) return;
    if (chosen) for (const [one, bytes] of chosen) await give(files, root, one, bytes);
    if (mine !== turn) return;
    if (applied?.chosen === chosen) applied = undefined;
    if (chosen) for (const [key, bytes] of chosen) data_inputs.set(key, describe_input(bytes));
    page.tell('data', names.length > 0);
    const own = player = new Player(name, files, true, front.slice(0, -1));
    // Dispatching the worker isn't a successful build. Wait for it to request a game
    // or go idle without one. Later edits use the same worker and get no manual result.
    if (onBuild) own.onBuild = success => {
      own.onBuild = undefined;
      if (mine === turn) onBuild(success);
    };
    // A save of an older release goes over to this one by way of its sources, and so does one that an author changed.
    // A replay plays apart from the world that the browser keeps, and leaves that as it is.
    if (seed || (!replay && has_sources && (is_own || anew || (saved.length && is_new) || has_edits(folder)))) {
      if (card) show_loading('Building game…');
      if (seed) await author('--seed', seed);
      else await author();
    } else {
      const how = replay ? ['--replay', `${root}replays/${replay}.replay`]
        : ['--follow', ...(is_networked() ? ['--network'] : [])];
      const words = ['run', `/out/run/${name}`, ...how];
      // A world that ends by itself can be played again.
      player.start(words).then(async () => {
        if (mine !== turn || own.stopped || session) return;
        await ask(`${name} has ended.`, [], 'Play again');
        if (mine === turn) open_world(next).catch(say_error);
      });
    }
    let last = 0, before = performance.now();
    const count = () => {
      if (mine !== turn) return;
      const now = performance.now(), frames = card?.frames ?? 0;
      page.tell('frames', `${name}: ${((frames - last) * 1000 / (now - before)).toFixed(0)} frames a second`);
      last = frames;
      before = now;
      setTimeout(count, 1000);
    };
    if (!only) count();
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
  addEventListener('pagehide', event => {
    leave();
    // Back/forward cache entries have to resume with their workers and device intact.
    if (event.persisted) return;
    turn++;
    session?.stop();
    player?.program?.stop(true);
    card?.device.destroy();
  });

  // The page begins with the world that stands first, unless the link names one.
  // A workshop goes on with the world that it had last.
  const wanted = asks.get('play') || asks.get('world'), is_known = !wanted || worlds.has(wanted);
  const last = studio && decode(recent[0]?.[1] ?? new Uint8Array());
  const first = wanted && is_known ? wanted : worlds.has(last) ? last : [...worlds.keys()][0];
  if (!is_known) {
    if (!studio) finish_loading();
    say(wrong, `This page has no world ${JSON.stringify(wanted)}.${studio ? '' : ` Available worlds: ${[...worlds.keys()].join(', ')}.`}\n`);
    if (!studio) return;
  }
  // A graphics driver can take much longer to open than the source files.
  // Only the player needs it. Never hold up the editor or its input handlers.
  const graphics = open_card();
  if (!only) await open_editor();
  await open_world(first);

  // ---- What an author sees

  async function open_editor() {
    const first_world = worlds.get(first);
    const [paths, preferences, initial] = await Promise.all([
      source_paths(), kept.read('/settings/editor'),
      first_world.own ? null : source_bytes(first_world.folder), import('./editor.js'),
    ]);
    const files = initial ? unpack(initial) : new Files(), made_there = new Files();
    let picked = first, file;
    // Files.put replaces its byte array. Keep references to the bundled sources and
    // the opening versions of personal worlds without copying their contents.
    const originals = new Map();
    if (studio) for (const path of files.all.keys()) originals.set(path, files.get(path));
    for (const [path, bytes] of edits) {
      if (studio && !folders.has(path.split('/')[2])) originals.set(path, bytes);
      files.put(path, bytes);
    }
    const tell_worlds = () => {
      page.tell('worlds', [...worlds.keys()].filter(name => !studio || !worlds.get(name).own).join('\n'));
      note('own', [...worlds.keys()].filter(name => worlds.get(name).own).join('\n'));
    };
    tell_worlds();
    note('folders', [...folders].join('\n'));
    // The editor comes with what an author needs, and not for a page that only plays.
    const editor = document.createElement('puck-editor');
    // The page is by night only, and so is the editor in it.
    editor.style.cssText = `display:block;height:100%;color-scheme:${getComputedStyle(document.body).colorScheme || 'dark'}`;
    document.getElementById('editor').append(editor);
    // Close a floating tool before the press reaches its destination. Leave that press
    // and the resulting focus alone so a single click can place the caret or switch files.
    document.addEventListener('pointerdown', event => {
      const panel = editor.shadowRoot.querySelector('.workspace > :is(.palette,.tools,.rename-panel)');
      if (!panel || event.composedPath().includes(panel)) return;
      if (panel.matches('.tools') && event.composedPath().some(node => node.matches?.('.foot .status-action[title="Go to a line"]'))) return;
      editor.tell('picker', 'dismiss');
    }, true);
    // A match can be under Find, especially when its controls wrap. Scroll the code
    // first. At the start of the file the remaining space has to come from the pane.
    const uncoverMatch = () => {
      const root = editor.shadowRoot, bar = root.querySelector('.tools');
      const panes = root.querySelector('.panes'), code = panes?.querySelector('.scroller');
      if (!bar || !code) {
        if (panes) panes.style.marginTop = '';
        return;
      }
      const match = code.querySelector('.current');
      if (!match) return;
      const hidden = bar.getBoundingClientRect().bottom - match.getBoundingClientRect().top + 4;
      if (hidden <= 0) return;
      const room = hidden - code.scrollTop;
      code.scrollTop -= hidden;
      if (room > 0) panes.style.marginTop = Math.ceil(room + panes.offsetTop) + 'px';
    };
    const finderSize = new ResizeObserver(entries => {
      for (const { target } of entries) if (!target.isConnected || !target.matches('.tools')) finderSize.unobserve(target);
      uncoverMatch();
    });
    editor.shadowRoot.addEventListener('focusin', event => {
      const bar = event.target.closest('.tools');
      if (bar) finderSize.observe(bar);
      if (event.target.matches('.rename-panel input[autofocus]')) event.target.select();
    });
    for (const name of ['input', 'keydown', 'click']) editor.shadowRoot.addEventListener(name, event => {
      if (event.target.closest('.tools')) requestAnimationFrame(uncoverMatch);
    });
    const on = (name, does) => editor.addEventListener(name, event => { event.stopPropagation(); does(event.detail); });

    // The files that the editor has, each with the bytes that it knows. It works with line feeds alone, so a file that has
    // other line breaks gets them back.
    const open = new Map();
    const editable = path => path.startsWith('/worlds/') || !!tools?.sources.has(path);
    // Merge a folder only once. A late fetch must never replace an edit, even
    // when another world shares this folder or the user switched while waiting.
    const loaded = new Set(initial ? [first_world.folder] : []);
    const prepare = async folder => {
      if (!split_sources || !folders.has(folder) || loaded.has(folder)) return;
      const bytes = await source_bytes(folder);
      if (loaded.has(folder)) return;
      const changed = [];
      for (const [path, original] of unpack(bytes).list()) {
        originals.set(path, original);
        if (edits.has(path)) changed.push([path, edits.get(path)]);
        else if (!gone.has(path)) files.put(path, original);
      }
      loaded.add(folder);
      if (changed.length) tools?.changed(changed);
    };
    const bytes_of = async path => {
      if (path.startsWith('/worlds/')) await prepare(path.split('/')[2]);
      return tools?.sources.get(path) ?? files.get(path) ?? (await author_parts()).files.get(path);
    };
    const give_editor = (how, path, bytes) => {
      open.set(path, { has_returns: bytes.includes(13) });
      editor.tell(how, path, decode(bytes), !editable(path));
    };
    // Files that the author took away. The editor can still have their text.
    const gone = new Set();
    const own_sources = () => {
      const front = `/worlds/${worlds.get(picked).folder}/`;
      return [...files.all.keys()].filter(path => path.startsWith(front) && path.endsWith('.puck')).sort();
    };
    // The editor can go to a file of the library, which the choice then has beside those of the world.
    const list = () => {
      page.tell('files', [...new Set([...own_sources(), file])].filter(path => path && !tools?.sources.has(path)).join('\n'));
      page.tell('file', file);
      tools?.selected(file);
    };
    const show = preferred => {
      const declares = new RegExp(`^(export )?world ${picked}\\b`, 'm'), own = own_sources();
      file = own.find(path => preferred && path.endsWith('/' + preferred))
        ?? own.find(path => declares.test(decode(files.get(path)))) ?? own[0] ?? '';
      list();
      if (file) give_editor('show', file, files.get(file));
    };
    const show_source = path => {
      file = path;
      list();
      give_editor('show', path, files.get(path));
    };

    // An edit goes on to the world that plays, a moment after the last key.
    let waiting;
    const soon = work => { clearTimeout(waiting); waiting = setTimeout(work); };
    const keep = all => {
      note('kept', kept.mine ? 'saving' : 'lost');
      kept.write(all, () => note('kept', 'saved'), () => note('kept', 'lost'));
    };
    // Whether the world has sources that are not those of the page.
    const tell_edited = () => note('edited', has_edits(worlds.get(picked).folder));
    const edit = (path, bytes) => {
      if (tools?.sources.has(path)) {
        tools.edit(path, bytes);
        server?.postMessage({ files: [[path, bytes]] });
        return;
      }
      files.put(path, bytes);
      edits.set(path, bytes);
      tools?.changed?.([[path, bytes]]);
      keep([[path, bytes]]);
      note('builds');
      tell_edited();
      server?.postMessage({ files: [[path, bytes]] });
      if (session) session.worker.postMessage({ files: [[path, bytes]] }); else soon(() => author().catch(say_error));
    };
    // The same for what somebody else wrote, which the editor has to hear of.
    const edit_outside = (path, bytes) => {
      edit(path, bytes);
      if (open.has(path)) give_editor('file', path, bytes); else editor.tell('changed', path);
    };

    // The language server is `puckc` too, in a worker that starts on focus or the first hover.
    let server, program, known = paths;
    let settings = decode(preferences[0]?.[1] ?? new Uint8Array());
    const tell_files = () => {
      const paths = [...files.all.keys(), ...known].filter(path => path.endsWith('.puck') && !gone.has(path));
      editor.tell('files', [...new Set([...paths, ...(tools?.sources.keys() ?? [])])].sort().join('\n'));
    };
    const serve = async () => {
      server?.terminate();
      const mine = server = new Worker(new URL('system.js', import.meta.url), { type: 'module' });
      const over = why => {
        if (server !== mine) return;
        mine.terminate();
        server = undefined;
        editor.tell('down', why);
      };
      mine.onmessage = ({ data }) => {
        if (server !== mine) return;
        if (data.kind === report) editor.tell('server', data.text);
        else if (data.text !== undefined) say(data.kind, data.text);
        else if (data.is_deep) over('The code is nested too deep for the language server in a browser');
        else if ('code' in data) over(data.code ? `The language server ended with ${data.code}` : '');
      };
      mine.onerror = event => over(event.message);
      const { module, files: all } = await author_parts(), names = [...all.list(), ...edits, ...(tools?.sources ?? [])];
      if (server !== mine) return;
      const args = ['puckc', 'language', '--out', '/out/editor'];
      mine.postMessage({ command: { module, args, files: names, hears: true } });
      // The compiler's entry point and modules live in different folders. Supply the program for
      // initialization alone so that it never becomes part of the author's saved editor settings.
      if (program) editor.tell('settings', settings + '\nprogram /src/std\nprogram ' + program + '\n');
      editor.tell('up');
      if (program) editor.tell('settings', settings);
      known = [...all.all.keys()];
      tell_files();
    };
    const start_server = () => serve().catch(error => { say_error(error); editor.tell('down', 'The language server did not start'); });
    on('starts', start_server);
    on('server', ({ text }) => server?.postMessage({ input: text }));
    on('edited', ({ file, text }) => gone.has(file) || edit(file, encode(open.get(file)?.has_returns ? text.replaceAll('\n', '\r\n') : text)));
    on('wants', ({ file }) => bytes_of(file).then(bytes => {
      if (bytes) give_editor('file', file, bytes); else editor.tell('missing', file);
    }).catch(say_error));
    // Looks in all files, those of the worlds first. Each piece of them is small enough that the page goes on meanwhile.
    let gathering = 0;
    on('gathers', async () => {
      const mine = ++gathering, { files: all } = await author_parts(), piece = 1 << 18;
      const puck = [...files.all.keys(), ...all.all.keys()].filter(path => path.endsWith('.puck'));
      const paths = [...new Set([...puck, ...(tools?.sources.keys() ?? [])])].sort();
      for (const is_own of [true, false]) {
        let names = [], texts = [], size = 0;
        const give = async () => {
          if (names.length) editor.tell('texts', names.join('\n'), texts.join('\0'), !is_own);
          names = [], texts = [], size = 0;
          await new Promise(done => setTimeout(done));
        };
        for (const path of paths.filter(path => editable(path) === is_own)) {
          const bytes = tools?.sources.get(path) ?? files.get(path) ?? all.get(path);
          if (size && size + bytes.length > piece) await give();
          if (mine !== gathering) return;
          names.push(path), texts.push(decode(bytes)), size += bytes.length;
        }
        await give();
        if (mine !== gathering) return;
      }
      editor.tell('gathered');
    });
    on('shows', shown => { file = shown.file; list(); });
    on('diagnostics', shown => {
      if (shown.file !== file) return;
      const root = '/worlds/' + worlds.get(picked).folder + '/';
      note('diagnostics', file.startsWith(root) ? shown.text : '');
    });
    const save_settings = text => { settings = text; kept.write([['/settings/editor', encode(text)]]); };
    const has_map = () => !/^map no$/m.test(settings);
    on('sets', ({ text }) => save_settings(text));
    editor.tell('settings', settings);
    tell_files();

    // A command of `puckc`. What it changes in the sources counts as an edit, and what it writes under /out stays for
    // the next one. A run plays without a picture.
    const command = async line => {
      const mine = turn;
      // What somebody types while it runs is newer than what it writes.
      const stamp_of = path => files.all.get(path)?.stamp, before = new Map([...files.all.keys()].map(path => [path, stamp_of(path)]));
      say(own_word, `puckc ${line}\n`);
      const words = (line.match(/"[^"]*"|\S+/g) ?? []).map(word => word.replace(/^"|"$/g, ''));
      // The one word that is no command of `puckc`: it shows a file that one wrote.
      if (words[0] === 'show') {
        const bytes = made_there.get(words[1] ?? '');
        say(bytes ? report : wrong, bytes ? decode(bytes) : 'there is no such file\n');
        return;
      }
      const tree = words[0] === 'page' ? await tree_parts() : new Files();
      if (!tree) {
        say(wrong, 'The `page` command needs the compiler source files. Rebuild this page with `puckc page --compiler-sources`.\n');
        return;
      }
      if (words[0] === 'page' && decode(tree.get('/web/tree-of') ?? new Uint8Array()) !== version) {
        say(wrong, 'The server has source files for another build of this page. Reload the page.\n');
        return;
      }
      const all = await author_parts(), own = new Player('', new Files(), false);
      own.files.take(made_there.list());
      const given = [...all.files.list(), ...tree.list(), ...(tools?.sources ?? []), ...edits, ...made_there.list()];
      const made = await puckc(words, given, own, changed => {
        own.files.take(changed.filter(([path]) => path.startsWith('/out/')));
        for (const [path, bytes] of changed) {
          const is_source = path.startsWith('/worlds/') && bytes;
          if (!is_source || decode(bytes) === decode(files.get(path) ?? new Uint8Array())) continue;
          if (stamp_of(path) === before.get(path)) {
            edit_outside(path, bytes);
            before.set(path, stamp_of(path));
          } else say(own_word, `Kept newer edits to ${path}.\n`);
        }
      }, undefined, tools?.active, (kind, text) => {
        if (mine === turn) say(kind, text);
      });
      own.files.listeners.push(changed => made.worker.postMessage({ files: changed }));
      const code = await made.done;
      made_there.take(own.files.list());
      if (code !== 0) say(own_word, `ended with ${code}\n`);
    };

    // The address leads to the world that shows, so that a reload and a link do too.
    const marks = name => {
      if (!studio) return;
      kept.write([['/settings/world', encode(name)]]);
      for (const one of ['new', 'worlds']) asks.delete(one);
      asks.set('world', name);
      history.replaceState(null, '', `?${asks}`);
    };
    let switching = 0;
    const go = (name, anew = false, preferred) => {
      const request = ++switching, folder = worlds.get(name).folder;
      if (split_sources && folders.has(folder) && !loaded.has(folder)) {
        prepare(folder).then(() => {
          if (request === switching) go(name, anew, preferred);
        }).catch(error => {
          if (request !== switching) return;
          page.tell('world', picked);
          say_error(error);
          note('notice', 'Could not open ' + name + '. Try again.', false, false);
        });
        return;
      }
      picked = name;
      marks(name);
      page.tell('world', name);
      tools?.world();
      tell_edited();
      show(preferred);
      open_world(name, false, anew).catch(say_error);
    };
    hear('plays', ({ text }) => go(text));
    const open_file = async path => {
      file = path;
      const bytes = await bytes_of(path);
      if (file !== path) return;
      if (!bytes) throw new Error('Missing source ' + path);
      give_editor('show', path, bytes);
      tools?.selected(path);
    };
    hear('shows', shown => open_file(shown.file).catch(say_error));
    hear('fresh', () => open_world(picked, true).catch(say_error));
    hear('data', () => play(picked, false, true).catch(say_error));
    hear('fix', () => command(`check --fix /worlds/${worlds.get(picked).folder}`).catch(say_error));
    hear('command', ({ text }) => command(text.replace(/^puckc /, '')).catch(say_error));
    marks(picked);
    page.tell('world', picked);
    tell_edited();
    note('kept', kept.mine ? 'saved' : 'lost');

    // Takes files of the author away, or brings new ones, for the editor, the language server and the browser alike.
    // Without a compiler at work it begins one, unless the world [begins] anyway.
    const change = (all, begins = false, bundled = false) => {
      note('builds');
      for (const [path, bytes] of all) {
        if (bytes) { gone.delete(path); files.put(path, bytes); edits.set(path, bytes); } else { gone.add(path); files.all.delete(path); edits.delete(path); open.delete(path); }
      }
      if (bundled) for (const [path] of all) edits.delete(path);
      tools?.changed?.(all);
      keep(bundled ? all.map(([path]) => [path, null]) : all);
      server?.postMessage({ files: all });
      if (session) session.worker.postMessage({ files: all });
      else if (!begins) soon(() => author().catch(say_error));
      for (const [path, bytes] of all) {
        if (!bytes) continue;
        if (open.has(path)) give_editor('file', path, bytes); else editor.tell('changed', path);
      }
      tell_files();
    };
    // Puts the sources of the page back, which the browser then need not keep.
    const restore = all => change(all, true, true);
    const stop = async () => {
      turn++;
      tools?.clearBuild?.();
      session?.stop();
      session = undefined;
      await player?.stop();
    };
    tools = await studio?.({
      author_parts, tree_parts, version, keep, run_command, bytes_of,
      // Keep the minimap in the editor's own preferences. Its command and the switch share one value.
      has_map,
      defaults: ({ pauseOnLoad, expandHovers, browserMenu, minimap }) => {
        pause_on_load = pauseOnLoad;
        if (minimap !== has_map()) {
          save_settings('map ' + (minimap ? 'yes' : 'no') + '\n' + settings.replace(/^map .*\n?/gm, ''));
        }
        editor.tell('settings', settings + '\nhover ' + (expandHovers ? 'expanded' : 'compact') +
          '\nmenu ' + (browserMenu ? 'no' : 'yes') + '\n');
      },
      compile,
      rebuild: onBuild => {
        if (asks.get('replay')) throw new Error('Open the world without a replay to rebuild it.');
        note('builds');
        return play(picked, false, false, true, onBuild);
      },
      refresh: (sources, names, inputs) => {
        if (names) known = [...names];
        tell_files();
        if (inputs && program !== inputs.join(' ')) {
          program = inputs.join(' ');
          if (server) start_server();
        } else server?.postMessage({ files: [...sources] });
        for (const path of open.keys()) if (sources.has(path)) give_editor('file', path, sources.get(path));
      },
      page, hear, say, say_error, load, worlds, kept, editor, change, command, go, stop, restore, tell_worlds, own_root, add_own, drop_own, own_word,
      prepare, originals, edits, editable,
      open_file: path => { page.tell('file', path); return open_file(path); },
      // The file that shows, and everything kept that an author did here.
      shown: () => file,
      all_kept: () => new Promise((done, fail) => (kept.mine ? kept.write([], done, fail, 'strict') : done())),
      list: () => files.list(),
      picked: () => picked,
      is_edited: path => edits.has(path),
      sources: own_sources,
      show: show_source,
      revert_world_file(path, original) {
        const others = own_sources().filter(other => other !== path);
        if (!original && !others.length) return false;
        change([[path, original ?? null]], false, !worlds.get(picked).own);
        if (!original && file === path) show_source(others[0]); else list();
        if (!original) editor.tell('gone', path);
        tell_edited();
        return true;
      },
      removed: (path, replacement) => {
        // A context action on another row must leave the current selection and scroll position alone.
        if (file === path) show_source(replacement);
        else list();
        editor.tell('gone', path);
      },
      hold: is => { is_held = is; player?.program?.hold(is); },
      held: () => is_held,
      step: () => player?.program?.step(display_step),
      speed: rate => { player?.program?.speed(rate); previewRate = rate; },
      picture_fault: graphics.then(() => picture_fault),
      canvas,
      is_played: () => document.activeElement === canvas || document.activeElement === writer,
      focus,
    });
    show();
    await tools?.goes_on?.();
  }
}

start().catch(say_error);
