// What a page or a worker of the web gives a program of the engine in place of a system, and nothing more: files in
// memory, a clock, threads that take turns, and code that is placed beside the program. `spec/web.md` says what each
// function means. Addresses are BigInts, as all numbers of 64 bits are between WebAssembly and JavaScript.

const unit = 65536;
// Growing a large memory for each small arena can replace the buffer thousands of times.
// Take at most another 1/64 of it ahead, up to 8 MiB. A browser may give just what was asked.
const growth_limit = 8 * 2 ** 20 / unit;
// The time of a wait that has no end. JavaScript gets an `i64` with its sign, so the greatest number comes as this.
const never = -1n;
// The bytes of a `Datagrams.Batch`.
const batch_bytes = 2056;

// ---- Files

export const sameSource = (bytes, original) => bytes === original ||
  (bytes.length === original.length && bytes.every((b, i) => b === original[i]));

// The files of a program, by their paths. Whoever listens hears once in a turn which ones have changed.
export class Files {
  constructor() {
    this.all = new Map();
    // What each file and folder is known by beside its path: a number of its own, and when it was changed.
    this.numbers = 0;
    this.time = 0n;
    this.folders = new Map([['/', this.mark()]]);
    // Where links lead, by their paths. Only `src/system` makes some, and only its functions go by them.
    this.links = new Map();
    this.open = [null];
    // Counts what changes, and for each folder that was asked about the names that it had then.
    this.stamps = 0;
    this.listed = new Map();
    this.changed = new Set();
    this.listeners = [];
    // The paths that nobody has stored since they changed, and who stores: a function that gets such paths with their
    // bytes, or null for one that is gone, and the path that somebody waits for. It resolves to 0 once the browser has
    // kept them as one step, and else to a number of Linux. A page that keeps nothing has none.
    this.unstored = new Set();
    this.keeper = null;
    this.storing = Promise.resolve();
    this.hurries = false;
  }

  // The nanoseconds since 1970, and later with each call: two changes never have one time.
  moment() {
    const now = BigInt(Date.now()) * 1000000n;
    return this.time = now > this.time ? now : this.time + 1n;
  }

  mark() {
    const now = this.moment();
    return { number: ++this.numbers, written: now, changed: now };
  }

  // Notes that the bytes of [file] have changed, or the names in a folder.
  wrote(file) { if (file) file.written = file.changed = this.moment(); }

  add_folder(path) { if (!this.folders.has(path)) this.folders.set(path, this.mark()); }

  whole(path) {
    const parts = [];
    for (const part of path.split('/')) {
      if (part === '..') parts.pop();
      else if (part && part !== '.') parts.push(part);
    }
    return '/' + parts.join('/');
  }

  folders_to(path) {
    for (let at = path.indexOf('/', 1); at > 0; at = path.indexOf('/', at + 1)) this.add_folder(path.slice(0, at));
  }

  put(path, bytes) {
    path = this.whole(path);
    this.folders_to(path);
    this.all.set(path, { bytes, count: bytes.length, stamp: ++this.stamps, ...this.mark() });
  }

  // Puts a program there whose code the browser has made already. Its file is empty, for nobody reads it.
  put_program(path, module) {
    this.put(path, new Uint8Array());
    const file = this.all.get(this.whole(path));
    file.made = { stamp: file.stamp, module: Promise.resolve(module) };
  }

  get(path) {
    const file = this.all.get(this.whole(path));
    return file && file.bytes.subarray(0, file.count);
  }

  // All files as pairs of a path and a copy of the bytes.
  list() { return [...this.all].map(([path, file]) => [path, file.bytes.slice(0, file.count)]); }

  names(path, folders) { return this.names_in(path, folders ? this.folders : this.all); }

  // The names right in the folder [path] that [all], a map by paths, has.
  names_in(path, all) {
    const whole = this.whole(path), front = whole === '/' ? '/' : whole + '/';
    const is_right_in = one => one.length > front.length && one.startsWith(front) && !one.includes('/', front.length);
    return [...all.keys()].filter(is_right_in).map(one => one.slice(front.length)).sort();
  }

