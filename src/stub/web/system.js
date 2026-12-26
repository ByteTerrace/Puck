// What a page or a worker of the web gives a program of the engine in place of a system, and nothing more: files in
// memory, a clock, threads that take turns, and code that is placed beside the program. `spec/web.md` says what each
// function means. Addresses are BigInts, as all numbers of 64 bits are between WebAssembly and JavaScript.

const unit = 65536;
const never = 0xffffffffffffffffn;
// The bytes of a `Mails.Box`.
const box_bytes = 2056;

// ---- Files

// The files of a program, by their paths. Whoever listens hears once in a turn which ones have changed.
export class Files {
  constructor() {
    this.all = new Map();
    this.folders = new Set(['/']);
    this.open = [null];
    this.changed = new Set();
    this.listeners = [];
    this.hurries = false;
  }

  whole(path) {
    const parts = [];
    for (const part of path.split('/')) {
      if (part === '..') parts.pop();
      else if (part && part !== '.') parts.push(part);
    }
    return '/' + parts.join('/');
  }

  folders_to(path) {
    for (let at = path.indexOf('/', 1); at > 0; at = path.indexOf('/', at + 1)) this.folders.add(path.slice(0, at));
  }

  put(path, bytes) {
    path = this.whole(path);
    this.folders_to(path);
    this.all.set(path, { bytes, count: bytes.length });
  }

  get(path) {
    const file = this.all.get(this.whole(path));
    return file && file.bytes.subarray(0, file.count);
  }

  // All files as pairs of a path and a copy of the bytes.
  list() { return [...this.all].map(([path, file]) => [path, file.bytes.slice(0, file.count)]); }

  names(path, folders) {
    const whole = this.whole(path), front = whole === '/' ? '/' : whole + '/';
    const is_right_in = one => one.length > front.length && one.startsWith(front) && !one.includes('/', front.length);
    return [...folders ? this.folders : this.all.keys()].filter(is_right_in).map(one => one.slice(front.length)).sort();
  }

  // Notes that [path] has changed, for all of [listeners]: each gets a list of paths with their bytes, or null for one
  // that is gone.
  note(path) {
    if (!this.listeners.length) return;
    if (!this.changed.size) {
      queueMicrotask(() => { if (this.hurries) this.tell(); else setTimeout(() => this.tell()); });
    }
    this.changed.add(path);
  }

  tell() {
    const all = [...this.changed].map(path => [path, this.get(path)?.slice() ?? null]);
    this.changed.clear();
    if (all.length) for (const one of this.listeners) one(all);
  }

  // Takes what another one told, which it does not tell on.
  take(all) {
    for (const [path, bytes] of all) if (bytes) this.put(path, bytes); else this.all.delete(path);
  }

  // Opens a file as `file_open` of the contract says, and returns its number.
  open_at(path, how) {
    let file = this.all.get(path);
    if (how === 0 ? !file : how === 1 && file) return 0;
    if (!file) {
      this.folders_to(path);
      file = { bytes: new Uint8Array(256), count: 0 };
      this.all.set(path, file);
      this.note(path);
    }
    this.open.push({ file, path, at: how === 2 ? file.count : 0 });
    return this.open.length - 1;
  }

  // Nobody else has these files, so the locks are those between the handles of one program.
  lock_at(path, shares) {
    if (this.open.some(one => one?.path === path && one.locks && !(shares && one.locks === 'shared'))) return 0;
    const file = this.open_at(path, 3);
    this.open[file].locks = shares ? 'shared' : 'alone';
    return file;
  }

  close(file) {
    this.open[file] = null;
    while (this.open.length > 1 && !this.open.at(-1)) this.open.pop();
  }

  move(from, to) {
    const file = this.all.get(from);
    if (!file) return 0;
    this.all.delete(from);
    this.folders_to(to);
    this.all.set(to, file);
    // Whoever has it open writes to the new place.
    for (const one of this.open) if (one?.file === file) one.path = to;
    this.note(from);
    this.note(to);
    return 1;
  }
}

// A bundle is one file for many: for each a line with its path and its bytes, and then these.
export function unpack(all, files = new Files()) {
  const text = new TextDecoder();
  for (let at = 0; at < all.length;) {
    const end = all.indexOf(10, at), line = text.decode(all.subarray(at, end)), space = line.lastIndexOf(' ');
    const count = Number(line.slice(space + 1));
    files.put(line.slice(0, space), all.slice(end + 1, end + 1 + count));
    at = end + 1 + count;
  }
  return files;
}

