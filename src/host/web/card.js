// The picture of a page by WebGPU, for `src/gpu/web/card.puck`: pipelines and buffers for two programs, and a frame that
// lies in memory as a list of what to run. `spec/web.md` §6 says what stands where.

const group = { shown: 0, worked: 1, pushed: 2 };
// What each pass reads of the frame, how far these lie apart in a buffer, and the most of them that a frame has.
const pushed_bytes = 24, stride = 256, most = 32;
// Where the members of a frame and of one of its commands lie (`Frame` and `Command` in `src/gpu/web/card.puck`).
const frame_at = { which: 0, is_deep: 4, count: 8, shown: 16, bytes: 24, commands: 32, clear: 40 };
const command_at = { pipeline: 0, count: 4, instances: 8, is_kernel: 12, pushed: 16 }, command_bytes = 40;
// The bits of `how` that a pipeline is made with, beside its blend.
const has_depth = 4, tests_depth = 8, is_kernel = 16;

export class Card {
  // The card and a canvas, or an error that says what the browser lacks.
  static async open(canvas, say) {
    if (!navigator.gpu) throw new Error('This browser has no WebGPU');
    const adapter = await navigator.gpu.requestAdapter();
    if (!adapter) throw new Error('This browser gives no WebGPU adapter');
    const card = new Card();
    Object.assign(card, { canvas, say, programs: [null, null], frames: 0 });
    const { maxStorageBufferBindingSize, maxBufferSize } = adapter.limits;
    const device = card.device = await adapter.requestDevice({
      requiredLimits: { maxStorageBufferBindingSize, maxBufferSize },
    });
    device.lost.then(info => {
      card.lost = info.reason !== 'destroyed';
      if (!card.lost) return;
      card.release();
      card.gone?.();
    });
    device.addEventListener('uncapturederror', event => say(2, event.error.message + '\n'));
    // What each pass reads goes along with the call, or where a browser cannot do that it lies in a buffer.
    card.immediate = navigator.gpu.wgslLanguageFeatures?.has('immediate_address_space') === true
      && typeof GPURenderPassEncoder.prototype.setImmediates === 'function';
    card.format = navigator.gpu.getPreferredCanvasFormat();
    card.context = canvas.getContext('webgpu');
    // The passes give linear colours, and the canvas has them as sRGB.
    card.view_format = card.format + '-srgb';
    card.context.configure({ device, format: card.format, viewFormats: [card.view_format], alphaMode: 'opaque' });
    const { VERTEX, FRAGMENT, COMPUTE } = GPUShaderStage;
    card.groups = [card.group(VERTEX | FRAGMENT, 'read-only-storage'), card.group(COMPUTE, 'storage')];
    card.layouts = card.groups.map(one => device.createPipelineLayout({
      bindGroupLayouts: [one], ...(card.immediate ? { immediateSize: pushed_bytes } : {}),
    }));
    if (!card.immediate) {
      card.pushes = new Uint8Array(stride * most);
      card.pushed = device.createBuffer({
        size: card.pushes.length, usage: GPUBufferUsage.UNIFORM | GPUBufferUsage.COPY_DST,
      });
    }
    return card;
  }

  // What the stages [visibility] find beside each other. The kernels write the second buffer.
  group(visibility, worked) {
    const entries = [
      { binding: group.shown, visibility, buffer: { type: 'read-only-storage' } },
      { binding: group.worked, visibility, buffer: { type: worked } },
    ];
    const buffer = { type: 'uniform', hasDynamicOffset: true, minBindingSize: pushed_bytes };
    if (!this.immediate) entries.push({ binding: group.pushed, visibility, buffer });
    return this.device.createBindGroupLayout({ entries });
  }

  // Ends whatever waits for the display.
  release() { this.wanted?.(); }

  buffer(bytes) {
    const size = Math.max(Math.ceil(Number(bytes) / 4) * 4, 16);
    return this.device.createBuffer({ size, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_DST });
  }

