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

// ---- WebGPU

const use = globalThis.GPUBufferUsage;

// The card and a canvas. What takes time in WebGPU is done before a world starts, so no call has to wait.
export class Card {
  static async open(canvas, say) {
    const adapter = await navigator.gpu?.requestAdapter();
    if (!adapter) throw new Error('this browser gives no WebGPU adapter');
    if (!navigator.gpu.wgslLanguageFeatures.has('immediate_address_space')) throw new Error('this browser has no immediates in WebGPU (Chrome 149 has them)');
    const card = new Card();
    card.canvas = canvas; card.say = say; card.pipelines = [null];
    card.device = await adapter.requestDevice({ requiredLimits: { maxStorageBufferBindingSize: adapter.limits.maxStorageBufferBindingSize, maxBufferSize: adapter.limits.maxBufferSize } });
    card.device.addEventListener('uncapturederror', event => say(2, event.error.message + '\n'));
    card.format = navigator.gpu.getPreferredCanvasFormat();
    card.context = canvas.getContext('webgpu');
    // The passes give linear colours, and the canvas has them as sRGB.
    card.context.configure({ device: card.device, format: card.format, viewFormats: [card.format + '-srgb'], alphaMode: 'opaque' });
    const layout = (visibility, last) => card.device.createBindGroupLayout({ entries: [0, 1].map(binding => ({ binding, visibility, buffer: { type: binding ? last : 'read-only-storage' } })) });
    card.groups = [layout(GPUShaderStage.VERTEX | GPUShaderStage.FRAGMENT, 'read-only-storage'), layout(GPUShaderStage.COMPUTE, 'storage')];
    card.layouts = card.groups.map(group => card.device.createPipelineLayout({ bindGroupLayouts: [group], immediateSize: 24 }));
    return card;
  }

  calls(player) {
    const device = this.device, view = (at, count) => player.program.view(at, count);
    const shader = (at, count) => {
      const module = device.createShaderModule({ code: new TextDecoder().decode(view(at, count).slice()) });
      module.getCompilationInfo().then(info => { for (const one of info.messages) this.say(2, `wgsl ${one.lineNum}:${one.linePos} ${one.message}\n`); });
      return module;
    };
    let shown, encoder, pass, depth, deep, view_of, clear, bound;
    const kernels = () => { if (!pass) { pass = encoder.beginComputePass(); pass.setBindGroup(0, bound[1]); } };
    const drawing = () => {
      if (pass?.dispatchWorkgroups) { pass.end(); pass = null; }
      if (pass) return;
      pass = encoder.beginRenderPass({
        colorAttachments: [{ view: view_of, loadOp: 'clear', storeOp: 'store', clearValue: clear }],
        ...(deep ? { depthStencilAttachment: { view: depth.createView(), depthLoadOp: 'clear', depthStoreOp: 'discard', depthClearValue: 0 } } : {}),
      });
      pass.setBindGroup(0, bound[0]);
    };
    return {
      buffers: (count, work) => {
        const buffer = bytes => device.createBuffer({ size: Math.max(Number(bytes), 16), usage: use.STORAGE | use.COPY_DST });
        shown = buffer(count);
        const worked = buffer(work);
        bound = this.groups.map(layout => device.createBindGroup({ layout, entries: [shown, worked].map((buffer, binding) => ({ binding, resource: { buffer } })) }));
      },
      // As `Drawing.pipeline_for` numbers them: the blend, 4 where a pass has depth, 8 for one that tests it, 16 a kernel.
      pipeline: (vertex, vertex_count, fragment, fragment_count, how) => {
        if (how === 16) return this.pipelines.push(device.createComputePipeline({ layout: this.layouts[1], compute: { module: shader(vertex, vertex_count), entryPoint: 'main' } })) - 1;
        const blend = how & 3, part = { srcFactor: 'one', dstFactor: blend === 1 ? 'one-minus-src-alpha' : 'one', operation: 'add' };
        return this.pipelines.push(device.createRenderPipeline({
          layout: this.layouts[0],
          vertex: { module: shader(vertex, vertex_count), entryPoint: 'main' },
          fragment: { module: shader(fragment, fragment_count), entryPoint: 'main', targets: [{ format: this.format + '-srgb', ...(blend ? { blend: { color: part, alpha: part } } : {}) }] },
          primitive: { topology: 'triangle-list' },
          ...(how & 4 ? { depthStencil: { format: 'depth32float', depthCompare: how & 8 ? 'greater-equal' : 'always', depthWriteEnabled: !!(how & 8) && !blend } } : {}),
        })) - 1;
      },
      show: (from, count) => { if (count) device.queue.writeBuffer(shown, 0, view(from, count)); },
      open: (from, is_deep) => {
        const target = this.context.getCurrentTexture();
        view_of = target.createView({ format: this.format + '-srgb' });
        clear = [...new Float32Array(player.program.memory.buffer, Number(from), 4)];
        deep = is_deep;
        if (deep && (depth?.width !== target.width || depth.height !== target.height)) { depth?.destroy(); depth = device.createTexture({ size: [target.width, target.height], format: 'depth32float', usage: GPUTextureUsage.RENDER_ATTACHMENT }); }
        encoder = device.createCommandEncoder(); pass = null;
      },
      dispatch: (pipeline, pushed, groups) => { kernels(); pass.setPipeline(this.pipelines[pipeline]); pass.setImmediates(0, view(pushed, 24)); pass.dispatchWorkgroups(groups); },
      draw: (pipeline, pushed, vertices, instances) => { drawing(); pass.setPipeline(this.pipelines[pipeline]); pass.setImmediates(0, view(pushed, 24)); pass.draw(vertices, instances); },
      close: () => { drawing(); pass.end(); device.queue.submit([encoder.finish()]); player.frames = (player.frames ?? 0) + 1; },
    };
  }
}