// ---- Modules

// The numbers with which the first section of a module begins (`spec/web.md` §4).
const head_at = view => ({
  bytes: view.getUint32(0, true), places: view.getUint32(4, true), stack: view.getUint32(8, true),
  flags: view.getUint32(16, true),
});
function head_of(bytes) {
  // Behind the number of the section its length, and then the name with its own.
  let at = 9;
  while (bytes[at] >= 128) at++;
  return head_at(new DataView(bytes.buffer, bytes.byteOffset + at + 6));
}

// A copy of the module [bytes], for a memory that threads share or not.
function bytes_for(bytes, shared) {
  const own = bytes.slice();
  if (shared) own[head_of(own).flags] |= 2;
  return own;
}

// What a fault of a program and the end of a protected call are as exceptions.
class Fault { constructor(at) { this.at = at; } }
class Left { constructor(call) { this.call = call; } }

// The number in `Faults.Cause` of what a browser says of a trap. The words are those of each browser, so what none of
// these fits is an instruction.
export const cause_of = said => (/divi|remainder|integer overflow/i.test(said) ? 3
  : /bounds|unaligned|stack|recursion/i.test(said) ? 2 : 4);

// Whether the browser has the instructions for wide arithmetic: a module with a function that has an `i64.add128`.
const is_wide = WebAssembly.validate(Uint8Array.of(
  0, 97, 115, 109, 1, 0, 0, 0, 1, 10, 1, 96, 4, 126, 126, 126, 126, 2, 126, 126, 3, 2, 1, 0,
  10, 14, 1, 12, 0, 32, 0, 32, 1, 32, 2, 32, 3, 252, 19, 11));

// Threads that help one that ticks, at most (`Team`).
const most_helpers = 7;

// Whether threads of this page can share memory, which its server decides by two headers.
export const isolated = globalThis.crossOriginIsolated === true && typeof SharedArrayBuffer === 'function';

// ---- Sound

// The loudspeaker takes pairs of floats as it plays them, and says how many it has played. The microphone gives pieces of
// 10 ms. A worklet is another world with functions of its own, so it lies here as text.
const worklet = `registerProcessor('puck', class extends AudioWorkletProcessor {
  constructor() {
    super();
    Object.assign(this, { out: [], at: 0, mic: new Float32Array(480), count: 0, played: 0 });
    this.port.onmessage = ({ data }) => this.out.push(data);
  }
  process([from], [to]) {
    const heard = from[0];
    if (heard) for (const one of heard) {
      this.mic[this.count++] = one;
      if (this.count === 480) { this.port.postMessage({ heard: this.mic }); this.mic = new Float32Array(480); this.count = 0; }
    }
    for (let i = 0; i < to[0].length && this.out.length; i++) {
      const one = this.out[0];
      for (let c = 0; c < to.length; c++) to[c][i] = one[2 * this.at + (c & 1)];
      this.played++;
      if (2 * ++this.at >= one.length) { this.out.shift(); this.at = 0; }
    }
    if (this.played >= 384 || this.played && !this.out.length) { this.port.postMessage({ played: this.played }); this.played = 0; }
    return true;
  }
})`;
// So long a program counts as one that mixes after it was here last, in milliseconds, and so many pieces of a world wait.
const mix_patience = 1000, gifts_most = 64;

// The loudspeaker and the microphone of a page for one program (`SoundWays`), at 48,000 samples in a second.
export class Sound {
  constructor() {
    this.names = { mic: [], speaker: [] };
    this.came = [];
    this.gifts = [];
    this.wanted = {};
    this.put = this.played = this.taken = 0;
  }

  // Looks which devices there are, now and whenever that changes. A browser tells names only once somebody has let the page
  // hear.
  async list_names() {
    const media = navigator.mediaDevices, bytes = new TextEncoder();
    if (!this.listens) { this.listens = true; media?.addEventListener?.('devicechange', () => this.list_names().catch(() => {})); }
    const all = await media?.enumerateDevices?.() ?? [];
    const short = label => { let own = label; while (bytes.encode(own).length > 96) own = own.slice(0, -1); return own; };
    const of = kind => all.filter(one => one.kind === kind && one.label && one.deviceId !== 'default' && one.deviceId !== 'communications')
      .map(one => ({ label: short(one.label), deviceId: one.deviceId }));
    this.names = { mic: of('audioinput'), speaker: of('audiooutput') };
  }

