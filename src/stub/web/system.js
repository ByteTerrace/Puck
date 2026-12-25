// What a page or a worker of the web gives a program of the engine in place of a system, and nothing more: files in
// memory, a clock, threads that take turns, and code that is placed beside the program. `spec/web.md` says what each
// function means. Addresses are BigInts, as all numbers of 64 bits are between WebAssembly and JavaScript.

const unit = 65536;
const never = 0xffffffffffffffffn;

// ---- Files

// The files of a program, by their paths. Whoever listens hears once in a turn which ones have changed.
export class Files {
  constructor() { this.all = new Map(); this.folders = new Set(['/']); this.open = [null]; this.changed = new Set(); this.listeners = []; }
  whole(path) {
    const parts = [];
    for (const part of path.split('/')) if (part === '..') parts.pop(); else if (part && part !== '.') parts.push(part);
    return '/' + parts.join('/');
  }
  folders_to(path) { for (let at = path.indexOf('/', 1); at > 0; at = path.indexOf('/', at + 1)) this.folders.add(path.slice(0, at)); }
  put(path, bytes) { path = this.whole(path); this.folders_to(path); this.all.set(path, { bytes, count: bytes.length }); }
  get(path) { const file = this.all.get(this.whole(path)); return file && file.bytes.subarray(0, file.count); }
  names(path, folders) {
    const front = this.whole(path) === '/' ? '/' : this.whole(path) + '/', names = [];
    for (const one of folders ? this.folders : this.all.keys()) if (one.length > front.length && one.startsWith(front) && one.indexOf('/', front.length) < 0) names.push(one.slice(front.length));
    return names.sort();
  }
  // Notes that [path] has changed, for all of [listeners]: each gets a list of paths with their bytes, or null for one that is gone.
  note(path) {
    if (!this.listeners.length) return;
    if (!this.changed.size) queueMicrotask(() => (this.hurries ? this.tell() : setTimeout(() => this.tell())));
    this.changed.add(path);
  }
  tell() { const all = [...this.changed].map(path => [path, this.get(path)?.slice() ?? null]); this.changed.clear(); if (all.length) for (const one of this.listeners) one(all); }
  // Takes what another one told, which it does not tell on.
  take(all) { for (const [path, bytes] of all) if (bytes) this.put(path, bytes); else this.all.delete(path); }
}

// A bundle is one file for many: for each a line with its path and its bytes, and then these.
export function unpack(all, files = new Files()) {
  const text = new TextDecoder();
  for (let at = 0; at < all.length;) {
    const end = all.indexOf(10, at), line = text.decode(all.subarray(at, end)), space = line.lastIndexOf(' '), count = Number(line.slice(space + 1));
    files.put(line.slice(0, space), all.slice(end + 1, end + 1 + count));
    at = end + 1 + count;
  }
  return files;
}

// ---- Modules

// The numbers that the first section of a module has (`spec/web.md` §4).
function needs(bytes) {
  let at = 9;
  while (bytes[at] >= 128) at++;
  const view = new DataView(bytes.buffer, bytes.byteOffset + at + 6);
  return { bytes: view.getUint32(0, true), places: view.getUint32(4, true), stack: view.getUint32(8, true), flags: view.getUint32(16, true) };
}

// The same of a module that a browser has compiled.
const needs_of = module => { const view = new DataView(WebAssembly.Module.customSections(module, 'puck')[0]); return { bytes: view.getUint32(0, true), places: view.getUint32(4, true), stack: view.getUint32(8, true) }; };

// The module of [bytes] for a memory that threads share or not. The bytes may be changed.
const module_of = (bytes, shared) => { if (shared) bytes[needs(bytes).flags] = 7; return new WebAssembly.Module(bytes); };

// What a fault of a program and the end of a protected call are as exceptions.
class Fault { constructor(at) { this.at = at; } }
class Left { constructor(call) { this.call = call; } }