  // Notes that [path] has changed, for all of [listeners]: each gets a list of paths with their bytes, or null for one
  // that is gone.
  note(path) {
    const file = this.all.get(path);
    if (file) file.stamp = ++this.stamps;
    this.unstored.add(path);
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

  // Waits until what was changed before is kept, and resolves to 0 or to why it is not. One goes behind the other, so that
  // nobody hears of a step which another one still waits for.
  store(path) {
    const work = async () => {
      if (!this.keeper) return errors.not_supported;
      this.tell();
      const some = [...this.unstored];
      this.unstored.clear();
      let code = errors.failed;
      try { code = await this.keeper(some.map(one => [one, this.get(one)?.slice() ?? null]), path); } catch {}
      if (code !== 0) for (const one of some) this.unstored.add(one);
      return code;
    };
    return this.storing = this.storing.then(work);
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
      file = { bytes: new Uint8Array(256), count: 0, ...this.mark() };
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

  // A number that is another one once the bytes at [path], or for a folder the names right in it, are others, and 0 where
  // there is nothing.
  stamp(path) {
    const file = this.all.get(path);
    if (file) return file.stamp;
    if (!this.folders.has(path)) return 0;
    const names = [...this.names(path, true), '', ...this.names(path, false)].join('\0');
    let last = this.listed.get(path);
    if (last?.names !== names) this.listed.set(path, last = { names, stamp: ++this.stamps });
    return last.stamp;
  }

  // Takes a folder away that has nothing in it, and returns 0, or the number of Linux for why not.
  remove_folder(path) {
    if (!this.folders.has(path)) return this.all.has(path) ? errors.no_folder : errors.absent;
    if (path === '/') return errors.invalid;
    const front = path + '/', is_inside = one => one.startsWith(front);
    if ([...this.all.keys(), ...this.folders.keys(), ...this.links.keys()].some(is_inside)) return errors.not_empty;
    this.folders.delete(path);
    return 0;
  }

  move(from, to) {
    const file = this.all.get(from);
    if (!file) return 0;
    this.all.delete(from);
    this.folders_to(to);
    this.all.set(to, file);
    file.changed = this.moment();
    // Whoever has it open writes to the new place.
    for (const one of this.open) if (one?.file === file) one.path = to;
    this.note(from);
    this.note(to);
    return 1;
  }
}

// The numbers of Linux for why something is refused, which `src/system/web` takes.
const errors = {
  absent: 2, failed: 5, no_file: 9, there: 17, no_folder: 20, folder: 21, invalid: 22, full: 28, not_empty: 39, circle: 40, bad_name: 84,
  not_supported: 95,
};
const kinds = { file: 1, folder: 2, link: 3 };
const most_links = 40;
const uses = { reads: 0, creates: 1, goes_on: 2, empties: 3, appends: 4 };

// What `src/system/web/disk.puck` calls. Each gives a number that is not below 0, or one of [errors] with a minus. A
// path comes as an address and a count of bytes.
function disk(program) {
  const f = program.files, strict = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true });
  class Refused { constructor(code) { this.code = code; } }
  const refuse = name => { throw new Refused(errors[name]); };
  const says = work => (...given) => {
    try { return BigInt(work(...given) ?? 0); } catch (error) {
      if (error instanceof Refused) return BigInt(-error.code);
      throw error;
    }
  };
  const text_at = (at, count) => {
    let text;
    try { text = strict.decode(program.view(at, count).slice()); } catch { refuse('bad_name'); }
    if (!text || text.includes('\0')) refuse('bad_name');
    return text;
  };
  // Where a path leads once each link on the way is followed, and with [follows] also one at its end.
  const path_at = (at, count, follows = false) => {
    const text = text_at(at, count);
    if (!f.links.size) return f.whole(text);
    const parts = text.split('/');
    let own = '/', links = 0;
    while (parts.length) {
      const part = parts.shift();
      if (!part || part === '.') continue;
      if (part === '..') { own = above(own); continue; }
      const next = own === '/' ? '/' + part : `${own}/${part}`, leads = f.links.get(next);
      const is_last = parts.every(one => !one || one === '.');
      if (leads && (!is_last || follows || text.endsWith('/'))) {
        if (++links > most_links) refuse('circle');
        if (leads.target.startsWith('/')) own = '/';
        parts.unshift(...leads.target.split('/'));
        continue;
      }
      if (!is_last && !f.folders.has(next)) refuse(f.all.has(next) ? 'no_folder' : 'absent');
      own = next;
    }
    return own;
  };
  const above = path => path.slice(0, path.lastIndexOf('/')) || '/';
  const kind = path => (f.folders.has(path) ? kinds.folder : f.all.has(path) ? kinds.file : f.links.has(path) ? kinds.link : 0);
  // A new name needs a folder to stand in.
  const needs_folder = path => {
    const own = kind(above(path));
    if (own === kinds.file) refuse('no_folder');
    if (!own) refuse('absent');
  };
  const there = path => {
    const own = kind(path);
    if (own) return own;
    needs_folder(path);
    return refuse('absent');
  };
  // The names in the folder around [path] have changed.
  const renamed = path => f.wrote(f.folders.get(above(path)));
  const file_at = number => f.open[Number(number)] ?? refuse('no_file');
  const inside = path => one => one.startsWith(path === '/' ? '/' : path + '/') && one !== path;
  return {
    disk_kind: says((at, count, follows) => there(path_at(at, count, follows !== 0))),
    // Writes the kind, the size, when the bytes and when anything was changed, the number, and whether it can be run.
    disk_look: says((at, count, follows, to) => {
      const path = path_at(at, count, follows !== 0), own = there(path);
      const one = (own === kinds.folder ? f.folders : own === kinds.file ? f.all : f.links).get(path);
      const size = own === kinds.link ? program.bytes.encode(one.target).length : one.count ?? 0;
      const out = program.data();
      [own, size, one.written, one.changed, one.number, one.runs ? 1 : 0]
        .forEach((value, k) => out.setBigUint64(Number(to) + 8 * k, BigInt(value), true));
    }),
    disk_link: says((at, count, target, target_count) => {
      const path = path_at(at, count), leads = text_at(target, target_count);
      if (kind(path)) refuse('there');
      needs_folder(path);
      f.links.set(path, { target: leads, ...f.mark() });
      renamed(path);
    }),
    disk_read_link: says((at, count, to, room) => {
      const path = path_at(at, count);
      if (there(path) !== kinds.link) refuse('invalid');
      return program.fill(to, room, f.links.get(path).target);
    }),
    disk_let_run: says((at, count, runs) => {
      const path = path_at(at, count, true);
      if (there(path) !== kinds.file) return;
      const file = f.all.get(path);
      file.runs = runs !== 0;
      file.changed = f.moment();
    }),
    disk_renew: says((at, count) => {
      const path = path_at(at, count, true);
      f.wrote((there(path) === kinds.folder ? f.folders : f.all).get(path));
    }),
    disk_open: says((at, count, use) => {
      const path = path_at(at, count, use !== uses.creates), own = kind(path);
      if (own === kinds.folder) refuse('folder');
      if (own && use === uses.creates) refuse('there');
      if (!own && (use === uses.reads || use === uses.goes_on)) there(path);
      if (!own) { needs_folder(path); renamed(path); }
      const file = f.open_at(path, 3);
      if (use === uses.empties) {
        f.open[file].file.count = 0;
        f.wrote(f.open[file].file);
        f.note(path);
      }
      return file;
    }),
    disk_size: says(file => file_at(file).file.count),
    // The greatest number stands for where the last call ended, and to write for the end of the file.
    disk_read: says((file, at, to, count) => {
      const own = file_at(file), from = at === never ? own.at : Number(at);
      const some = Math.max(0, Math.min(Number(count), own.file.count - from));
      program.view(to, some).set(own.file.bytes.subarray(from, from + some));
      if (at === never) own.at = from + some;
      return some;
    }),
    disk_write: says((file, at, from, count) => {
      const own = file_at(file), { file: to } = own, begin = at === never ? to.count : Number(at), end = begin + Number(count);
      if (end > to.bytes.length) {
        let more;
        try { more = new Uint8Array(Math.max(end, 2 * to.bytes.length)); } catch { refuse('full'); }
        more.set(to.bytes.subarray(0, to.count));
        to.bytes = more;
      }
      if (begin > to.count) to.bytes.fill(0, to.count, begin);
      to.bytes.set(program.view(from, count), begin);
      to.count = Math.max(to.count, end);
      f.wrote(to);
      if (f.all.get(own.path) === to) f.note(own.path);
      return count;
    }),
    disk_close: says(file => { file_at(file); f.close(Number(file)); }),
    disk_move: says((from_at, from_count, to_at, to_count, replaces) => {
      const from = path_at(from_at, from_count), to = path_at(to_at, to_count), own = there(from), other = kind(to);
      needs_folder(to);
      if (other && !replaces) refuse('there');
      if (other === kinds.folder) refuse('folder');
      if (from === to) return;
      if (own !== kinds.folder) {
        // What stood there goes, whichever of the two it is.
        f.links.delete(to);
        if (own === kinds.file) f.move(from, to);
        else {
          if (f.all.delete(to)) f.note(to);
          f.links.set(to, f.links.get(from));
          f.links.delete(from);
          f.links.get(to).changed = f.moment();
        }
        renamed(from);
        renamed(to);
        return;
      }
      if (other) refuse('no_folder');
      if (from === '/' || inside(from)(to)) refuse('invalid');
      for (const one of [...f.all.keys()].filter(inside(from))) f.move(one, to + one.slice(from.length));
      for (const all of [f.folders, f.links]) {
        for (const one of [...all.keys()].filter(it => it === from || inside(from)(it))) {
          all.set(to + one.slice(from.length), all.get(one));
          all.delete(one);
        }
      }
      f.folders.get(to).changed = f.moment();
      renamed(from);
      renamed(to);
    }),
    disk_remove: says((at, count) => {
      const path = path_at(at, count);
      const own = there(path);
      if (own === kinds.folder) refuse('folder');
      if (own === kinds.link) f.links.delete(path);
      else { f.all.delete(path); f.note(path); }
      renamed(path);
    }),
    disk_make: says((at, count) => {
      const path = path_at(at, count);
      if (kind(path)) refuse('there');
      needs_folder(path);
      f.add_folder(path);
      renamed(path);
    }),
    disk_unmake: says((at, count) => {
      const path = path_at(at, count);
      there(path);
      const why = f.remove_folder(path);
      if (why) throw new Refused(why);
      renamed(path);
    }),
    // The names of a folder as they are now. Each is a file or a folder, by the lowest two bits, and has so many bytes.
    disk_list: says((at, count) => {
      const path = path_at(at, count, true);
      if (there(path) !== kinds.folder) refuse('no_folder');
      const named = (all, own) => f.names_in(path, all).map(one => [one, own]);
      const names = [...named(f.folders, kinds.folder), ...named(f.all, kinds.file), ...named(f.links, kinds.link)];
      f.open.push({ names });
      return f.open.length - 1;
    }),
    disk_next: says((list, to, room) => {
      const [name, own] = file_at(list).names.shift() ?? [];
      if (!name) return 0;
      const bytes = program.put(to, room, name);
      return bytes < 0 ? refuse('bad_name') : Number(bytes) * 4 + own;
    }),
    disk_store: new WebAssembly.Suspending(async (at, count) => {
      let path;
      try { path = path_at(at, count); there(path); } catch (error) {
        if (error instanceof Refused) return BigInt(-error.code);
        throw error;
      }
      return BigInt(-await f.store(path));
    }),
    // The path of an open file, for [disk_store].
    disk_store_file: new WebAssembly.Suspending(async file => {
      const own = f.open[Number(file)];
      return BigInt(-(own ? await f.store(own.path) : errors.no_file));
    }),
    // The bytes of a word of the command or of a variable, of which [to] has as many as there is room for. Behind the
    // last word it is one of [errors].
    word_at: says((nth, to, room) => {
      if (nth >= BigInt(program.args.length)) refuse('absent');
      return program.fill(to, room, program.args[Number(nth)]);
    }),
    variable_at: says((at, count, to, room) => {
      const value = program.more.variables?.[program.decode(at, count)];
      return value === undefined ? refuse('absent') : program.fill(to, room, value);
    }),
  };
}