  // A browser plays nothing before the player has touched the page.
  wake() { if (this.context?.state === 'suspended') this.context.resume().catch(() => {}); }

  // Opens the microphone or the loudspeaker with this name, or the usual one. [ring] is told of all that comes.
  open(is_mic, name, ring) {
    this.wanted[is_mic ? 'mic' : 'speaker'] = name;
    this.ring = ring;
    try { this.ready ??= this.begin(); } catch { return 0; }
    const now = this.ready;
    now.then(() => { if (this.ready === now) return is_mic ? this.open_mic(name) : this.turn_to(name); }).catch(() => {});
    return 1;
  }

  async begin() {
    const context = this.context = new AudioContext({ sampleRate: 48000, latencyHint: 'interactive' });
    this.put = this.played = 0;
    this.came = [];
    const url = URL.createObjectURL(new Blob([worklet], { type: 'text/javascript' }));
    try { await context.audioWorklet.addModule(url); } finally { URL.revokeObjectURL(url); }
    if (this.context !== context) return;
    this.node = new AudioWorkletNode(context, 'puck', { numberOfInputs: 1, numberOfOutputs: 1, outputChannelCount: [2] });
    this.node.port.onmessage = ({ data }) => {
      if (this.context !== context) return;
      if (data.heard) { this.came.push(data.heard); if (this.came.length > 20) this.came.shift(); } else this.played += data.played;
      this.ring?.();
    };
    this.node.connect(context.destination);
    this.ring?.();
  }

  async turn_to(name) {
    if (name && !this.listens) await this.list_names();
    const one = this.names.speaker.find(it => it.label === name);
    if (one) await this.context?.setSinkId?.(one.deviceId);
  }

  async open_mic(name) {
    // The program takes echo and noise away itself, alike on every system.
    if (name && !this.listens) await this.list_names();
    const wish = { echoCancellation: false, noiseSuppression: false, autoGainControl: false, channelCount: 1 };
    const one = this.names.mic.find(it => it.label === name), { context } = this;
    const stream = await navigator.mediaDevices.getUserMedia({ audio: one ? { ...wish, deviceId: { exact: one.deviceId } } : wish });
    if (this.context !== context || this.wanted.mic === undefined) { stream.getTracks().forEach(track => track.stop()); return; }
    this.stream = stream;
    context.createMediaStreamSource(stream).connect(this.node);
    this.list_names().catch(() => {});
  }

  close(is_mic) {
    delete this.wanted[is_mic ? 'mic' : 'speaker'];
    if (is_mic) { this.stream?.getTracks().forEach(track => track.stop()); this.stream = undefined; this.came = []; }
    if (this.wanted.mic !== undefined || this.wanted.speaker !== undefined) return;
    this.context?.close().catch(() => {});
    this.context = this.node = this.ready = undefined;
  }

  // How many frames wait to be played. While the browser plays nothing it is full.
  level() { return this.node && this.context?.state === 'running' ? Math.max(this.put - this.played, 0) : 1 << 20; }
  play(samples) {
    if (!this.node) return;
    this.put += samples.length / 2;
    this.node.port.postMessage(samples, [samples.buffer]);
  }
  hear() { return this.came.shift(); }
  name(is_mic, nth) {
    if (!this.listens) this.list_names().catch(() => {});
    return this.names[is_mic ? 'mic' : 'speaker'][nth]?.label;
  }

  // Hands samples of a world to the page around this one, if that mixes them. [samples] makes a copy of them.
  give(samples, count, rate, tick) {
    let mix;
    try { mix = parent === self ? undefined : parent.puck_mix; } catch { return 0; }
    if (!mix || performance.timeOrigin + performance.now() - mix.taken > mix_patience) return 0;
    if (count) { mix.gifts.push({ samples: samples(), rate, tick }); if (mix.gifts.length > gifts_most) mix.gifts.shift(); }
    return 1;
  }
  // The next samples of the world in a frame of this page, at most [most], or nothing. With 0 nobody mixes here any more.
  collect(who, most) {
    if (!who) { this.gifts = []; if (globalThis.puck_mix === this) globalThis.puck_mix = undefined; return undefined; }
    this.taken = performance.timeOrigin + performance.now();
    globalThis.puck_mix = this;
    const one = this.gifts.shift();
    if (one && one.samples.length > 2 * most) this.gifts.unshift({ ...one, samples: one.samples.subarray(2 * most) });
    return one && { ...one, samples: one.samples.subarray(0, 2 * most) };
  }
}