// Whether the browser has the instructions for wide arithmetic: a function with an `i64.add128`.
const is_wide = WebAssembly.validate(Uint8Array.of(0, 97, 115, 109, 1, 0, 0, 0, 1, 10, 1, 96, 4, 126, 126, 126, 126, 2, 126, 126, 3, 2, 1, 0, 10, 14, 1, 12, 0, 32, 0, 32, 1, 32, 2, 32, 3, 252, 19, 11));

// Threads that help one that ticks, at most (`Team`).
const most_helpers = 7;

// Whether threads of this page can share memory, which its server decides by two headers.
export const isolated = globalThis.crossOriginIsolated === true && typeof SharedArrayBuffer === 'function';

// ---- Programs

// A program in memory of its own, of at most `most` pages of 64 KiB, else 4 GiB. [more] can have `say(kind, text)`,
// `run(path, words)`, `variables`, `imports`, and `shared` for one whose helpers work beside it.
export class Program {
  constructor(files, args, more = {}) {
    this.files = files; this.args = args; this.more = more; this.names = [];
    this.shared = more.shared ?? false;
    this.memory = more.memory ?? new WebAssembly.Memory({ address: 'i64', initial: 1n, maximum: BigInt(more.most ?? 65536), shared: this.shared });
    this.table = new WebAssembly.Table({ element: 'anyfunc', address: 'i64', initial: 1n });
    this.stack = new WebAssembly.Global({ value: 'i64', mutable: true }, 0n);
    this.text = new TextDecoder(); this.bytes = new TextEncoder();
    this.waits = new Map(); this.threads = []; this.last = 0; this.dead = false; this.images = [];
  }
  view(at, count) { return new Uint8Array(this.memory.buffer, Number(at), Number(count)); }
  words(at, count) { return new Uint32Array(this.memory.buffer, Number(at), count); }
  data() { return new DataView(this.memory.buffer); }
  string(at) { const all = new Uint8Array(this.memory.buffer); let end = Number(at); while (all[end]) end++; return this.text.decode(all.slice(Number(at), end)); }
  put(to, room, text) { const bytes = this.bytes.encode(text); if (bytes.length > Number(room)) return -1n; this.view(to, bytes.length).set(bytes); return BigInt(bytes.length); }
  grow(end) { const more = Math.ceil((end - this.memory.buffer.byteLength) / unit); if (more <= 0) return 1; try { this.memory.grow(BigInt(more)); return 1; } catch { return 0; } }

  // Puts [module] into the memory, with its constants at [base] and its functions from [first] on.
  place(module, base, first, called = {}) {
    const constant = value => new WebAssembly.Global({ value: 'i64' }, BigInt(value));
    return new WebAssembly.Instance(module, {
      env: { memory: this.memory, table: this.table, stack: this.stack, base: constant(base), first: constant(first), fault: at => { throw new Fault(at); }, split: this.split },
      m: called, page: this.system(), ...this.more.imports,
    });
  }

  // Runs the program [from], its bytes or its module, and returns a promise of its exit code.
  async run(from) {
    const is_module = from instanceof WebAssembly.Module, need = is_module ? needs_of(from) : needs(from);
    // A browser starts a worker only while the page waits, which a program that hurries does not. So they are there before.
    const workers = this.shared ? Promise.all(Array.from({ length: Math.min(this.cores() - 1, most_helpers) }, () => new Promise(done => {
      const worker = new Worker(import.meta.url, { type: 'module' });
      worker.onmessage = () => done(worker); worker.onerror = () => done(null);
    }))) : [];
    this.places = need.places;
    let module = from;
    if (!is_module) { const own = from.slice(); if (this.shared) own[need.flags] = 7; module = await WebAssembly.compile(own); }
    this.module = module;
    this.spare = (await workers).filter(one => one);
    if (this.dead) { this.stop(true); return 0; }
    const top = Math.ceil((2 * unit + need.stack) / unit) * unit;
    this.base = top; this.end = Math.ceil((top + need.bytes) / unit) * unit;
    if (!this.grow(this.end)) throw new Error('the browser gives no memory');
    this.table.grow(BigInt(Math.max(need.places, 1)));
    this.instance = this.place(module, this.base, 1);
    return new Promise((done, fail) => { this.fail = error => { if (!this.dead) { this.stop(true); fail(this.told(error)); } }; this.begin(this.instance.exports.entry, 0n, BigInt(top)).then(code => { this.stop(true); done(code); }, this.fail); });
  }
  told(error) { return error instanceof Fault ? new Error(`the program stopped: ${this.string(error.at)}`) : error; }

