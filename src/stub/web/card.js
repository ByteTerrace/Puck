// The picture of a page by WebGPU, for `src/page/frames.puck`: pipelines and buffers for two programs, and a frame that
// lies in memory as a list of what to run. `spec/web.md` §5 says what stands where.

const group = { shown: 0, worked: 1, pushed: 2 };
const pushed_bytes = 24, stride = 256, most = 16;

export class Card {
  // The card and a canvas, or an error that says what the browser lacks.
  static async open(canvas, say) {
    if (!navigator.gpu) throw new Error('this browser has no WebGPU');
    const adapter = await navigator.gpu.requestAdapter({ powerPreference: 'high-performance' }) ?? await navigator.gpu.requestAdapter();
    if (!adapter) throw new Error('this browser gives no WebGPU adapter');
    const card = new Card();
    card.canvas = canvas; card.say = say; card.programs = [null, null]; card.frames = 0;
    const { maxStorageBufferBindingSize, maxBufferSize } = adapter.limits;
    card.device = await adapter.requestDevice({ requiredLimits: { maxStorageBufferBindingSize, maxBufferSize } });
    card.device.lost.then(info => { card.lost = info.reason !== 'destroyed'; if (card.lost) { say(2, `the card is lost: ${info.message}\n`); card.wanted?.(0); } });
    card.device.addEventListener('uncapturederror', event => say(2, event.error.message + '\n'));
    // What each pass reads goes along with the call, or where a browser cannot do that it lies in a buffer, 256 bytes for each.
    card.immediate = navigator.gpu.wgslLanguageFeatures?.has('immediate_address_space') === true && typeof GPURenderPassEncoder.prototype.setImmediates === 'function';
    card.format = navigator.gpu.getPreferredCanvasFormat();
    card.context = canvas.getContext('webgpu');
    // The passes give linear colours, and the canvas has them as sRGB.
    card.context.configure({ device: card.device, format: card.format, viewFormats: [card.format + '-srgb'], alphaMode: 'opaque' });
    const use = GPUBufferUsage, layout = (visibility, last) => card.device.createBindGroupLayout({ entries: [
      { binding: group.shown, visibility, buffer: { type: 'read-only-storage' } }, { binding: group.worked, visibility, buffer: { type: last } },
      ...(card.immediate ? [] : [{ binding: group.pushed, visibility, buffer: { type: 'uniform', hasDynamicOffset: true, minBindingSize: pushed_bytes } }]),
    ] });
    card.groups = [layout(GPUShaderStage.VERTEX | GPUShaderStage.FRAGMENT, 'read-only-storage'), layout(GPUShaderStage.COMPUTE, 'storage')];
    card.layouts = card.groups.map(one => card.device.createPipelineLayout({ bindGroupLayouts: [one], ...(card.immediate ? { immediateSize: pushed_bytes } : {}) }));
    if (!card.immediate) { card.pushed = card.device.createBuffer({ size: stride * 2 * most, usage: use.UNIFORM | use.COPY_DST }); card.pushes = new Uint8Array(stride * 2 * most); }
    return card;
  }

  // Ends whatever waits for the display.
  release() { this.wanted?.(1); }

  buffer(bytes) { return this.device.createBuffer({ size: Math.max(Math.ceil(Number(bytes) / 4) * 4, 16), usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_DST }); }

  shader(program, at, count) {
    let code = new TextDecoder().decode(program.view(at, count).slice());
    if (!this.immediate) code = code.replace('requires immediate_address_space;', '').replace('var<immediate>', `@group(0) @binding(${group.pushed}) var<uniform>`);
    const module = this.device.createShaderModule({ code });
    module.getCompilationInfo?.().then(info => { for (const one of info.messages) if (one.type === 'error') this.say(2, `wgsl ${one.lineNum}:${one.linePos} ${one.message}\n${code.split('\n')[one.lineNum - 1] ?? ''}\n`); });
    return { module, entryPoint: 'main' };
  }