// ---- Programs

// Where the members of a row lie (`Map.Image`), and how long one is.
const row = { stamp: 0, bytes: 8, count: 16, base: 24, first: 32, places: 40, exports: 44, slots: 48, slot_count: 56 };
const row_bytes = 64;

// A program in memory of its own, of at most `most` pages of 64 KiB, else 4 GiB. [more] can have `say(kind, text)`,
// `run(path, words)`, `end(hard)`, `events(program, to, most, bell)`, `keys(names)`, `variables`,
// `imports`, `sound` (a `Sound`), `low` for the code that every browser takes, and `shared` for one whose helpers work beside it.
export class Program {
  constructor(files, args, more = {}) {
    this.files = files;
    this.args = args;
    this.more = more;
    this.shared = more.shared ?? false;
    this.memory = more.memory ?? new WebAssembly.Memory({
      address: 'i64', initial: 1n, maximum: BigInt(more.most ?? 65536), shared: this.shared,
    });
    this.table = new WebAssembly.Table({ element: 'anyfunc', address: 'i64', initial: 1n });
    this.stack = new WebAssembly.Global({ value: 'i64', mutable: true }, 0n);
    this.text = new TextDecoder();
    this.bytes = new TextEncoder();
    this.waits = new Map();
    this.threads = [];
    this.last = 0;
    this.dead = false;
    this.images = [];
    this.trials = [];
    this.helpers = [];
    this.spare = [];
    this.lists = [];
    this.calls = this.system();
  }

  view(at, count) { return new Uint8Array(this.memory.buffer, Number(at), Number(count)); }
  data() { return new DataView(this.memory.buffer); }
  words() { return new Int32Array(this.memory.buffer); }
  // A decoder takes no memory that threads share.
  decode(at, count) { return this.text.decode(this.view(at, count).slice()); }

  string(at) {
    const all = new Uint8Array(this.memory.buffer);
    let end = Number(at);
    while (all[end]) end++;
    return this.decode(at, end - Number(at));
  }

  path(at) { return this.files.whole(this.string(at)); }

  put(to, room, text) {
    const bytes = this.bytes.encode(text);
    if (bytes.length > Number(room)) return -1n;
    this.view(to, bytes.length).set(bytes);
    return BigInt(bytes.length);
  }

  grow(end) {
    const more = Math.ceil((end - this.memory.buffer.byteLength) / unit);
    if (more <= 0) return 1;
    try { this.memory.grow(BigInt(more)); return 1; } catch { return 0; }
  }

  say(kind, text) { this.more.say?.(kind, text); }

  // Puts [module] into the memory, with its constants at [base] and its functions from [first] on.
  place(module, base, first, called = {}) {
    const constant = value => new WebAssembly.Global({ value: 'i64' }, BigInt(value));
    const fault = at => { throw new Fault(at); };
    const { memory, table, stack, split } = this;
    return new WebAssembly.Instance(module, {
      env: { memory, table, stack, base: constant(base), first: constant(first), fault, split },
      m: called, page: this.calls, ...this.more.imports,
    });
  }

  // Runs the program [from], its bytes or its module, and returns a promise of its exit code.
  async run(from) {
    const is_module = from instanceof WebAssembly.Module;
    const head = is_module ? head_at(new DataView(WebAssembly.Module.customSections(from, 'puck')[0])) : head_of(from);
    // A browser starts a worker only while the page waits, which a program that hurries does not. So they are there
    // before.
    const workers = this.shared ? this.open_workers() : [];
    this.module = is_module ? from : await WebAssembly.compile(bytes_for(from, this.shared));
    this.places = Math.max(head.places, 1);
    this.spare = (await workers).filter(one => one);
    if (this.dead) { this.stop(true); return 0; }
    const top = Math.ceil((2 * unit + head.stack) / unit) * unit;
    this.base = top;
    this.end = Math.ceil((top + head.bytes) / unit) * unit;
    if (!this.grow(this.end)) throw new Error('the browser gives no memory');
    this.table.grow(BigInt(this.places));
    const { entry } = this.place(this.module, this.base, 1).exports;
    return new Promise((done, fail) => {
      this.fail = error => { if (!this.dead) { this.stop(true); fail(this.told(error)); } };
      this.begin(entry, 0n, BigInt(top)).then(code => { this.stop(true); done(code); }, this.fail);
    });
  }