  // Runs [start] as a thread whose stack ends at [end]. Threads take turns: this one goes on until it waits.
  begin(start, given, end) {
    const own = { id: BigInt(++this.last), end };
    this.threads.push(own); this.threads.sort((a, b) => (a.end < b.end ? -1 : 1));
    this.stack.value = end;
    return WebAssembly.promising(start)(given).finally(() => { this.threads = this.threads.filter(one => one !== own); });
  }

  // ---- Waiting

  wait(at, time) {
    return new Promise(done => {
      const own = { done, until: time === never ? Infinity : performance.now() + Number(time) / 1e6 }, key = Number(at), here = this.waits.get(key);
      if (here) here.push(own); else this.waits.set(key, [own]);
      own.end = result => { const all = this.waits.get(key); all.splice(all.indexOf(own), 1); if (!all.length) this.waits.delete(key); clearTimeout(own.timer); if (!this.dead) done(result); };
      if (time !== never) own.timer = setTimeout(() => own.end(2), Math.max(0, Math.min(Number(time) / 1e6, 2 ** 31 - 1)));
    });
  }
  // Ends the waits whose time is over: a frame comes behind the ticks that are due.
  pass() { const now = performance.now(); for (const all of [...this.waits.values()]) for (const one of [...all]) if (one.until <= now) one.end(2); }
  wake(at, count = Infinity) {
    const all = this.waits.get(Number(at));
    if (all) for (const one of all.slice(0, count)) one.end(0);
    if (this.shared) Atomics.notify(new Int32Array(this.memory.buffer), Number(at) / 4, count);
  }
  // Counts one more in the word at [at], and wakes who waits for it.
  ring(at) { if (!at) return; const words = new Int32Array(this.memory.buffer); Atomics.add(words, Number(at) / 4, 1); this.wake(at); }

  cores() { return Math.max(navigator.hardwareConcurrency || 1, 1); }

  // Asks the program to end, or ends it at once.
  stop(hard = false) {
    if (hard) { this.dead = true; [...this.helpers ?? [], ...this.spare ?? []].forEach(one => one.terminate()); return; }
    if (!this.quit) return;
    const at = Number(this.quit), words = new Int32Array(this.memory.buffer);
    Atomics.add(words, at / 4 + 4, 1);
    if (Atomics.exchange(words, at / 4, 1) === 0) this.ring(this.data().getBigUint64(at + 8, true));
    this.more.stopping?.();
  }

  // ---- Code

  // Places the image of the row [nth], or takes it away (`Map.Image`).
  image(nth) {
    const at = this.data(), row = Number(this.rows.at) + 64 * nth, long = k => Number(at.getBigUint64(row + k, true)), word = k => at.getUint32(row + k, true);
    const stamp = at.getBigUint64(row, true), first = long(32), places = word(40), exports = word(44);
    this.images[nth] = stamp;
    if (stamp === 0n) { for (let k = 0; k < places + exports; k++) this.table.set(BigInt(first + k), null); return 1; }
    const short = first + places + exports - Number(this.table.length);
    if (short > 0) this.table.grow(BigInt(short));
    const called = {}, slots = long(48);
    for (let k = 0; k < word(56); k++) {
      const other = Number(this.rows.at) + 64 * at.getUint32(slots + 8 * k, true);
      called[k] = this.table.get(BigInt(Number(at.getBigUint64(other + 32, true)) + at.getUint32(other + 40, true) + at.getUint32(slots + 8 * k + 4, true)));
    }
    const instance = this.place(module_of(this.view(long(8), long(16)).slice(), this.shared), long(24), first, called);
    for (let k = 0; k < exports; k++) this.table.set(BigInt(first + places + k), instance.exports['e' + k]);
    return 1;
  }
  // Places a module that the compiler tries, and writes where its functions are. Its places are taken again by the next one.
  trial(bytes, base, to, exports) {
    const need = needs(bytes), size = need.places + exports;
    let own = (this.trials ??= []).find(one => one.free && one.size >= size);
    if (!own) { own = { first: Number(this.table.length), size: size + 64 }; this.table.grow(BigInt(own.size)); this.trials.push(own); }
    own.free = false;
    const instance = this.place(module_of(bytes, this.shared), Number(base), own.first), out = new BigUint64Array(this.memory.buffer, Number(to), exports);
    for (let k = 0; k < exports; k++) { this.table.set(BigInt(own.first + need.places + k), instance.exports['e' + k]); out[k] = BigInt(own.first + need.places + k); }
    return BigInt(this.trials.indexOf(own) + 1);
  }
  drop(module) { const own = this.trials[Number(module) - 1]; own.free = true; for (let k = 0; k < own.size; k++) this.table.set(BigInt(own.first + k), null); }