  shader(program, at, count) {
    let code = program.decode(at, count);
    if (!this.immediate) {
      code = code.replace('requires immediate_address_space;', '')
        .replace('var<immediate>', `@group(0) @binding(${group.pushed}) var<uniform>`);
    }
    const module = this.device.createShaderModule({ code });
    module.getCompilationInfo().then(({ messages }) => {
      for (const { type, lineNum, linePos, message } of messages) {
        if (type !== 'error') continue;
        this.say(2, `wgsl ${lineNum}:${linePos} ${message}\n${code.split('\n')[lineNum - 1] ?? ''}\n`);
      }
    });
    return { module, entryPoint: 'main' };
  }

  // Begins the program [which] with buffers of so many bytes.
  begin_program(which, shown, work) {
    const old = this.programs[which], own = { shown: this.buffer(shown), worked: this.buffer(work), made: [] };
    old?.shown.destroy();
    old?.worked.destroy();
    const entries = [
      { binding: group.shown, resource: { buffer: own.shown } },
      { binding: group.worked, resource: { buffer: own.worked } },
    ];
    if (!this.immediate) entries.push({ binding: group.pushed, resource: { buffer: this.pushed, size: pushed_bytes } });
    own.bound = this.groups.map(layout => this.device.createBindGroup({ layout, entries }));
    this.programs[which] = own;
  }

  // Begins to make a pipeline of [vertex] and [fragment], or of a kernel alone.
  make_pipeline(vertex, fragment, how) {
    if (how & is_kernel) return this.device.createComputePipelineAsync({ layout: this.layouts[1], compute: vertex() });
    const blend = how & 3, target = { format: this.view_format };
    if (blend) {
      const part = { srcFactor: 'one', dstFactor: blend === 1 ? 'one-minus-src-alpha' : 'one', operation: 'add' };
      target.blend = { color: part, alpha: part };
    }
    const tests = (how & tests_depth) !== 0;
    const depthStencil = how & has_depth ? {
      format: 'depth32float', depthCompare: tests ? 'greater-equal' : 'always', depthWriteEnabled: tests && !blend,
    } : undefined;
    return this.device.createRenderPipelineAsync({
      layout: this.layouts[0], vertex: vertex(), fragment: { ...fragment(), targets: [target] },
      primitive: { topology: 'triangle-list' }, depthStencil,
    });
  }

  // Waits for the display and writes when it is and how large, or returns 0 once the card is lost.
  async next(program, to) {
    if (this.lost) return 0;
    // A held clock can still need its first picture, a new pipeline or a resize.
    // After drawing it, park the frame thread until something actually changes.
    if (program.held !== undefined && program.drawnAt === program.clock()) {
      const { canvas } = this;
      const width = canvas.clientWidth, height = canvas.clientHeight;
      await new Promise(done => {
        const resize = new ResizeObserver(() => {
          if (canvas.clientWidth !== width || canvas.clientHeight !== height) wake();
        });
        const wake = () => {
          resize.disconnect();
          program.redraw = undefined;
          this.wanted = undefined;
          done();
        };
        this.wanted = program.redraw = wake;
        resize.observe(canvas);
      });
      if (this.lost) return 0;
    }
    const time = await new Promise(done => {
      this.wanted = done;
      requestAnimationFrame(now => { program.pass(); done(now); });
    });
    this.wanted = undefined;
    if (this.lost) return 0;
    const { canvas } = this, of = side => Math.max(1, Math.round(side * devicePixelRatio));
    const width = of(canvas.clientWidth), height = of(canvas.clientHeight), data = program.data();
    if (canvas.width !== width || canvas.height !== height) Object.assign(canvas, { width, height });
    data.setBigUint64(Number(to), BigInt(Math.round(program.clock(time ?? performance.now()) * 1e6)), true);
    data.setUint32(Number(to) + 8, width, true);
    data.setUint32(Number(to) + 12, height, true);
    return 1;
  }