  open_workers() {
    const count = Math.min(this.cores() - 1, most_helpers);
    return Promise.all(Array.from({ length: count }, () => new Promise(done => {
      const worker = new Worker(import.meta.url, { type: 'module' });
      worker.onmessage = () => done(worker);
      worker.onerror = () => done(null);
    })));
  }

  told(error) {
    return error instanceof Fault ? new Error(`the program stopped: ${this.string(error.at)}`) : error;
  }

  // Runs [start] as a thread whose stack ends at [end]. Threads take turns: this one goes on until it waits.
  begin(start, given, end) {
    const own = { id: BigInt(++this.last), end };
    this.threads.push(own);
    this.threads.sort((a, b) => (a.end < b.end ? -1 : 1));
    this.stack.value = end;
    return WebAssembly.promising(start)(given).finally(() => {
      this.threads = this.threads.filter(one => one !== own);
    });
  }

  // ---- Waiting

  wait(at, time) {
    const key = Number(at), late = Number(time) / 1e6;
    return new Promise(done => {
      const own = { until: time === never ? Infinity : performance.now() + late };
      own.end = result => {
        const all = this.waits.get(key);
        all.splice(all.indexOf(own), 1);
        if (!all.length) this.waits.delete(key);
        clearTimeout(own.timer);
        if (!this.dead) done(result);
      };
      if (time !== never) own.timer = setTimeout(() => own.end(2), Math.min(late, 2 ** 31 - 1));
      const here = this.waits.get(key);
      if (here) here.push(own); else this.waits.set(key, [own]);
    });
  }

  // Ends the waits whose time is over: a frame comes behind the ticks that are due.
  pass() {
    const now = performance.now();
    for (const one of [...this.waits.values()].flat()) if (one.until <= now) one.end(2);
  }

  wake(at, count = Infinity) {
    for (const one of (this.waits.get(Number(at)) ?? []).slice(0, count)) one.end(0);
    if (this.shared) Atomics.notify(this.words(), Number(at) / 4, count);
  }

  // Counts one more in the word at [at], and wakes who waits for it.
  ring(at) {
    if (!at) return;
    Atomics.add(this.words(), Number(at) / 4, 1);
    this.wake(at);
  }

  cores() { return Math.max(navigator.hardwareConcurrency || 1, 1); }

  // Asks the program to end, or ends it at once.
  stop(hard = false) {
    if (hard) {
      this.dead = true;
      for (const one of [...this.helpers, ...this.spare]) one.terminate();
      return;
    }
    if (!this.quit) return;
    // `Quit` in the module Os: whether somebody asked, what to ring, and how often it was.
    const at = Number(this.quit), words = this.words();
    Atomics.add(words, at / 4 + 4, 1);
    if (Atomics.exchange(words, at / 4, 1) === 0) this.ring(this.data().getBigUint64(at + 8, true));
  }

  // ---- Code

  // Places the image of the row [nth], or takes it away.
  image(nth) {
    const data = this.data(), at = Number(this.rows.at) + row_bytes * nth;
    const long = name => Number(data.getBigUint64(at + row[name], true));
    const word = name => data.getUint32(at + row[name], true);
    const first = long('first'), places = word('places'), exports = word('exports'), slots = long('slots');
    this.images[nth] = data.getBigUint64(at + row.stamp, true);
    if (this.images[nth] === 0n) {
      for (let k = 0; k < places + exports; k++) this.table.set(BigInt(first + k), null);
      return 1;
    }
    const short = first + places + exports - Number(this.table.length);
    if (short > 0) this.table.grow(BigInt(short));
    // What it calls of others: for each the row that has it, and its number there.
    const called = {};
    for (let k = 0; k < word('slot_count'); k++) {
      const other = Number(this.rows.at) + row_bytes * data.getUint32(slots + 8 * k, true);
      const from = Number(data.getBigUint64(other + row.first, true)) + data.getUint32(other + row.places, true);
      called[k] = this.table.get(BigInt(from + data.getUint32(slots + 8 * k + 4, true)));
    }
    const module = new WebAssembly.Module(bytes_for(this.view(long('bytes'), long('count')), this.shared));
    this.show(this.place(module, long('base'), first, called), first + places, exports);
    return 1;
  }