  // Places what other threads have placed since the last time, in that order: an image calls only those before it.
  catch_up() {
    if (!this.rows) return;
    const at = this.data(), last = at.getBigUint64(Number(this.rows.last), true);
    if (last === this.seen) return;
    this.seen = last;
    const rows = [];
    for (let k = 0; k < this.rows.count; k++) { const stamp = at.getBigUint64(Number(this.rows.at) + 64 * k, true); if (stamp !== (this.images[k] ?? 0n)) rows.push([stamp, k]); }
    for (const [, k] of rows.sort((a, b) => (a[0] < b[0] ? -1 : 1))) this.image(k);
  }

  attempt(call, target, context, from, to, place, cause, text) {
    const top = this.stack.value;
    try { return this.table.get(target)(context, from, to, place) | 0; } catch (error) {
      this.stack.value = top;
      if (error instanceof Left && error.call === call) return 0;
      if (error instanceof Left) throw error;
      const words = this.data(), said = String(error?.message);
      if (error instanceof Fault) { words.setUint32(Number(cause), 1, true); words.setBigUint64(Number(text), error.at, true); return 0; }
      // Their numbers in `Faults.Cause`. The words are those of each browser, so what none of these fits is an instruction.
      words.setUint32(Number(cause), /divi|overflow/i.test(said) ? 3 : /bounds|unaligned|stack|recursion/i.test(said) ? 2 : 4, true);
      // Who tries code tells of it himself.
      if (!this.trials) this.more.say?.(2, `${error?.stack ?? said}\n`);
      return 0;
    }
  }

  // ---- What a program calls

