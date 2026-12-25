// What a page gives the programs of the engine, and nothing more: files in memory, a clock, a place for text, and the
// calls of WebGPU. `src/stub/web/os.puck` and `src/player` say what each function means. Addresses are BigInts, as all
// numbers of 64 bits are between WebAssembly and JavaScript.

const unit = 65536;
const stack_bytes = 64 << 20;

// ---- Files

export class Files {
  constructor() { this.all = new Map(); this.folders = new Set(['/']); this.open = [null]; }
  whole(path) {
    const parts = [];
    for (const part of path.split('/')) if (part === '..') parts.pop(); else if (part && part !== '.') parts.push(part);
    return '/' + parts.join('/');
  }
  folders_to(path) { for (let at = path.indexOf('/', 1); at > 0; at = path.indexOf('/', at + 1)) this.folders.add(path.slice(0, at)); }
  put(path, bytes) { path = this.whole(path); this.folders_to(path); this.all.set(path, { bytes, count: bytes.length }); }
  get(path) { const file = this.all.get(this.whole(path)); return file && file.bytes.subarray(0, file.count); }
  names(path, folders) {
    const front = this.whole(path) === '/' ? '/' : this.whole(path) + '/';
    const names = [];
    for (const one of folders ? this.folders : this.all.keys()) {
      if (one.length > front.length && one.startsWith(front) && one.indexOf('/', front.length) < 0) names.push(one.slice(front.length));
    }
    return names.sort();
  }
}

// ---- Programs

// A program in memory of its own, with what [more] gives it beside the files.
export class Program {
  constructor(files, args, say, more = {}) {
    this.files = files; this.args = args; this.say = say; this.more = more; this.names = [];
    this.memory = new WebAssembly.Memory({ address: 'i64', initial: BigInt(stack_bytes / unit + 1), maximum: 262144n });
    this.table = new WebAssembly.Table({ element: 'anyfunc', address: 'i64', initial: 1n });
    this.stack = new WebAssembly.Global({ value: 'i64', mutable: true }, BigInt(stack_bytes + unit));
    this.end = stack_bytes + unit;
    this.text = new TextDecoder(); this.bytes = new TextEncoder();
  }
  view(at, count) { return new Uint8Array(this.memory.buffer, Number(at), Number(count)); }
  string(at) { const all = new Uint8Array(this.memory.buffer); let end = Number(at); while (all[end]) end++; return this.text.decode(all.slice(Number(at), end)); }
  put(to, room, text) { const bytes = this.bytes.encode(text); if (bytes.length > Number(room)) return -1n; this.view(to, bytes.length).set(bytes); return BigInt(bytes.length); }
  grow(end) { const more = Math.ceil((end - this.memory.buffer.byteLength) / unit); if (more <= 0) return 1; try { this.memory.grow(BigInt(more)); return 1; } catch { return 0; } }

  // Puts [module] into the memory, with its constants at [base] or behind all else, and the functions [called] of others.
  place(module, base, called = {}) {
    const need = new DataView(WebAssembly.Module.customSections(module, 'puck')[0]);
    if (base === undefined) { base = this.end; this.end = Math.ceil((base + need.getUint32(0, true)) / unit) * unit; this.grow(this.end); }
    const first = this.table.length;
    this.table.grow(BigInt(need.getUint32(4, true)));
    const constant = value => new WebAssembly.Global({ value: 'i64' }, value);
    return new WebAssembly.Instance(module, {
      env: { memory: this.memory, table: this.table, stack: this.stack, base: constant(BigInt(base)), first: constant(first), fault: at => { throw new Error(this.string(at)); } },
      m: called, page: this.system(), ...this.more,
    });
  }
  run(module) { this.instance = this.place(module); return this.instance.exports.entry(0n); }