  // Puts the exports of [instance] into the table, from [at] on.
  show(instance, at, count) {
    for (let k = 0; k < count; k++) this.table.set(BigInt(at + k), instance.exports['e' + k]);
  }

  // Places a module that the compiler tries, and writes where its functions are. Its places are taken again by the next
  // one.
  trial(bytes, base, to, exports) {
    const { places } = head_of(bytes), size = places + exports;
    let own = this.trials.find(one => one.free && one.size >= size);
    if (!own) {
      own = { first: Number(this.table.length), size: size + 64 };
      this.table.grow(BigInt(own.size));
      this.trials.push(own);
    }
    own.free = false;
    const at = own.first + places;
    this.show(this.place(new WebAssembly.Module(bytes_for(bytes, this.shared)), Number(base), own.first), at, exports);
    const out = new BigUint64Array(this.memory.buffer, Number(to), exports);
    for (let k = 0; k < exports; k++) out[k] = BigInt(at + k);
    return BigInt(this.trials.indexOf(own) + 1);
  }

  drop(module) {
    const own = this.trials[Number(module) - 1];
    own.free = true;
    for (let k = 0; k < own.size; k++) this.table.set(BigInt(own.first + k), null);
  }

  // Places what other threads have placed since the last time, in that order: an image calls only those before it.
  catch_up() {
    if (!this.rows) return;
    const data = this.data(), last = data.getBigUint64(Number(this.rows.last), true);
    if (last === this.seen) return;
    this.seen = last;
    const changed = [];
    for (let k = 0; k < this.rows.count; k++) {
      const stamp = data.getBigUint64(Number(this.rows.at) + row_bytes * k + row.stamp, true);
      if (stamp !== (this.images[k] ?? 0n)) changed.push([stamp, k]);
    }
    for (const [, k] of changed.sort((a, b) => (a[0] < b[0] ? -1 : 1))) this.image(k);
  }

  attempt(call, target, context, from, to, place, cause, text) {
    const top = this.stack.value;
    try { return this.table.get(target)(context, from, to, place) | 0; } catch (error) {
      this.stack.value = top;
      if (error instanceof Left) {
        if (error.call === call) return 0;
        throw error;
      }
      const data = this.data();
      if (error instanceof Fault) {
        data.setUint32(Number(cause), 1, true);
        data.setBigUint64(Number(text), error.at, true);
        return 0;
      }
      data.setUint32(Number(cause), cause_of(String(error?.message)), true);
      // Who tries code tells of it himself.
      if (!this.trials.length) this.say(2, `${error?.stack ?? error}\n`);
      return 0;
    }
  }

  // Does [work], or says why not and returns [none].
  or_say(work, none) {
    try { return work(); } catch (error) { this.say(2, `${error?.stack ?? error}\n`); return none; }
  }

  // ---- What a program calls