  system() {
    if (this.calls) return this.calls;
    const f = this.files, waits = work => new WebAssembly.Suspending(work);
    return this.calls = {
      say: (kind, at, count) => this.more.say?.(kind, this.text.decode(this.view(at, count).slice())),
      now: () => BigInt(Math.round(performance.now() * 1e6)),
      seconds: () => BigInt(Math.floor(Date.now() / 1000)),
      chance: (to, count) => { for (let at = 0; at < Number(count); at += unit) { const some = new Uint8Array(Math.min(unit, Number(count) - at)); crypto.getRandomValues(some); this.view(Number(to) + at, some.length).set(some); } },
      heap: () => BigInt(this.end),
      grow_to: end => this.grow(Number(end)),
      argument_of: (nth, to, room) => nth < this.args.length ? this.put(to, room, this.args[nth]) : -1n,
      variable_of: (name, to, room) => { const value = this.more.variables?.[this.string(name)]; return value === undefined ? -1n : this.put(to, room, value); },

      wait: waits((at, expected, time) => this.wait(at, time)),
      wake_up: (at, count) => this.wake(at, count >>> 0),
      thread_with: at => (this.threads.find(one => one.end > at) ?? this.threads[this.threads.length - 1]).id,
      begin_thread: (start, given, end) => { setTimeout(() => { if (!this.dead) this.begin(this.table.get(start), given, end).catch(this.fail); }); return 1; },
      level: () => is_wide && !this.more.low ? 2 : 1,
      count_cores: () => this.shared ? this.cores() : 1,
      begin_helper: (start, given, end) => {
        const worker = this.spare?.pop();
        if (!worker) return 0;
        (this.helpers ??= []).push(worker);
        worker.onmessage = ({ data }) => this.more.say?.(2, data);
        worker.postMessage({ helps: { module: this.module, memory: this.memory, base: this.base, places: this.places, start, given, end, id: BigInt(1000 + this.helpers.length) } });
        return 1;
      },
      // Helpers find it in a place that every program leaves free.
      images_at: (at, count, last, split) => { this.rows = { at, count, last }; this.split = this.table.get(split); const own = this.data(); own.setBigUint64(unit, at, true); own.setUint32(unit + 8, count, true); own.setBigUint64(unit + 16, last, true); own.setBigUint64(unit + 24, split, true); },
      place_image: nth => { try { return this.image(nth); } catch (error) { this.more.say?.(2, `${error?.stack ?? error}\n`); return 0; } },
      take_code: () => this.catch_up(),
      place_trial: (bytes, count, base, to, exports) => { try { return this.trial(this.view(bytes, count).slice(), base, to, exports); } catch (error) { this.more.say?.(2, `${error?.message ?? error}\n`); return 0n; } },
      drop_trial: module => this.drop(module),
      attempt: (...all) => this.attempt(...all),
      end_attempt: call => { throw new Left(call); },
      hear_end: quit => { this.quit = quit; },
      end_of: (process, hard) => { this.more.end?.(hard !== 0); return 1; },
      run_program_at: waits(async (path, words, count, started) => {
        if (!this.more.run) return -1n;
        const all = this.text.decode(this.view(words, count).slice()).split('\0').slice(0, -1), code = this.more.run(this.string(path), all);
        if (started) this.words(started, 1)[0] = 1;
        return BigInt(await code);
      }),
      take_events: (to, most, bell, wishes) => this.more.events?.(this, to, most, bell, wishes) ?? 0,
      mail_post: box => this.more.mail?.post(this.view(box, 2056)) ?? 0,
      mail_collect: box => this.more.mail?.collect(this.view(box, 2056)) ?? 0,
      sound_room: rate => this.more.sound?.room(rate) ?? 0,
      sound: (from, count, rate) => this.more.sound?.play(new Int16Array(this.view(from, 4 * count).slice().buffer), rate),

      folder_make: path => { const own = f.whole(this.string(path)); if (f.folders.has(own)) return 0; f.folders_to(own); f.folders.add(own); return 1; },
      folder_is: path => f.folders.has(f.whole(this.string(path))) ? 1 : 0,
      entry_name: (path, folders, nth, to, room) => {
        if (nth === 0) this.names.push(f.names(this.string(path), folders));
        const names = this.names[this.names.length - 1];
        if (nth < names.length) return this.put(to, room, names[nth]);
        this.names.pop();
        return -1n;
      },
      file_open: (path, how) => this.calls.file_open_at(f.whole(this.string(path)), how),
      file_open_at: (path, how) => {
        let file = f.all.get(path);
        if (how === 0 ? !file : how === 1 && file) return 0;
        if (!file) { f.folders_to(path); file = { bytes: new Uint8Array(256), count: 0 }; f.all.set(path, file); f.note(path); }
        f.open.push({ file, path, at: how === 2 ? file.count : 0 });
        return f.open.length - 1;
      },
      file_size_of: file => BigInt(f.open[file].file.count),
      file_read: (file, to, count) => {
        const own = f.open[file], some = Math.max(0, Math.min(Number(count), own.file.count - own.at));
        this.view(to, some).set(own.file.bytes.subarray(own.at, own.at + some));
        own.at += some;
        return BigInt(some);
      },
      file_write: (file, from, count) => {
        const own = f.open[file], end = own.at + Number(count);
        if (end > own.file.bytes.length) { const more = new Uint8Array(Math.max(end, 2 * own.file.bytes.length)); more.set(own.file.bytes.subarray(0, own.file.count)); own.file.bytes = more; }
        own.file.bytes.set(this.view(from, count), own.at);
        own.at = end; own.file.count = Math.max(own.file.count, end);
        f.note(own.path);
        return count;
      },
      file_seek: (file, at) => { f.open[file].at = Number(at); },
      // Nobody else has these files, so the locks are those between the handles of one program.
      file_lock: (path, shares) => {
        path = f.whole(this.string(path));
        if (f.open.some(one => one?.path === path && one.locks && !(shares && one.locks === 'shared'))) return 0;
        const file = this.calls.file_open_at(path, 3);
        f.open[file].locks = shares ? 'shared' : 'alone';
        return file;
      },
      file_close: file => { f.open[file] = null; while (f.open.length > 1 && !f.open[f.open.length - 1]) f.open.pop(); },
      file_move: (from, to) => {
        from = f.whole(this.string(from)); to = f.whole(this.string(to));
        const file = f.all.get(from);
        if (!file) return 0;
        f.all.delete(from); f.folders_to(to); f.all.set(to, file);
        // Whoever has it open writes to the new place.
        for (const one of f.open) if (one?.file === file) one.path = to;
        f.note(from); f.note(to);
        return 1;
      },
      file_remove: path => { path = f.whole(this.string(path)); if (!f.all.delete(path)) return 0; f.note(path); return 1; },
    };
  }
}