  // A paused preview needs its first step after the pipelines are ready.
  calls(of, preview, painted) {
    const waits = work => new WebAssembly.Suspending(work);
    let ready = preview;
    return {
      begin: () => 1,
      program: (which, shown, work) => this.begin_program(which, shown, work),
      pipeline: (which, vertex, vertex_count, fragment, fragment_count, how) => {
        const first = () => this.shader(of(), vertex, vertex_count);
        const second = () => this.shader(of(), fragment, fragment_count);
        this.programs[which].made.push(this.make_pipeline(first, second, how));
      },
      made: waits(async which => {
        const own = this.programs[which];
        try { own.pipelines = await Promise.all(own.made); } catch (error) {
          this.say(2, `${error.message}\n`);
          return 0;
        }
        ready?.();
        ready = undefined;
        of().drawnAt = undefined;
        of().redraw?.();
        return 1;
      }),
      next: waits(to => this.next(of(), to)),
      draw: frame => {
        const program = of();
        const complete = this.draw(program, Number(frame));
        program.drawnAt = program.held === undefined ? undefined : program.clock();
        if (!complete) {
          preview?.();
          return;
        }
        preview = undefined;
        painted?.();
        painted = undefined;
      },
      release: () => this.release(),
    };
  }

  draw(program, frame) {
    const data = program.data(), word = name => data.getUint32(frame + frame_at[name], true);
    const long = name => Number(data.getBigUint64(frame + frame_at[name], true));
    const own = this.programs[word('which')], count = word('count'), bytes = long('bytes'), { device } = this;
    if (!own?.pipelines) return;
    if (bytes) device.queue.writeBuffer(own.shown, 0, this.copy(program, long('shown'), Math.ceil(bytes / 4) * 4));
    const encoder = device.createCommandEncoder();
    let pass, is_drawing = false;
    const begin_drawing = () => {
      pass?.end();
      is_drawing = true;
      const clear = [0, 4, 8, 12].map(k => data.getFloat32(frame + frame_at.clear + k, true));
      pass = encoder.beginRenderPass(this.picture(clear, word('is_deep') !== 0));
    };
    for (let k = 0; k < count; k++) {
      const at = long('commands') + command_bytes * k, get = name => data.getUint32(at + command_at[name], true);
      const kernel = get('is_kernel') !== 0, pushed = at + command_at.pushed, bound = own.bound[kernel ? 1 : 0];
      if (kernel) pass ??= encoder.beginComputePass(); else if (!is_drawing) begin_drawing();
      pass.setPipeline(own.pipelines[get('pipeline')]);
      if (this.immediate) {
        pass.setBindGroup(0, bound);
        pass.setImmediates(0, this.copy(program, pushed, pushed_bytes));
      } else {
        this.pushes.set(program.view(pushed, pushed_bytes), stride * k);
        pass.setBindGroup(0, bound, [stride * k]);
      }
      if (kernel) pass.dispatchWorkgroups(get('count')); else pass.draw(get('count'), get('instances'));
    }
    if (!is_drawing) begin_drawing();
    pass.end();
    if (!this.immediate) device.queue.writeBuffer(this.pushed, 0, this.pushes, 0, stride * Math.max(count, 1));
    device.queue.submit([encoder.finish()]);
    this.frames++;
    // WebCard.draw omits passes that need a slot the world hasn't published yet.
    // Even a clear-only frame submits work to the GPU.
    return count === own.pipelines.length;
  }

  // The canvas as what a pass draws to, with a depth of its size if the program is [deep].
  picture(clearValue, deep) {
    const target = this.context.getCurrentTexture(), { width, height } = target;
    const view = target.createView({ format: this.view_format });
    const made = { colorAttachments: [{ view, loadOp: 'clear', storeOp: 'store', clearValue }] };
    if (!deep) return made;
    if (this.depth?.width !== width || this.depth.height !== height) {
      this.depth?.destroy();
      const usage = GPUTextureUsage.RENDER_ATTACHMENT;
      this.depth = this.device.createTexture({ size: [width, height], format: 'depth32float', usage });
    }
    made.depthStencilAttachment = {
      view: this.depth.createView(), depthLoadOp: 'clear', depthStoreOp: 'discard', depthClearValue: 0,
    };
    return made;
  }

  // WebGPU takes no memory that threads share.
  copy(program, at, count) {
    const own = program.view(at, count);
    return program.shared ? own.slice() : own;
  }
}