  system() {
    const f = this.files, waits = work => new WebAssembly.Suspending(work);
    return {
      say: (kind, at, count) => this.say(kind, this.decode(at, count)),
      now: () => BigInt(Math.round(performance.now() * 1e6)),
      seconds: () => BigInt(Math.floor(Date.now() / 1000)),
      chance: (to, count) => {
        // A browser gives so much at once, and not into memory that threads share.
        for (let at = 0; at < Number(count); at += unit) {
          const some = crypto.getRandomValues(new Uint8Array(Math.min(unit, Number(count) - at)));
          this.view(Number(to) + at, some.length).set(some);
        }
      },
      heap: () => BigInt(this.end),
      grow_to: end => this.grow(Number(end)),
      argument_of: (nth, to, room) => (nth < this.args.length ? this.put(to, room, this.args[nth]) : -1n),
      variable_of: (name, to, room) => {
        const value = this.more.variables?.[this.string(name)];
        return value === undefined ? -1n : this.put(to, room, value);
      },

      wait: waits((at, expected, time) => this.wait(at, time)),
      wake_up: (at, count) => this.wake(at, count >>> 0),
      thread_with: at => (this.threads.find(one => one.end > at) ?? this.threads.at(-1)).id,
      begin_thread: (start, given, end) => {
        setTimeout(() => { if (!this.dead) this.begin(this.table.get(start), given, end).catch(this.fail); });
        return 1;
      },
      level: () => (is_wide && !this.more.low ? 2 : 1),
      count_cores: () => (this.shared ? this.cores() : 1),
      begin_helper: (start, given, end) => {
        const worker = this.spare.pop();
        if (!worker) return 0;
        this.helpers.push(worker);
        worker.onmessage = ({ data }) => this.say(2, data);
        const { module, memory, base, places } = this, id = BigInt(1000 + this.helpers.length);
        worker.postMessage({ helps: { module, memory, base, places, start, given, end, id } });
        return 1;
      },
      // Helpers find it in a place that every program leaves free.
      images_at: (at, count, last, split) => {
        this.rows = { at, count, last };
        this.split = this.table.get(split);
        const data = this.data();
        data.setBigUint64(unit, at, true);
        data.setUint32(unit + 8, count, true);
        data.setBigUint64(unit + 16, last, true);
        data.setBigUint64(unit + 24, split, true);
      },
      place_image: nth => this.or_say(() => this.image(nth), 0),
      take_code: () => this.catch_up(),
      place_trial: (bytes, count, base, to, exports) =>
        this.or_say(() => this.trial(this.view(bytes, count), base, to, exports), 0n),
      drop_trial: module => this.drop(module),
      attempt: (...all) => this.attempt(...all),
      end_attempt: call => { throw new Left(call); },
      hear_end: quit => { this.quit = quit; },
      end_of: (process, hard) => { this.more.end?.(hard !== 0); return 1; },
      run_program_at: waits(async (path, words, count, started) => {
        if (!this.more.run) return -1n;
        const code = this.more.run(this.string(path), this.decode(words, count).split('\0').slice(0, -1));
        if (started) this.data().setUint32(Number(started), 1, true);
        return BigInt(await code);
      }),
      use_keys: (names, count, wishes) => this.more.keys?.(this.decode(names, count).trim().split(' '), wishes),
      write_at: (place, height) => this.more.write_at?.(place & 0xffff, place >>> 16, height),
      feel: (pad, motors) => this.more.shake?.(pad, ...[0, 8, 16, 24].map(k => (motors >>> k) & 255)),
      take_events: (to, most, bell) => this.more.events?.(this, to, most, bell) ?? 0,
      mail_post: box => this.more.mail?.post(this.view(box, box_bytes)) ?? 0,
      mail_collect: box => this.more.mail?.collect(this.view(box, box_bytes)) ?? 0,
      sound_open: (is_mic, name, count, bell) => this.more.sound?.open(is_mic !== 0, this.decode(name, count), () => this.ring(bell)) ?? 0,
      sound_close: is_mic => this.more.sound?.close(is_mic !== 0),
      sound_level: () => this.more.sound?.level() ?? 0,
      sound_play: (from, count) => this.more.sound?.play(new Float32Array(this.view(from, 8 * count).slice().buffer)),
      sound_hear: to => {
        const some = this.more.sound?.hear();
        if (some) this.view(to, some.byteLength).set(new Uint8Array(some.buffer));
        return some ? 1 : 0;
      },
      sound_name: (is_mic, nth, to, room) => {
        const name = this.more.sound?.name(is_mic !== 0, nth);
        return name === undefined ? -1n : this.put(to, room, name);
      },
      sound_give: (from, count, rate, tick) =>
        this.more.sound?.give(() => new Int16Array(this.view(from, 4 * count).slice().buffer), count, rate, tick) ?? 0,
      sound_collect: (who, to, most, told) => {
        const one = this.more.sound?.collect(who, most);
        if (!one) return 0;
        this.view(to, one.samples.byteLength).set(new Uint8Array(one.samples.buffer, one.samples.byteOffset, one.samples.byteLength));
        this.data().setUint32(Number(told), one.rate, true);
        this.data().setUint32(Number(told) + 4, one.tick, true);
        return one.samples.length / 2;
      },

      folder_make: path => {
        const own = this.path(path);
        if (f.folders.has(own)) return 0;
        f.folders_to(own + '/');
        return 1;
      },
      folder_is: path => (f.folders.has(this.path(path)) ? 1 : 0),
      // A list is made for its first name, and goes behind the last. Whoever lists a folder in between has his own.
      entry_name: (path, folders, nth, to, room) => {
        if (nth === 0) this.lists.push(f.names(this.string(path), folders));
        const names = this.lists.at(-1);
        if (nth < names.length) return this.put(to, room, names[nth]);
        this.lists.pop();
        return -1n;
      },
      file_open: (path, how) => f.open_at(this.path(path), how),
      file_lock: (path, shares) => f.lock_at(this.path(path), shares),
      file_size_of: file => BigInt(f.open[file].file.count),
      file_read: (file, to, count) => {
        const own = f.open[file], some = Math.max(0, Math.min(Number(count), own.file.count - own.at));
        this.view(to, some).set(own.file.bytes.subarray(own.at, own.at + some));
        own.at += some;
        return BigInt(some);
      },
      file_write: (file, from, count) => {
        const own = f.open[file], { file: to } = own, end = own.at + Number(count);
        if (end > to.bytes.length) {
          const more = new Uint8Array(Math.max(end, 2 * to.bytes.length));
          more.set(to.bytes.subarray(0, to.count));
          to.bytes = more;
        }
        to.bytes.set(this.view(from, count), own.at);
        own.at = end;
        to.count = Math.max(to.count, end);
        f.note(own.path);
        return count;
      },
      file_seek: (file, at) => { f.open[file].at = Number(at); },
      file_close: file => f.close(file),
      file_move: (from, to) => f.move(this.path(from), this.path(to)),
      file_remove: path => {
        const own = this.path(path);
        if (!f.all.delete(own)) return 0;
        f.note(own);
        return 1;
      },
    };
  }
}