  system() {
    const f = this.files;
    return {
      say: (kind, at, count) => this.say(kind, this.text.decode(this.view(at, count).slice())),
      now: () => BigInt(Math.round(performance.now() * 1e6)),
      seconds: () => BigInt(Math.floor(Date.now() / 1000)),
      chance: (to, count) => { crypto.getRandomValues(this.view(to, count)); },
      heap: () => BigInt(this.end),
      grow_to: end => this.grow(Number(end)),
      argument_of: (nth, to, room) => nth < this.args.length ? this.put(to, room, this.args[nth]) : -1n,
      variable_of: (name, to, room) => { const value = (this.variables ?? {})[this.string(name)]; return value === undefined ? -1n : this.put(to, room, value); },
      folder_make: path => { const own = f.whole(this.string(path)); if (f.folders.has(own)) return 0; f.folders_to(own); f.folders.add(own); return 1; },
      folder_is: path => f.folders.has(f.whole(this.string(path))) ? 1 : 0,
      entry_name: (path, folders, nth, to, room) => {
        if (nth === 0) this.names.push(f.names(this.string(path), folders));
        const names = this.names[this.names.length - 1];
        if (nth < names.length) return this.put(to, room, names[nth]);
        this.names.pop();
        return -1n;
      },
      file_open: (path, how) => {
        path = f.whole(this.string(path));
        let file = f.all.get(path);
        if (how === 0 ? !file : how === 1 && file) return 0;
        if (!file) { f.folders_to(path); file = { bytes: new Uint8Array(4096), count: 0 }; f.all.set(path, file); }
        f.open.push({ file, at: how === 2 ? file.count : 0 });
        return f.open.length - 1;
      },
      file_size_of: file => BigInt(f.open[file].file.count),
      file_read: (file, to, count) => {
        const own = f.open[file], some = Math.min(Number(count), own.file.count - own.at);
        this.view(to, some).set(own.file.bytes.subarray(own.at, own.at + some));
        own.at += some;
        return BigInt(some);
      },
      file_write: (file, from, count) => {
        const own = f.open[file], end = own.at + Number(count);
        if (end > own.file.bytes.length) { const more = new Uint8Array(Math.max(end, 2 * own.file.bytes.length)); more.set(own.file.bytes.subarray(0, own.file.count)); own.file.bytes = more; }
        own.file.bytes.set(this.view(from, count), own.at);
        own.at = end; own.file.count = Math.max(own.file.count, end);
        return count;
      },
      file_seek: (file, at) => { f.open[file].at = Number(at); },
      file_close: file => { f.open[file] = null; while (f.open.length > 1 && !f.open[f.open.length - 1]) f.open.pop(); },
      file_move: (from, to) => { from = f.whole(this.string(from)); to = f.whole(this.string(to)); const file = f.all.get(from); if (!file) return 0; f.all.delete(from); f.folders_to(to); f.all.set(to, file); return 1; },
      file_remove: path => f.all.delete(f.whole(this.string(path))) ? 1 : 0,
    };
  }
}

// ---- Worlds

// What a player asks beside the files: images beside itself, frames, and what is pressed.
export class Player {
  constructor(files, args, say, gpu) {
    this.images = []; this.pressed = new Int32Array(4); this.call = null;
    const own = {
      image: (code, bytes, count, base, slots, slot_count) => {
        const p = this.program, at = new DataView(p.memory.buffer), called = {};
        for (let k = 0; k < slot_count; k++) {
          const from = Number(slots) + 8 * k;
          called[k] = this.images[at.getUint32(from, true)].exports['e' + at.getUint32(from + 4, true)];
        }
        this.images[code] = p.place(new WebAssembly.Module(p.view(bytes, count).slice()), Number(base), called);
        return 1;
      },
      export_of: (code, ordinal) => { const table = this.program.table, at = table.grow(1n); table.set(at, this.images[code].exports['e' + ordinal]); return at; },
      each_frame: call => { this.call = this.program.table.get(call); },
      pad: to => { new Int32Array(this.program.memory.buffer, Number(to), 4).set(this.pressed); },
    };
    this.program = new Program(files, args, say, { gpu: gpu ? gpu.calls(this) : new Proxy({}, { get: () => () => 0 }) });
    const system = this.program.system.bind(this.program);
    this.program.system = () => ({ ...system(), ...own });
  }
}