// ---- In a worker

// A helper runs one function of a program, whose memory it shares, until the page ends it. It never comes back to the
// page, so it waits by itself, and asks for new code whenever it wakes.
function help({ module, memory, base, places, start, given, end, id }) {
  // It draws nothing, and only the module says what it would take for that.
  const nothing = Object.fromEntries(WebAssembly.Module.imports(module).filter(one => one.module === 'gpu').map(one => [one.name, () => 0]));
  const own = new Program(new Files(), [], { memory, shared: true, say: (kind, text) => postMessage(text), imports: { gpu: nothing } });
  own.threads = [{ id, end }];
  own.table.grow(BigInt(Math.max(places, 1)));
  const calls = own.system();
  calls.wait = (at, expected, time) => Atomics.wait(new Int32Array(memory.buffer), Number(at) / 4, expected | 0, time === never ? Infinity : Number(time) / 1e6) === 'timed-out' ? 2 : 0;
  calls.wake_up = (at, count) => { Atomics.notify(new Int32Array(memory.buffer), Number(at) / 4, count >>> 0); };
  calls.take_code = () => { const at = own.data(), rows = at.getBigUint64(unit, true); if (rows) { own.rows = { at: rows, count: at.getUint32(unit + 8, true), last: at.getBigUint64(unit + 16, true) }; own.split ??= own.table.get(at.getBigUint64(unit + 24, true)); own.catch_up(); } };
  own.end = base;
  own.stack.value = end;
  own.place(module, base, 1);
  own.table.get(start)(given);
}

let here;
if (typeof WorkerGlobalScope !== 'undefined') {
  postMessage({ ready: true });
  onmessage = async ({ data }) => {
    if (data.helps) { help(data.helps); return; }
    if (data.files) { if (here) here.files.take(data.files); return; }
    if (data.ended) { here.ended(data.ended.code); return; }
    if (data.stop) { here.program.stop(data.stop === 'hard'); return; }
    // A command of `puckc` over the files that come along. What it changes goes back as it changes.
    const files = new Files(), { module, args, variables } = data.command;
    files.take(data.command.files);
    if (data.command.tells) files.listeners.push(all => postMessage({ files: all.filter(([path]) => path.startsWith('/out/') || path.startsWith('/worlds/')) }));
    const program = new Program(files, args, {
      variables, say: (kind, text) => postMessage({ kind, text }),
      run: (path, words) => new Promise(done => { here.ended = done; files.tell(); postMessage({ run: { path, words } }); }),
      end: hard => postMessage({ end: hard ? 'hard' : 'soft' }),
    });
    here = { files, program };
    let code = 1;
    try { code = await program.run(module); } catch (error) { postMessage({ kind: 2, text: `${error?.stack ?? error}\n` }); }
    files.tell();
    postMessage({ code, memory: program.memory.buffer.byteLength });
  };
}