// ---- In a worker

// A helper runs one function of a program, whose memory it shares, until the page ends it. It never comes back to the
// page, so it waits by itself, and asks for new code whenever it wakes.
function help({ module, memory, base, places, start, given, end, id }) {
  // It draws nothing, and only the module says what it would take for that.
  const drawn = WebAssembly.Module.imports(module).filter(one => one.module === 'gpu');
  const imports = { gpu: Object.fromEntries(drawn.map(one => [one.name, () => 0])) };
  const own = new Program(new Files(), [], { memory, shared: true, say: (kind, text) => postMessage(text), imports });
  own.threads = [{ id, end }];
  own.table.grow(BigInt(places));
  Object.assign(own.calls, {
    wait: (at, expected, time) => {
      const late = time === never ? Infinity : Number(time) / 1e6;
      return Atomics.wait(own.words(), Number(at) / 4, expected | 0, late) === 'timed-out' ? 2 : 0;
    },
    take_code: () => {
      const data = own.data(), at = data.getBigUint64(unit, true);
      if (!at) return;
      own.rows = { at, count: data.getUint32(unit + 8, true), last: data.getBigUint64(unit + 16, true) };
      own.split ??= own.table.get(data.getBigUint64(unit + 24, true));
      own.catch_up();
    },
  });
  own.end = base;
  own.stack.value = end;
  own.place(module, base, 1);
  own.table.get(start)(given);
}

// Runs a command of `puckc` over the files that come along. What it changes goes back as it changes.
let here;
async function command({ module, args, files: given, variables }) {
  const files = new Files();
  files.take(given);
  const goes_back = ([path]) => path.startsWith('/out/') || path.startsWith('/worlds/');
  files.listeners.push(all => postMessage({ files: all.filter(goes_back) }));
  const program = new Program(files, args, {
    variables,
    say: (kind, text) => postMessage({ kind, text }),
    run: (path, words) => new Promise(done => { here.ended = done; files.tell(); postMessage({ run: words }); }),
    end: hard => postMessage({ end: hard ? 'hard' : 'soft' }),
  });
  here = { files, program };
  let code = 1;
  try { code = await program.run(module); } catch (error) { program.say(2, `${error?.stack ?? error}\n`); }
  files.tell();
  postMessage({ code });
}

if (typeof WorkerGlobalScope !== 'undefined') {
  postMessage({ ready: true });
  onmessage = ({ data }) => {
    if (data.helps) help(data.helps);
    else if (data.command) command(data.command);
    else if (data.files) here?.files.take(data.files);
    else if ('ended' in data) here.ended(data.ended);
  };
}