// A bundle is one file for many: for each a line with its path and its bytes, and then these.
export function unpack(all, files = new Files()) {
  const text = new TextDecoder();
  for (let at = 0; at < all.length;) {
    const end = all.indexOf(10, at), line = text.decode(all.subarray(at, end)), space = line.lastIndexOf(' ');
    const count = Number(line.slice(space + 1));
    // A missing bundle may have been served as HTML. Never loop on a missing newline.
    if (end < at || space < 1 || !Number.isSafeInteger(count) || count < 0 || count > all.length - end - 1) {
      throw new Error('Incomplete file bundle at byte ' + at);
    }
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

// The module [bytes] without the section that writes its constants into the memory, for whoever places it a second time.
function without_constants(bytes) {
  for (let at = 8; at < bytes.length;) {
    const from = at, section = bytes[at++];
    let count = 0, shift = 0, byte;
    do { byte = bytes[at++]; count += (byte & 127) * 2 ** shift; shift += 7; } while (byte & 128);
    at += count;
    if (section !== 11) continue;
    const own = new Uint8Array(bytes.length - (at - from));
    own.set(bytes.subarray(0, from));
    own.set(bytes.subarray(at), from);
    return own;
  }
  return bytes;
}

// What a fault of a program and the end of a protected call are as exceptions.
class Fault { constructor(at) { this.at = at; } }
// A call, by a module that the compiler tries, of a function that nobody gives it.
class Unbound {}
class Left { constructor(call) { this.call = call; } }

// A browser ends its own stack by an error of its own kind, which each one words its way.
const too_deep = /call stack|recursion/i;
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

// ---- What a program reads

// What a page gives a program to read, in the order in which it came ([Program], `input`).
export class Input {
  constructor() { Object.assign(this, { pieces: [], at: 0, is_over: false, rings: null }); }
  // Puts [text], or bytes, behind what was not read yet.
  give(text) {
    this.pieces.push(typeof text === 'string' ? new TextEncoder().encode(text) : text);
    this.rings?.();
  }
  // Says that nothing more comes.
  end() { this.is_over = true; this.rings?.(); }
  // Waits until there is something or nothing more comes, and returns up to [most] bytes, or none at the end.
  async read(most) {
    while (!this.pieces.length && !this.is_over) await new Promise(done => { this.rings = done; });
    this.rings = null;
    const [piece] = this.pieces;
    if (!piece) return new Uint8Array();
    const some = piece.subarray(this.at, this.at + most);
    this.at += some.length;
    if (this.at >= piece.length) { this.pieces.shift(); this.at = 0; }
    return some;
  }
}

// A program that another one has started, over the same files ([Program], `starts`). What it says to the other one waits
// here until that reads it.
class Child {
  constructor(program) { Object.assign(this, { program, said: [], ends: undefined, rings: [] }); }
  // Notes something that somebody can wait for.
  ring() { for (const one of this.rings.splice(0)) one(); }
  // Waits until [has] gives something, or so many nanoseconds are over, and returns what it gave last.
  async until(has, time) {
    const late = time === never ? undefined : performance.now() + Number(time) / 1e6;
    for (;;) {
      const found = has();
      const left = late === undefined ? undefined : late - performance.now();
      if (found || left <= 0) return found;
      let timer;
      await new Promise(done => {
        this.rings.push(done);
        if (left !== undefined) timer = setTimeout(done, Math.min(left, 2 ** 31 - 1));
      });
      clearTimeout(timer);
    }
  }
}

// Resolves once everything else that waits for a turn of the page had one. A timer would wait for 4 ms and more. Node has
// a call for it, and hands out the messages of one channel by the thousand before it looks at another.
const turns = [], bell = globalThis.setImmediate ? null : new MessageChannel();
if (bell) bell.port1.onmessage = () => turns.shift()();
const turn = () => new Promise(done => {
  if (!bell) { setImmediate(done); return; }
  turns.push(done);
  bell.port2.postMessage(0);
});

// ---- Programs

// Where the members of a row lie (`Map.Image`), and how long one is.
const row = { stamp: 0, bytes: 8, count: 16, base: 24, first: 32, places: 40, exports: 44, slots: 48, slot_count: 56 };
const row_bytes = 64;

// A program in memory of its own, of at most `most` pages of 64 KiB, else 4 GiB. [more] can have `say(kind, text)`,
// `input` (an [Input]), `run(path, words)`, `end(hard)`, `events(program, to, most, bell)`, `keys(names)`, `variables`,
// `imports`, `starts` if it may start programs that lie in its files, `sound` (a `Sound`), `low` for the code that every browser takes, and `shared` for one whose helpers work beside it.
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
    this.written = {};
    this.bytes = new TextEncoder();
    this.waits = new Map();
    this.rate = 1;
    this.origin = 0;
    this.elapsed = 0;
    this.threads = [];
    this.last = 0;
    this.last_child = 0;
    this.dead = false;
    this.images = [];
    this.trials = [];
    this.helpers = [];
    this.spare = [];
    this.lists = [];
    this.children = new Map();
    this.words_of_child = [];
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

  // Writes [text] to [to] if there is room, and returns how many bytes it has.
  fill(to, room, text) {
    const bytes = this.bytes.encode(text);
    if (bytes.length <= Number(room)) this.view(to, bytes.length).set(bytes);
    return bytes.length;
  }

  grow(end) {
    const held = this.memory.buffer.byteLength;
    const more = Math.ceil((end - held) / unit);
    if (more <= 0) return 1;
    const ahead = Math.min(growth_limit, Math.floor(held / unit / 64));
    if (ahead > more) {
      try { this.memory.grow(BigInt(ahead)); return 1; } catch { /* Try the exact request below. */ }
    }
    try { this.memory.grow(BigInt(more)); return 1; } catch {
      // A failed allocation can look like a missing file or bad code to the caller. Say what failed once.
      // A smaller request may still succeed, so this says nothing about the outcome of the program.
      if (!this.refused_growth) {
        this.refused_growth = true;
        this.say(2, `The browser had too little memory to grow the program from ${held} to ${end} bytes.\n`);
      }
      return 0;
    }
  }

  say(kind, text) {
    if (!this.more.wrote?.(kind, this.bytes.encode(text))) this.more.say?.(kind, text);
  }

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

  // ---- Other programs

  // Starts the program in the file [path] with [words], in the folder [folder], and returns its number, or one of [errors]
  // with a minus. [streams] has 1 and 2 for what it writes as output and as an error where that goes to this program, and 4
  // and 8 where it goes where that of this one goes.
  start_child(path, words, folder, streams) {
    if (!this.more.starts) return -errors.not_supported;
    const file = this.files.all.get(path);
    if (!file) return this.files.folders.has(path) ? -errors.folder : -errors.absent;
    if (folder && !this.files.folders.has(folder)) return -errors.absent;
    const { variables, ...more } = this.more, number = ++this.last_child;
    const child = new Child(new Program(this.files, [path, ...words], {
      ...more, input: undefined, run: undefined, end: undefined,
      variables: folder ? { ...variables, PWD: folder } : variables,
      // The bytes come as they are, since one piece can end inside a character.
      wrote: (kind, bytes) => {
        if (streams & kind) { child.said.push(bytes); child.ring(); }
        else if (streams & kind * 4) this.calls.say_bytes(kind, bytes);
        return true;
      },
    }));
    this.children.set(number, child);
    // The one that runs a second time takes the code that the browser made of it.
    if (file.made?.stamp !== file.stamp) {
      file.made = { stamp: file.stamp, module: WebAssembly.compile(file.bytes.slice(0, file.count)) };
      file.made.module.catch(() => {});
    }
    const own = child.program, ends = code => { child.ends = BigInt(code); child.ring(); };
    file.made.module.then(module => (own.dead ? 0 : own.run(module))).then(code => ends(code >>> 0), error => {
      if (own.killed) return;
      own.say(2, `${error?.message ?? error}\n`);
      // As a program that stops itself on Linux: signal 6, above the code that a shell makes of it.
      ends((6n << 32n) + 134n);
    });
    return number;
  }

  // Ends [child] at once, as a signal 9 does.
  end_child(child) {
    if (child.ends !== undefined) return;
    child.program.killed = true;
    child.program.stop(true);
    child.ends = (9n << 32n) + 137n;
    child.ring();
  }

  // ---- Waiting

  // The time of the program in milliseconds, at the moment [now] of the page. It stands while the page holds the program.
  clock(now = performance.now()) {
    return this.elapsed + (Math.min(now, this.held ?? Infinity) - this.origin) * this.rate;
  }

  // Anchor the new slope at the current program time. Deadlines stay in program time.
  speed(rate) {
    if (!Number.isFinite(rate) || rate <= 0) throw new RangeError('Expected a positive playback rate');
    if (rate === this.rate) return;
    const now = this.held ?? performance.now();
    this.elapsed = this.clock(now);
    this.origin = now;
    this.rate = rate;
    this.arm_all();
  }

  // Stops the time of the program or lets it go on, so its worlds stand still while it still hears the page.
  hold(is) {
    if (is === (this.held !== undefined)) return;
    const now = performance.now();
    if (is) this.held = now; else { this.origin += now - this.held; this.held = undefined; }
    this.arm_all();
    if (!is) this.redraw?.();
  }

  // Lets so many milliseconds pass for a program that is held.
  step(time) {
    if (this.held === undefined) return;
    this.elapsed += time;
    this.arm_all();
    this.redraw?.();
  }

  // Has a wait end once its time is over. One of a program that is held ends only if it is over already.
  arm(own) {
    clearTimeout(own.timer);
    const left = own.until - this.clock();
    if (left <= 0 || (this.held === undefined && left !== Infinity)) {
      own.timer = setTimeout(() => own.end(2), Math.min(Math.max(left / this.rate, 0), 2 ** 31 - 1));
    }
  }
  arm_all() { for (const one of [...this.waits.values()].flat()) this.arm(one); }

  wait(at, time) {
    const key = Number(at);
    if (time !== never) this.naps?.();
    return new Promise(done => {
      const own = { until: time === never ? Infinity : this.clock() + Number(time) / 1e6 };
      own.end = result => {
        const all = this.waits.get(key);
        all.splice(all.indexOf(own), 1);
        if (!all.length) this.waits.delete(key);
        clearTimeout(own.timer);
        if (!this.dead) done(result);
        // A program that only looks for changes sleeps between its looks.
        if (result === 2) this.rested?.(Number(time) / 1e6);
      };
      if (time !== never) this.arm(own);
      const here = this.waits.get(key);
      if (here) here.push(own); else this.waits.set(key, [own]);
    });
  }

  // Ends the waits whose time is over: a frame comes behind the ticks that are due.
  pass() {
    const now = this.clock();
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
      for (const one of this.children.values()) one.program.stop(true);
      return;
    }
    // A program that is held sees no wait end, and could not save.
    this.hold(false);
    if (!this.quit) return;
    // `Quit` in the module Os: whether somebody asked, what to ring, and how often it was.
    const at = Number(this.quit), words = this.words();
    Atomics.add(words, at / 4 + 4, 1);
    if (Atomics.exchange(words, at / 4, 1) === 0) this.ring(this.data().getBigUint64(at + 8, true));
  }

  // ---- Code

  // What the row [nth] says, with a copy of its module: nothing of it is read again. Only the stamp of a free row counts.
  read(nth) {
    const at = Number(this.rows.at) + row_bytes * nth;
    // The stamp comes first, and with it all that was written before it.
    const stamp = Atomics.load(new BigUint64Array(this.memory.buffer), (at + row.stamp) / 8);
    if (stamp === 0n) return { nth, stamp };
    const data = this.data();
    const long = name => Number(data.getBigUint64(at + row[name], true));
    const word = name => data.getUint32(at + row[name], true);
    const slots = long('slots'), calls = [];
    for (let k = 0; k < word('slot_count'); k++) {
      calls.push([data.getUint32(slots + 8 * k, true), data.getUint32(slots + 8 * k + 4, true)]);
    }
    return {
      nth, stamp, calls, first: long('first'), places: word('places'), exports: word('exports'), base: long('base'),
      bytes: bytes_for(this.view(long('bytes'), long('count')), this.shared),
    };
  }

  // Places what [read] gave, or takes away what stood there. Returns 0 if an image that it calls does not stand here.
  stand({ nth, stamp, calls, first, places, exports, base, bytes }) {
    const was = this.images[nth];
    if (was) for (let k = 0; k < was.count; k++) this.table.set(BigInt(was.first + k), null);
    delete this.images[nth];
    if (stamp === 0n) return 1;
    // What it calls of others: for each the row that has it, and its number there.
    const called = {};
    for (const [k, [other, number]] of calls.entries()) {
      if (!this.images[other]) return 0;
      called[k] = this.table.get(BigInt(this.images[other].exports_at + number));
    }
    const short = first + places + exports - Number(this.table.length);
    if (short > 0) this.table.grow(BigInt(short));
    this.show(this.place(new WebAssembly.Module(bytes), base, first, called), first + places, exports);
    this.images[nth] = { stamp, first, count: places + exports, exports_at: first + places };
    return 1;
  }

  // Puts the exports of [instance] into the table, from [at] on.
  show(instance, at, count) {
    for (let k = 0; k < count; k++) this.table.set(BigInt(at + k), instance.exports['e' + k]);
  }

  // Places a module that the compiler tries, and writes where its functions are. Its places are taken again by the next
  // one. It gets nothing of this program: a call of what it takes from others faults, and a loop that it would give to
  // several threads runs on this one.
  trial(bytes, base, to, exports) {
    const { places } = head_of(bytes), size = places + exports;
    let own = this.trials.find(one => one.free && one.size >= size);
    if (!own) {
      own = { first: Number(this.table.length), size: size + 64 };
      this.table.grow(BigInt(own.size));
      this.trials.push(own);
    }
    const module = new WebAssembly.Module(bytes_for(bytes, this.shared));
    const imports = {};
    for (const { module: of, name, kind } of WebAssembly.Module.imports(module)) {
      if (of !== 'env' && kind === 'function') (imports[of] ??= {})[name] = () => { throw new Unbound(); };
    }
    const constant = value => new WebAssembly.Global({ value: 'i64' }, BigInt(value));
    const { memory, table, stack } = this;
    const instance = new WebAssembly.Instance(module, {
      ...imports,
      env: {
        memory, table, stack, base: constant(base), first: constant(own.first), fault: at => { throw new Fault(at); },
        split: (context, from, to, grain, body) => this.table.get(body)(context, from, to, 0),
      },
    });
    const at = own.first + places;
    this.show(instance, at, exports);
    own.free = false;
    const out = new BigUint64Array(this.memory.buffer, Number(to), exports);
    for (let k = 0; k < exports; k++) out[k] = BigInt(at + k);
    return BigInt(this.trials.indexOf(own) + 1);
  }

  // Calls a function of such a module, as `try_trial` of the module Os says.
  try_trial(target, context, end, came) {
    const top = this.stack.value;
    this.stack.value = end;
    let got = 0, cause = 0, text = 0n;
    try {
      got = this.table.get(target)(context) | 0;
    } catch (error) {
      if (error instanceof Fault) [cause, text] = [1, error.at];
      else if (error instanceof Unbound) cause = 4;
      else if (too_deep.test(String(error?.message))) cause = 6;
      else if (error instanceof WebAssembly.RuntimeError) cause = cause_of(error.message);
      else throw error;
    } finally {
      this.stack.value = top;
    }
    const out = new BigUint64Array(this.memory.buffer, Number(came), 2);
    [out[0], out[1]] = [BigInt(got >>> 0), text];
    return cause;
  }

  drop(module) {
    const own = this.trials[Number(module) - 1];
    own.free = true;
    for (let k = 0; k < own.size; k++) this.table.set(BigInt(own.first + k), null);
  }

  // Places what the program has placed since the last time, in that order: an image calls only those before it. Only a
  // helper does this, and the program can take images away meanwhile and give back what they had. It waits for no helper,
  // so a helper takes copies, and takes them again if the count has moved by then: it moves before anything is given
  // back (`unmap` of `host/map.puck`). From there on it reads nothing of an image, and writes nothing: the constants
  // are there already, and could be given back.
  catch_up() {
    if (!this.rows) return;
    for (;;) {
      const longs = new BigUint64Array(this.memory.buffer), count = Number(this.rows.last) / 8;
      const last = Atomics.load(longs, count);
      if (last === this.seen) return;
      const changed = [];
      let wrong;
      try {
        for (let k = 0; k < this.rows.count; k++) {
          const stamp = Atomics.load(longs, (Number(this.rows.at) + row_bytes * k + row.stamp) / 8);
          if (stamp !== (this.images[k]?.stamp ?? 0n)) changed.push(this.read(k));
        }
      } catch (error) { wrong = error; }
      // This writes, though the same: a mere load could come before the loads above.
      if (Atomics.add(longs, count, 0n) !== last) continue;
      if (wrong) throw wrong;
      changed.sort((a, b) => (a.stamp < b.stamp ? -1 : 1));
      for (const one of changed) {
        // One that calls an image which is gone is about to go too, and nothing runs it. The count moves for it as well.
        if (one.bytes) one.bytes = without_constants(one.bytes);
        this.stand(one);
      }
      this.seen = last;
      return;
    }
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
      ...disk(this),
      // What a program writes in pieces can be cut inside a character, which then waits for its rest.
      say: (kind, at, count) => this.calls.say_bytes(kind, this.view(at, count).slice()),
      say_bytes: (kind, bytes) => {
        if (this.more.wrote?.(kind, bytes)) return;
        const text = this.written[kind] ??= new TextDecoder();
        this.more.say?.(kind, text.decode(bytes, { stream: true }));
      },
      child_word: (at, count) => { this.words_of_child.push(this.decode(at, count)); },
      child_start: (at, count, folder, folder_count, streams) => {
        const whole = (at, count) => f.whole(this.decode(at, count));
        return BigInt(this.start_child(whole(at, count), this.words_of_child.splice(0), folder_count ? whole(folder, folder_count) : '', streams));
      },
      child_wait: waits(async (nth, time) => {
        const child = this.children.get(nth);
        return await child.until(() => child.ends !== undefined, time) ? child.ends : -1n;
      }),
      child_end: nth => this.end_child(this.children.get(nth)),
      child_forget: nth => { this.children.delete(nth); },
      child_ready: waits(async (nth, time) => {
        const child = this.children.get(nth);
        return await child.until(() => (child.said.length ? 1 : child.ends !== undefined ? 2 : 0), time);
      }),
      child_read: waits(async (nth, to, room) => {
        const child = this.children.get(Number(nth));
        await child.until(() => child.said.length || child.ends !== undefined, never);
        if (!child.said.length) return 0n;
        const some = child.said[0].subarray(0, Number(room));
        this.view(to, some.length).set(some);
        if (some.length === child.said[0].length) child.said.shift(); else child.said[0] = child.said[0].subarray(some.length);
        return BigInt(some.length);
      }),
      read_input: waits(async (to, count) => {
        const some = await this.more.input?.read(Number(count));
        if (some) this.view(to, some.length).set(some);
        return BigInt(some?.length ?? 0);
      }),
      let_others: waits(turn),
      now: () => BigInt(Math.round(this.clock() * 1e6)),
      seconds: () => BigInt(Math.floor(Date.now() / 1000)),
      chance: (to, count) => {
        // A browser gives so much at once, and not into memory that threads share.
        for (let at = 0; at < Number(count); at += unit) {
          const some = crypto.getRandomValues(new Uint8Array(Math.min(unit, Number(count) - at)));
          this.view(Number(to) + at, some.length).set(some);
        }
      },
      // Where free memory begins. `Startup` gives out all of it.
      heap_of_system: () => BigInt(this.end),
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
      place_image: nth => this.or_say(() => this.stand(this.read(nth)), 0),
      take_code: () => this.catch_up(),
      place_trial: (bytes, count, base, to, exports) =>
        this.or_say(() => this.trial(this.view(bytes, count), base, to, exports), 0n),
      drop_trial: module => this.drop(module),
      try_trial: (target, context, end, came) => this.try_trial(target, context, end, came),
      attempt: (...all) => this.attempt(...all),
      end_attempt: call => { throw new Left(call); },
      hear_end: quit => { this.quit = quit; },
      end_of: (process, hard) => { this.more.end?.(hard !== 0); return 1; },
      run_program_at: waits(async (path, words, count, started) => {
        if (!this.more.run) return -1n;
        const code = this.more.run(this.string(path), this.decode(words, count).split('\0').slice(0, -1));
        // 0xFFFFFFFF is the mark of `end_started` in the module Os: the program was told to end before it ran.
        const mark = started && Atomics.exchange(new Uint32Array(this.memory.buffer), Number(started) / 4, 1);
        if (mark === 0xFFFFFFFF) this.more.end?.(true);
        return BigInt(await code);
      }),
      use_keys: (names, count, requests) => this.more.keys?.(this.decode(names, count).trim().split(' '), requests),
      write_at: (place, height) => this.more.write_at?.(place & 0xffff, place >>> 16, height),
      rumble: (gamepad, motors) => this.more.shake?.(gamepad, ...[0, 8, 16, 24].map(k => (motors >>> k) & 255)),
      take_events: (to, most, bell) => this.more.events?.(this, to, most, bell) ?? 0,
      send_datagrams: batch => this.more.datagrams?.send(this.view(batch, batch_bytes)) ?? 0,
      receive_datagrams: batch => this.more.datagrams?.receive(this.view(batch, batch_bytes)) ?? 0,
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
      folder_remove: path => f.remove_folder(this.path(path)),
      stamp_of: path => BigInt(f.stamp(this.path(path))),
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
        f.wrote(to);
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
    // It has a processor of its own.
    let_others: () => {},
    // A helper that ended here would be waited for, for ever. One that lacks an image goes on, and a loop that needs it
    // stops with a fault.
    take_code: () => own.or_say(() => {
      const data = own.data(), at = data.getBigUint64(unit, true);
      if (!at) return;
      own.rows = { at, count: data.getUint32(unit + 8, true), last: data.getBigUint64(unit + 16, true) };
      own.split ??= own.table.get(data.getBigUint64(unit + 24, true));
      own.catch_up();
    }),
  });
  own.end = base;
  own.stack.value = end;
  own.place(module, base, 1);
  own.table.get(start)(given);
}