// ---- The compiler, on a thread of its own

if (typeof WorkerGlobalScope !== 'undefined') {
  onmessage = ({ data }) => {
    const files = new Files();
    for (const [path, bytes] of data.files) files.put(path, bytes);
    let code = 1;
    try { code = new Program(files, data.args, (kind, text) => postMessage({ kind, text })).run(data.module); } catch (error) { postMessage({ kind: 2, text: error.stack + '\n' }); }
    postMessage({ code, files: [...files.all].filter(([path]) => path.startsWith('/out/')).map(([path, file]) => [path, file.bytes.slice(0, file.count)]) });
  };
}

function compile(module, files, args, say) {
  return new Promise(resolve => {
    const worker = new Worker(import.meta.url, { type: 'module' });
    worker.onmessage = ({ data }) => { if (data.text !== undefined) { say(data.kind, data.text); return; } worker.terminate(); resolve(data); };
    worker.postMessage({ module, files, args });
  });
}

// ---- The page

// The sources lie in one file: for each a line with its path and its bytes, and then these.
async function sources(url) {
  const all = new Uint8Array(await (await fetch(url)).arrayBuffer()), files = [], text = new TextDecoder();
  for (let at = 0; at < all.length;) {
    const end = all.indexOf(10, at), line = text.decode(all.subarray(at, end)), space = line.lastIndexOf(' '), count = Number(line.slice(space + 1));
    files.push([line.slice(0, space), all.slice(end + 1, end + 1 + count)]);
    at = end + 1 + count;
  }
  return files;
}

const keys = { ArrowLeft: [0, -1], KeyA: [0, -1], ArrowRight: [0, 1], KeyD: [0, 1], ArrowUp: [1, -1], KeyW: [1, -1], ArrowDown: [1, 1], KeyS: [1, 1], Space: [2, 1], Enter: [2, 2], KeyE: [2, 8], KeyQ: [2, 16], ShiftLeft: [2, 64], ShiftRight: [2, 128] };

async function start() {
  const at = id => document.getElementById(id), log = at('log'), canvas = at('canvas');
  const say = (kind, text) => { const line = document.createElement('span'); line.className = kind === 2 ? 'wrong' : ''; line.textContent = text; log.append(line); log.scrollTop = log.scrollHeight; };
  try {
    const [puckc, player, base] = await Promise.all([WebAssembly.compileStreaming(fetch('puckc.wasm')), WebAssembly.compileStreaming(fetch('player.wasm')), sources('sources')]);
    const files = new Map(base), text = new TextDecoder();
    for (const path of files.keys()) { const world = path.match(/^\/worlds\/(\w+)\//)?.[1]; if (world && ![...at('world').options].some(one => one.value === world)) at('world').add(new Option(world)); }
    at('world').value = new URLSearchParams(location.search).get('world') ?? 'pinball';
    const held = new Set();
    let card, now, turn = 0;
    const show = () => { const own = [...files.keys()].filter(path => path.startsWith(`/worlds/${at('world').value}/`) && path.endsWith('.puck')); const first = own.find(path => /^world /m.test(text.decode(files.get(path)))); at('file').replaceChildren(...own.map(path => new Option(path.split('/').pop(), path))); at('file').value = first; at('text').value = text.decode(files.get(first)); };
    // Compiles what the page has now and plays that. Until it is there the world before goes on.
    const play = async () => {
      const mine = ++turn, world = at('world').value;
      log.replaceChildren();
      const began = performance.now();
      const made = await compile(puckc, [...files], ['puckc', 'compose', '/worlds/' + world, '--out', '/out'], say);
      if (made.code !== 0 || mine !== turn) return;
      const took = performance.now() - began;
      card ??= await Card.open(canvas, say);
      const own = new Files();
      for (const [path, bytes] of made.files) own.put(path, bytes);
      const name = own.names('/out/w', false)[0];
      const next = new Player(own, ['player', '/out', name], say, card);
      if (next.program.run(player) !== 0) return;
      now = next; globalThis.player = next;
      say(1, `${name}: compiled in ${took.toFixed(0)} ms\n`);
      const step = time => {
        if (now !== next) return;
        const scale = devicePixelRatio, width = Math.max(1, Math.round(canvas.clientWidth * scale)), height = Math.max(1, Math.round(canvas.clientHeight * scale));
        if (canvas.width !== width || canvas.height !== height) { canvas.width = width; canvas.height = height; }
        next.pressed.fill(0);
        next.pressed[3] = play.touched ? 1 : 0;
        for (const code of held) { const [where, value] = keys[code]; if (where === 2) next.pressed[2] |= value; else next.pressed[where] = Math.max(-32767, Math.min(32767, next.pressed[where] + value * 32767)); }
        if (next.call(BigInt(Math.round(time * 1e6)), width, height) === 0) return;
        at('frames').textContent = `${name}, ${next.frames} frames`;
        requestAnimationFrame(step);
      };
      requestAnimationFrame(step);
    };
    const press = (event, down) => { if (event.target.tagName === 'TEXTAREA' || !keys[event.code]) return; event.preventDefault(); if (down) { held.add(event.code); play.touched = true; } else held.delete(event.code); };
    addEventListener('keydown', event => press(event, true)); addEventListener('keyup', event => press(event, false)); addEventListener('blur', () => held.clear());
    at('world').onchange = () => { show(); play(); };
    at('file').onchange = () => { at('text').value = text.decode(files.get(at('file').value)); };
    at('text').onchange = () => { files.set(at('file').value, new TextEncoder().encode(at('text').value)); };
    at('play').onclick = play;
    show();
    await play();
  } catch (error) { say(2, error.stack ?? String(error)); }
}

if (typeof document !== 'undefined') start();