  calls(of) {
    const device = this.device, waits = work => new WebAssembly.Suspending(work);
    return {
      begin: () => 1,
      program: (which, shown, work) => {
        const old = this.programs[which], own = { shown: this.buffer(shown), worked: this.buffer(work), made: [] };
        old?.shown.destroy(); old?.worked.destroy();
        const pushed = this.immediate ? [] : [{ binding: group.pushed, resource: { buffer: this.pushed, size: pushed_bytes } }];
        own.bound = this.groups.map(layout => device.createBindGroup({ layout, entries: [{ binding: group.shown, resource: { buffer: own.shown } }, { binding: group.worked, resource: { buffer: own.worked } }, ...pushed] }));
        this.programs[which] = own;
      },
      // `how` has the blend, 4 where a program has depth, 8 for a pass that tests it, and 16 for a kernel.
      pipeline: (which, vertex, vertex_count, fragment, fragment_count, how) => {
        const program = of(), made = this.programs[which].made, blend = how & 3;
        if (how === 16) { made.push(device.createComputePipelineAsync({ layout: this.layouts[1], compute: this.shader(program, vertex, vertex_count) })); return; }
        const part = { srcFactor: 'one', dstFactor: blend === 1 ? 'one-minus-src-alpha' : 'one', operation: 'add' };
        made.push(device.createRenderPipelineAsync({
          layout: this.layouts[0], vertex: this.shader(program, vertex, vertex_count), primitive: { topology: 'triangle-list' },
          fragment: { ...this.shader(program, fragment, fragment_count), targets: [{ format: this.format + '-srgb', ...(blend ? { blend: { color: part, alpha: part } } : {}) }] },
          ...(how & 4 ? { depthStencil: { format: 'depth32float', depthCompare: how & 8 ? 'greater-equal' : 'always', depthWriteEnabled: !!(how & 8) && !blend } } : {}),
        }));
      },
      made: waits(async which => { const own = this.programs[which]; try { own.pipelines = await Promise.all(own.made); return 1; } catch (error) { this.say(2, `${error.message}\n`); return 0; } }),
      next: waits(async to => {
        if (this.lost) return 0;
        const time = await new Promise(done => { this.wanted = done; requestAnimationFrame(now => { of().pass(); done(now); }); });
        this.wanted = undefined;
        if (this.lost) return 0;
        const { canvas } = this, scale = devicePixelRatio, width = Math.max(1, Math.round(canvas.clientWidth * scale)), height = Math.max(1, Math.round(canvas.clientHeight * scale));
        if (canvas.width !== width || canvas.height !== height) { canvas.width = width; canvas.height = height; }
        const at = of().data();
        at.setBigUint64(Number(to), BigInt(Math.round((time > 1 ? time : performance.now()) * 1e6)), true); at.setUint32(Number(to) + 8, width, true); at.setUint32(Number(to) + 12, height, true);
        return 1;
      }),
      draw: frame => this.draw(of(), Number(frame)),
    };
  }

  draw(program, frame) {
    const at = program.data(), word = k => at.getUint32(frame + k, true), long = k => Number(at.getBigUint64(frame + k, true)), real = k => at.getFloat32(frame + k, true);
    const own = this.programs[word(0)], deep = word(4) !== 0, count = word(8), shown = long(24), commands = long(32), { device } = this;
    if (!own?.pipelines) return;
    if (shown) device.queue.writeBuffer(own.shown, 0, this.copy(program, long(16), Math.ceil(shown / 4) * 4));
    const encoder = device.createCommandEncoder(), target = this.context.getCurrentTexture();
    if (deep && (this.depth?.width !== target.width || this.depth.height !== target.height)) { this.depth?.destroy(); this.depth = device.createTexture({ size: [target.width, target.height], format: 'depth32float', usage: GPUTextureUsage.RENDER_ATTACHMENT }); }
    let pass, drawing = false;
    const begin = () => {
      pass?.end(); drawing = true;
      pass = encoder.beginRenderPass({
        colorAttachments: [{ view: target.createView({ format: this.format + '-srgb' }), loadOp: 'clear', storeOp: 'store', clearValue: [real(40), real(44), real(48), real(52)] }],
        ...(deep ? { depthStencilAttachment: { view: this.depth.createView(), depthLoadOp: 'clear', depthStoreOp: 'discard', depthClearValue: 0 } } : {}),
      });
    };
    for (let k = 0; k < count; k++) {
      const row = commands + 40 * k, get = n => at.getUint32(row + n, true), kernel = get(12) !== 0;
      if (kernel) pass ??= encoder.beginComputePass(); else if (!drawing) begin();
      pass.setPipeline(own.pipelines[get(0)]);
      const bound = own.bound[kernel ? 1 : 0];
      if (this.immediate) { pass.setBindGroup(0, bound); pass.setImmediates(0, this.copy(program, row + 16, pushed_bytes)); } else { this.pushes.set(program.view(row + 16, pushed_bytes), stride * k); pass.setBindGroup(0, bound, [stride * k]); }
      if (kernel) pass.dispatchWorkgroups(get(4)); else pass.draw(get(4), get(8));
    }
    if (!drawing) begin();
    pass.end();
    if (!this.immediate) device.queue.writeBuffer(this.pushed, 0, this.pushes, 0, stride * Math.max(count, 1));
    device.queue.submit([encoder.finish()]);
    this.frames++;
  }

  // WebGPU takes no memory that threads share.
  copy(program, at, count) { const own = program.view(at, count); return program.shared ? own.slice() : own; }
}