// The sleep after which a command has looked at its files often enough to have seen the last change.
const rest_ms = 1500;
// Runs a command of `puckc` over the files that come along. With [programs], pairs of a path and a module, it can start
// these and what it builds itself, as the maker of the website does. What it changes goes back as it changes. With [hears] it
// reads what the page sends it, as a language server does.
let here;
async function command({ module, args, files: given, variables, hears, programs }) {
  const files = new Files();
  files.take(given);
  for (const [path, one] of programs ?? []) files.put_program(path, one);
  // SiteFiles stages playable web exports under /pack before the ZIP worker takes over.
  const goes_back = ([path]) => path.startsWith('/out/') || path.startsWith('/worlds/')
    || (args[0] === 'site_files' && path.startsWith('/pack/'));
  files.listeners.push(all => postMessage({ files: all.filter(goes_back) }));
  const input = hears ? new Input() : undefined;
  const program = new Program(files, args, {
    variables, input, starts: !!programs,
    say: (kind, text) => postMessage({ kind, text }),
    run: (path, words) => new Promise(done => { here.ended = done; files.tell(); postMessage({ run: words }); }),
    end: hard => postMessage({ end: hard ? 'hard' : 'soft' }),
  });
  here = { files, program, input, slept: 0 };
  // New files wait for its next sleep, so that it never reads some of before and some of after a change.
  const pending = here.pending = [];
  program.naps = () => { if (pending.length) files.take(pending.splice(0)); };
  // Says once after each change that nothing more comes of it, which a change that changes nothing would not show.
  program.rested = time => {
    const before = here.slept;
    here.slept += time;
    if (before < rest_ms && here.slept >= rest_ms) postMessage({ rests: true });
  };
  let code = 1, is_deep = false;
  try { code = await program.run(module); } catch (error) {
    is_deep = too_deep.test(String(error?.message));
    program.say(2, `${error?.stack ?? error}\n`);
  }
  files.tell();
  postMessage({ code, is_deep });
}

if (typeof WorkerGlobalScope !== 'undefined') {
  postMessage({ ready: true });
  onmessage = ({ data }) => {
    if (data.helps) help(data.helps);
    else if (data.command) command(data.command).catch(error => {
      // Startup (including the initial memory reservation) can fail before Program.run.
      postMessage({ kind: 2, text: String(error) + '\n' });
      postMessage({ code: 1 });
    });
    else if (data.input !== undefined) here?.input?.give(data.input);
    else if (data.files) {
      if (!here) return;
      here.slept = 0;
      // A server reads what it is told of at once.
      if (here.input) here.files.take(data.files); else here.pending.push(...data.files);
    }
    else if ('ended' in data) here.ended(data.ended);
  };
}
