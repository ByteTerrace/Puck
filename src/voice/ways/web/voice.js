// What a page gives the voice program: a canvas that it paints into, words by the browser, the microphone and the
// loudspeaker by an audio worklet, and what somebody does with keys, mouse, fingers and pads. `spec/voice.md` §8.

const kinds = { axis: 1, button: 2, key: 3, text: 4, pointer: 5, press: 6, window: 7, pad: 8, contact: 9 };
// The places of keys as evdev numbers them, by the name that a browser has for the place (UI Events KeyboardEvent code).
const rows = 'Escape Digit1 Digit2 Digit3 Digit4 Digit5 Digit6 Digit7 Digit8 Digit9 Digit0 Minus Equal Backspace Tab KeyQ KeyW KeyE KeyR KeyT KeyY KeyU KeyI KeyO KeyP BracketLeft BracketRight Enter ControlLeft KeyA KeyS KeyD KeyF KeyG KeyH KeyJ KeyK KeyL Semicolon Quote Backquote ShiftLeft Backslash KeyZ KeyX KeyC KeyV KeyB KeyN KeyM Comma Period Slash ShiftRight NumpadMultiply AltLeft Space CapsLock F1 F2 F3 F4 F5 F6 F7 F8 F9 F10'.split(' ');
const places = Object.fromEntries(rows.map((name, i) => [name, i + 1]));
Object.assign(places, { NumpadSubtract: 74, NumpadAdd: 78, NumpadEnter: 96, ControlRight: 97, AltRight: 100, Home: 102, ArrowUp: 103, PageUp: 104, ArrowLeft: 105, ArrowRight: 106, End: 107, ArrowDown: 108, PageDown: 109, Insert: 110, Delete: 111 });
// The buttons of a pad with the usual layout, as bits of `Gamepads.Buttons`.
const pad_bits = [0, 1, 4, 3, 6, 7, 8, 9, 10, 11, 13, 14, 16, 17, 18, 19, 12];

export function voice(program, canvas, field, files) {
  const waits = work => new WebAssembly.Suspending(work);
  const text = (at, count) => new TextDecoder().decode(program().view(at, count).slice());
  const paper = canvas.getContext('2d', { alpha: false, desynchronized: true });
  const ink = new OffscreenCanvas(4096, 256).getContext('2d', { willReadFrequently: true });
  let told = [], waiting = [], scale = 96, buttons = [], axes = [], held = new Set();
  const wake = () => { const all = waiting; waiting = []; for (const go of all) go(); };
  const tell = (kind, code, value) => { told.push([kind, code, value | 0]); wake(); };
  const until_ms = until => Math.max(0, Number(until) / 1e6 - performance.now());
  // Waits for something, or until the time. The next frame of the browser ends it as well while something is to move.
  const news = until => new Promise(done => { const timer = setTimeout(done, Math.min(until_ms(until), 2 ** 31 - 1)); waiting.push(() => { clearTimeout(timer); done(); }); });

  // ---- A world beside the circle

  let plays = [], frame = null, chords = new Map(), hot = 0;
  fetch('worlds/plays').then(answer => answer.ok ? answer.text() : '').then(all => { plays = all.trim().split('\n').filter(line => line).map(line => line.split(' ')[0]); wake(); }).catch(() => {});
  // The keys of the person count whoever has the hands: they are taken before the page or the world in the frame hears.
  const takes = event => {
    if (!event.ctrlKey || !event.altKey || event.repeat) return;
    for (const [command, place] of chords) if (places[event.code] === place) { hot |= 1 << command; event.preventDefault(); event.stopImmediatePropagation(); wake(); }
  };
  addEventListener('keydown', takes, true);

  // ---- The picture

  const fit = () => {
    const more = devicePixelRatio || 1, wide = Math.min(Math.round(canvas.clientWidth * more), 3840), high = Math.min(Math.round(canvas.clientHeight * more), 2160);
    if (canvas.width !== wide || canvas.height !== high) { canvas.width = wide; canvas.height = high; }
    scale = Math.round(96 * more);
    tell(kinds.window, 1, wide * 65536 + high);
  };
  new ResizeObserver(fit).observe(canvas);

  // ---- What somebody does

  const at = event => { const more = devicePixelRatio || 1; return Math.round(event.offsetX * more) & 0xffff | (Math.round(event.offsetY * more) & 0xffff) << 16; };
  addEventListener('keydown', event => {
    const n = places[event.code];
    if (!n || event.isComposing) return;
    held.add(n);
    // What the program uses itself does not go to the browser: Tab, the arrows, and Ctrl with a letter that it knows.
    if ([15, 103, 105, 106, 108, 1, 28].includes(n) || (event.ctrlKey && [37, 38, 74, 78, 12, 13].includes(n)) || (event.ctrlKey && n >= 2 && n <= 10)) event.preventDefault();
    tell(kinds.key, n, event.repeat ? 2 : 1);
  });
  addEventListener('keyup', event => { const n = places[event.code]; if (n) { held.delete(n); tell(kinds.key, n, 0); } });
  addEventListener('blur', () => { held.clear(); tell(kinds.window, 4, 0); });
  document.addEventListener('visibilitychange', wake);
  // A field that nobody sees takes the letters, so that input methods and the keyboards of phones work.
  field.addEventListener('input', event => {
    if (event.isComposing) return;
    for (const one of field.value) tell(kinds.text, 0, one.codePointAt(0));
    field.value = '';
  });
  field.addEventListener('compositionend', () => { for (const one of field.value) tell(kinds.text, 0, one.codePointAt(0)); field.value = ''; });
  canvas.addEventListener('pointermove', event => {
    if (event.pointerType === 'touch') tell(kinds.contact, event.pointerId & 63 | 2 << 6 | 1 << 10, at(event));
    else tell(kinds.pointer, 0, at(event));
  });
  canvas.addEventListener('pointerdown', event => {
    canvas.setPointerCapture(event.pointerId);
    if (event.pointerType === 'touch') { tell(kinds.contact, event.pointerId & 63 | 2 << 6, at(event)); return; }
    tell(kinds.pointer, 0, at(event)); tell(kinds.press, [1, 3, 2, 4, 5][event.button] ?? 1, 1);
    event.preventDefault(); field.focus({ preventScroll: true });
  });
  canvas.addEventListener('pointerup', event => {
    if (event.pointerType === 'touch') { tell(kinds.contact, event.pointerId & 63 | 2 << 6 | 2 << 10, at(event)); field.focus({ preventScroll: true }); return; }
    tell(kinds.pointer, 0, at(event)); tell(kinds.press, [1, 3, 2, 4, 5][event.button] ?? 1, 0);
  });
  canvas.addEventListener('wheel', event => { event.preventDefault(); tell(kinds.pointer, 1, Math.round(-event.deltaY * (event.deltaMode === 1 ? 40 : 1.2))); }, { passive: false });
  canvas.addEventListener('contextmenu', event => event.preventDefault());

  const read_pads = () => {
    const pad = [...navigator.getGamepads?.() ?? []].find(one => one?.mapping === 'standard');
    if (!pad) return false;
    pad.buttons.forEach((one, i) => { if (one.pressed !== (buttons[i] ?? false) && pad_bits[i] !== undefined) { buttons[i] = one.pressed; tell(kinds.button, pad_bits[i], one.pressed ? 1 : 0); } });
    pad.axes.slice(0, 4).forEach((value, i) => { const now = Math.round(value * 32767); if (now !== (axes[i] ?? 0)) { axes[i] = now; tell(kinds.axis, [0, 1, 3, 4][i], now); } });
    return true;
  };

  // ---- Files

  let gifts = [], gift_count = 0;
  const give = async list => {
    for (const one of [...list].slice(0, 16)) {
      if (one.size > 67000000) continue;
      const path = `/given/${++gift_count}/${one.name.replaceAll('/', '_') || 'file'}`;
      files.put(path, new Uint8Array(await one.arrayBuffer())); gifts.push(path); wake();
    }
  };
  addEventListener('dragover', event => event.preventDefault());
  addEventListener('drop', event => { event.preventDefault(); if (event.dataTransfer) give(event.dataTransfer.files).catch(() => {}); });
  addEventListener('paste', event => { if (event.clipboardData?.files.length) { event.preventDefault(); give(event.clipboardData.files).catch(() => {}); } });

  // ---- Words

  const face = (size, bold) => { ink.font = `${bold ? 600 : 400} ${size}px "Segoe UI", system-ui, "Noto Sans", sans-serif`; ink.textBaseline = 'alphabetic'; ink.fillStyle = '#fff'; };
  const bytes_to = (all, count) => new TextDecoder().decode(new TextEncoder().encode(all).subarray(0, Number(count)));

  // ---- Sound

  let sound, came = [], gone = 0, names = { mic: [], speaker: [] };
  const list_names = async () => {
    const all = await navigator.mediaDevices?.enumerateDevices?.() ?? [];
    const of = kind => all.filter(one => one.kind === kind && one.label && one.deviceId !== 'default' && one.deviceId !== 'communications');
    names = { mic: of('audioinput'), speaker: of('audiooutput') };
  };
  list_names(); navigator.mediaDevices?.addEventListener?.('devicechange', list_names);
  // The worklet keeps 20 ms for the loudspeaker and hands over the microphone every 10 ms. It lies in this file as text,
  // for it is another world with functions of its own.
  const worklet = `registerProcessor('voice', class extends AudioWorkletProcessor {
    constructor() { super(); this.out = []; this.at = 0; this.mic = new Float32Array(480); this.count = 0; this.asked = 0; this.port.onmessage = ({ data }) => { this.out.push(data); this.asked--; if (this.out.length > 6) this.out.shift(); }; }
    process([from], [to]) {
      const heard = from[0], long = to[0].length;
      if (heard) for (let i = 0; i < heard.length; i++) { this.mic[this.count++] = heard[i]; if (this.count === 480) { this.port.postMessage({ heard: this.mic }); this.mic = new Float32Array(480); this.count = 0; } }
      for (let i = 0; i < long; i++) {
        const one = this.out[0];
        for (let c = 0; c < to.length; c++) to[c][i] = one ? one[c & 1][this.at] : 0;
        if (one && ++this.at === 480) { this.out.shift(); this.at = 0; }
      }
      while (this.out.length + this.asked < 2) { this.asked++; this.port.postMessage({ wants: 1 }); }
      return true;
    } })`;
  const open_sound = async (mic, speaker) => {
    const own = sound = { context: new AudioContext({ sampleRate: 48000, latencyHint: 'interactive' }), wants: 0 };
    came = [];
    const url = URL.createObjectURL(new Blob([worklet], { type: 'text/javascript' }));
    await own.context.audioWorklet.addModule(url); URL.revokeObjectURL(url);
    if (sound !== own) { own.context.close(); return; }
    own.node = new AudioWorkletNode(own.context, 'voice', { numberOfInputs: 1, numberOfOutputs: 1, outputChannelCount: [2] });
    own.node.port.onmessage = ({ data }) => { if (data.heard) { came.push(data.heard); if (came.length > 20) came.shift(); } else own.wants++; wake_sound(); };
    own.node.connect(own.context.destination);
    const out = names.speaker.find(one => one.label === speaker);
    if (out) await own.context.setSinkId?.(out.deviceId).catch(() => {});
    // The program takes echo and noise away itself, alike on every system.
    const wish = { echoCancellation: false, noiseSuppression: false, autoGainControl: false, channelCount: 1 }, one = names.mic.find(it => it.label === mic);
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: one ? { ...wish, deviceId: { exact: one.deviceId } } : wish });
      if (sound !== own) { stream.getTracks().forEach(track => track.stop()); return; }
      own.stream = stream; own.context.createMediaStreamSource(stream).connect(own.node); list_names();
    } catch { /* Whoever does not let the page hear still hears the others. */ }
  };
  // ---- Screens and cameras

  let showing = null, seeing = null;
  const h264 = 'avc1.42E01F';
  const begin_showing = async (source, wide, high, rate, bits) => {
    const own = showing = { packets: [], whole: true, state: 1 };
    try {
      own.stream = source === 3 ? made_up() : source === 1 ? await navigator.mediaDevices.getDisplayMedia({ video: { frameRate: rate }, audio: false })
        : await navigator.mediaDevices.getUserMedia({ video: { width: 1280, height: 720, frameRate: rate }, audio: false });
      const [track] = own.stream.getVideoTracks();
      if (showing !== own) { track.stop(); return; }
      track.onended = () => { own.state = 0; };
      own.video = document.createElement('video'); own.video.muted = true; own.video.srcObject = own.stream; await own.video.play();
      own.encoder = new VideoEncoder({
        output: chunk => { const bytes = new Uint8Array(chunk.byteLength); chunk.copyTo(bytes); own.packets.push({ bytes, wide: own.wide, high: own.high }); if (own.packets.length > 8) { own.packets.length = 0; own.whole = true; } },
        error: () => { own.state = 0; },
      });
      Object.assign(own, { rate, bits, most: [wide, high], last: 0 });
    } catch { own.state = 0; }
  };
  // For trials: a slope of colors that a white bar goes over.
  const made_up = () => {
    const sheet = document.createElement('canvas'); sheet.width = 1280; sheet.height = 720;
    const to = sheet.getContext('2d'), all = to.createImageData(1280, 720);
    for (let i = 0; i < 1280 * 720; i++) { all.data[4 * i] = i % 1280 / 5; all.data[4 * i + 1] = i / 1280 / 2.83; all.data[4 * i + 2] = 64; all.data[4 * i + 3] = 255; }
    const draw = () => { if (!showing) return; to.putImageData(all, 0, 0); to.fillStyle = '#fff'; to.fillRect(performance.now() / 10 % 1280, 0, 24, 720); setTimeout(draw, 30); };
    setTimeout(draw); return sheet.captureStream(30);
  };
  const next_showing = own => {
    const now = performance.now(), { video, encoder } = own;
    if (!video?.videoWidth || now - own.last < 1000 / own.rate - 3 || encoder.encodeQueueSize > 2) return;
    // The next size in steps of 16 that has the same shape.
    const less = Math.min(1, own.most[0] / video.videoWidth, own.most[1] / video.videoHeight), wide = Math.max(32, Math.floor(video.videoWidth * less / 16) * 16), high = Math.max(32, Math.floor(video.videoHeight * less / 16) * 16);
    if (wide !== own.wide || high !== own.high) {
      Object.assign(own, { wide, high, whole: true }); own.sheet = new OffscreenCanvas(wide, high).getContext('2d', { alpha: false });
      encoder.configure({ codec: h264, width: wide, height: high, bitrate: own.bits, framerate: own.rate, latencyMode: 'realtime', avc: { format: 'annexb' } });
    }
    own.last = now; own.sheet.drawImage(video, 0, 0, wide, high);
    const frame = new VideoFrame(own.sheet.canvas, { timestamp: Math.round(now * 1000) });
    encoder.encode(frame, { keyFrame: own.whole }); own.whole = false; frame.close();
  };

  let sleepers = [];
  const wake_sound = () => { const all = sleepers; sleepers = []; for (const go of all) go(); };

  return {
    face_open: () => { fit(); field.focus({ preventScroll: true }); },
    face_size: () => BigInt(canvas.width) << 32n | BigInt(canvas.height),
    face_scale: () => scale,
    face_shown: () => document.visibilityState === 'visible' ? 1 : 0,
    face_wait: waits(async until => {
      // A pad wakes nobody, so with one it is looked at in each frame.
      const has_pad = read_pads();
      if (told.length || until_ms(until) <= 0) { await new Promise(done => document.visibilityState === 'visible' ? requestAnimationFrame(done) : setTimeout(done)); return; }
      if (has_pad && document.visibilityState === 'visible') await Promise.race([news(until), new Promise(requestAnimationFrame)]); else await news(until);
    }),
    face_take: (to, room) => {
      const some = told.splice(0, room), bytes = new DataView(new ArrayBuffer(8 * some.length));
      some.forEach(([kind, code, value], i) => { bytes.setUint16(8 * i, kind, true); bytes.setUint16(8 * i + 2, code, true); bytes.setInt32(8 * i + 4, value, true); });
      program().view(to, 8 * some.length).set(new Uint8Array(bytes.buffer));
      return some.length;
    },
    face_hot: () => { const now = hot; hot = 0; return now; },
    face_whole: on => { const done = on ? document.documentElement.requestFullscreen?.() : document.fullscreenElement && document.exitFullscreen(); done?.catch?.(() => {}); },
    guest_name: (nth, to, room) => plays[nth] === undefined ? -1n : program().put(to, room, plays[nth]),
    guest_in: nth => {
      if (plays[nth] === undefined) return 0;
      frame = document.createElement('iframe');
      frame.src = `worlds/?play=${encodeURIComponent(plays[nth])}`; frame.allow = 'gamepad; autoplay; fullscreen'; frame.title = plays[nth];
      frame.style.cssText = 'position: fixed; border: 0; visibility: hidden; left: 0; top: 0; width: 320px; height: 200px;';
      frame.onload = () => frame?.contentWindow.addEventListener('keydown', takes, true);
      document.body.append(frame);
      return 1;
    },
    guest_out: () => { frame?.remove(); frame = null; field.focus({ preventScroll: true }); },
    guest_place: (x, y, w, h) => { const more = devicePixelRatio || 1; if (frame) Object.assign(frame.style, { visibility: w > 0 ? 'visible' : 'hidden', left: `${x / more}px`, top: `${y / more}px`, ...(w > 0 && { width: `${w / more}px`, height: `${h / more}px` }) }); },
    guest_fits: (w, h) => { const own = frame?.contentDocument?.getElementById('canvas'); return own && Math.abs(own.width - w) <= 1 && Math.abs(own.height - h) <= 1 ? 1 : 0; },
    guest_hands: to_world => { if (to_world && frame) { frame.focus(); frame.contentDocument?.getElementById('canvas')?.focus(); } else field.focus({ preventScroll: true }); },
    guest_has_hands: () => frame && document.activeElement === frame ? 1 : 0,
    guest_key: (command, place, on) => { if (on) chords.set(command, place); else chords.delete(command); },
    files_pick: () => { const ask = document.createElement('input'); ask.type = 'file'; ask.multiple = true; ask.onchange = () => give(ask.files).catch(() => {}); ask.click(); },
    files_take: (to, room) => {
      let count = 0;
      while (gifts.length) {
        const bytes = new TextEncoder().encode(`${gifts[0]}\0`);
        if (count + bytes.length > Number(room)) break;
        program().view(BigInt(to) + BigInt(count), bytes.length).set(bytes); count += bytes.length; gifts.shift();
      }
      return count;
    },
    picture_look: waits(async (path, count, to, wide, high) => {
      try {
        const image = await createImageBitmap(new Blob([files.get(text(path, count)).slice()]));
        const less = Math.min(1, wide / image.width, high / image.height), w = Math.max(1, Math.floor(image.width * less)), h = Math.max(1, Math.floor(image.height * less));
        const sheet = new OffscreenCanvas(w, h).getContext('2d'); sheet.imageSmoothingQuality = 'high'; sheet.drawImage(image, 0, 0, w, h); image.close();
        const all = sheet.getImageData(0, 0, w, h).data, out = program().view(to, 4 * w * h);
        for (let i = 0; i < all.length; i += 4) { out[i] = all[i + 2]; out[i + 1] = all[i + 1]; out[i + 2] = all[i]; out[i + 3] = all[i + 3]; }
        return BigInt(w) << 32n | BigInt(h);
      } catch { return 0n; }
    }),
    // It goes to the disk as bytes and is never opened here, whatever it is.
    file_save: (path, count) => {
      const own = text(path, count), bytes = files.get(own); if (!bytes) return;
      const url = URL.createObjectURL(new Blob([bytes.slice()], { type: 'application/octet-stream' })), link = document.createElement('a');
      link.href = url; link.download = own.slice(own.lastIndexOf('/') + 1); link.click(); setTimeout(() => URL.revokeObjectURL(url), 60000);
    },
    face_key: place => held.has(place) ? 1 : 0,
    face_show: (pixels, step, x, y, w, h) => {
      const from = program().view(BigInt(pixels) + BigInt(4 * step * y), 4 * step * h), to = paper.createImageData(w, h), out = new Uint32Array(to.data.buffer), all = new Uint32Array(from.buffer, from.byteOffset, step * h);
      for (let r = 0; r < h; r++) for (let c = 0, a = r * step + x, b = r * w; c < w; c++) { const v = all[a + c]; out[b + c] = 0xff000000 | (v & 0xff) << 16 | v & 0xff00 | v >>> 16 & 0xff; }
      paper.putImageData(to, x, y);
    },
    text_measure: (from, count, size, bold) => { face(size, bold); return BigInt(Math.min(Math.ceil(ink.measureText(text(from, count)).width) + 1, 4000)) << 32n | BigInt(Math.min(Math.ceil(size * 1.4), 250)); },
    text_draw: (from, count, size, bold, to, w, h) => {
      if (!w || !h) return 0;
      ink.clearRect(0, 0, w, h); face(size, bold); ink.fillText(text(from, count), 0, Math.round(size * 1.08));
      const all = ink.getImageData(0, 0, w, h).data, out = program().view(to, w * h);
      for (let i = 0; i < out.length; i++) out[i] = all[4 * i + 3];
      return 1;
    },
    text_caret: (from, count, at_byte, size, bold) => { face(size, bold); return Math.round(ink.measureText(bytes_to(text(from, count), at_byte)).width); },
    text_byte: (from, count, x, size, bold) => {
      face(size, bold);
      let front = '', best = 0, far = Math.abs(x);
      for (const one of text(from, count)) { front += one; const now = Math.abs(ink.measureText(front).width - x); if (now < far) { far = now; best = front.length; } }
      return BigInt(new TextEncoder().encode(text(from, count).slice(0, best)).length);
    },
    caret_put: (x, y) => { const more = devicePixelRatio || 1; field.style.left = `${x / more}px`; field.style.top = `${y / more}px`; },
    link_show: (from, count) => window.open(text(from, count), '_blank', 'noopener,noreferrer') === undefined ? 0 : 1,
    clip_put: (from, count) => { navigator.clipboard?.writeText(text(from, count)).catch(() => {}); },
    clip_get: waits(async (to, room) => { try { return program().put(to, room, await navigator.clipboard.readText()); } catch { return -1n; } }),
    zone: () => new Date().getTimezoneOffset(),

    sound_open: (mic, mic_count, speaker, speaker_count) => { open_sound(text(mic, mic_count), text(speaker, speaker_count)).catch(() => {}); },
    sound_close: () => { const own = sound; sound = undefined; came = []; own?.stream?.getTracks().forEach(track => track.stop()); own?.context.close(); },
    sound_wait: waits(async until => { if (came.length || sound?.wants) { await new Promise(done => setTimeout(done)); return; } await new Promise(done => { const timer = setTimeout(done, until_ms(until)); sleepers.push(() => { clearTimeout(timer); done(); }); }); }),
    sound_wants: () => sound?.wants ?? 0,
    sound_play: (left, right) => { if (!sound?.node) return; sound.wants--; const own = from => new Float32Array(program().view(from, 1920).slice().buffer); sound.node.port.postMessage([own(left), own(right)]); },
    sound_take: to => { const one = came.shift(); if (!one) return 0; program().view(to, 1920).set(new Uint8Array(one.buffer)); return 1; },
    show_can: () => typeof VideoEncoder !== 'undefined' && navigator.mediaDevices ? 1 : 0,
    show_begin: (source, wide, high, rate, bits) => { begin_showing(source, wide, high, rate, bits); },
    show_state: () => showing?.state ?? 0,
    show_end: () => { const own = showing; showing = null; own?.stream?.getTracks().forEach(track => track.stop()); if (own?.encoder && own.encoder.state !== 'closed') own.encoder.close(); },
    show_whole: () => { if (showing) showing.whole = true; },
    show_take: (watched, to, room, size) => {
      if (!showing?.encoder) return 0;
      if (!watched) { showing.packets.length = 0; showing.whole = true; return 0; }
      next_showing(showing);
      const one = showing.packets.shift();
      if (!one || one.bytes.length > Number(room)) return 0;
      program().view(to, one.bytes.length).set(one.bytes);
      const out = program().view(size, 8), sizes = new DataView(out.buffer, out.byteOffset, 8); sizes.setUint32(0, one.wide, true); sizes.setUint32(4, one.high, true);
      return one.bytes.length;
    },
    see_put: (from, count, whole) => {
      if (!seeing || seeing.decoder.state === 'closed') {
        if (!whole) return 0;
        const own = seeing = { last: null, time: 0 };
        own.decoder = new VideoDecoder({ output: frame => { own.last?.close(); own.last = frame; }, error: () => {} });
        own.decoder.configure({ codec: h264, optimizeForLatency: true });
      }
      try { seeing.decoder.decode(new EncodedVideoChunk({ type: whole ? 'key' : 'delta', timestamp: seeing.time += 1000, data: program().view(from, count).slice() })); return 1; } catch { return 0; }
    },
    see_picture: waits(async (to, step, rows, size) => {
      const frame = seeing?.last;
      if (!frame) return 0;
      seeing.last = null;
      const wide = frame.displayWidth, high = frame.displayHeight;
      try {
        if (wide > step || high > rows) return 0;
        const bytes = new Uint8Array(4 * wide * high);
        await frame.copyTo(bytes, { format: 'BGRA', layout: [{ offset: 0, stride: 4 * wide }], rect: { x: 0, y: 0, width: wide, height: high } });
        const out = program().view(to, 4 * step * high);
        for (let y = 0; y < high; y++) out.set(bytes.subarray(4 * wide * y, 4 * wide * (y + 1)), 4 * step * y);
        const at = program().view(size, 8), sizes = new DataView(at.buffer, at.byteOffset, 8); sizes.setUint32(0, wide, true); sizes.setUint32(4, high, true);
        return 1;
      } catch { return 0; } finally { frame.close(); }
    }),
    see_close: () => { const own = seeing; seeing = null; own?.last?.close(); if (own && own.decoder.state !== 'closed') own.decoder.close(); },
    sound_name: (is_mic, nth, to, room) => { const one = names[is_mic ? 'mic' : 'speaker'][nth]; return one ? program().put(to, room, one.label.slice(0, 60)) : -1n; },
  };
}

// Keeps the files of the program in this browser. What changed in one turn goes in one transaction, so all of it is there or
// none. If the browser takes it not, it is tried again every three seconds with what has changed since, and [tell] hears why.
// What cannot be read stops the page: with nothing in its memory the program would begin anew over it.
export async function keep(files, folder, tell) {
  // Two pages would write over each other's files.
  const is_alone = !navigator.locks || await new Promise(done => {
    navigator.locks.request('puck.voice', { ifAvailable: true }, lock => { done(lock !== null); return lock && new Promise(() => {}); }).catch(() => done(true));
  });
  if (!is_alone) throw new Error('it is open in another window or tab. Close that one first');
  const asks = request => new Promise((done, fails) => { request.onsuccess = () => done(request.result); request.onerror = () => fails(request.error); });
  const opens = indexedDB.open('puck.voice', 1);
  opens.onupgradeneeded = () => opens.result.createObjectStore('files');
  const base = await asks(opens), all = base.transaction('files').objectStore('files');
  const [keys, values] = await Promise.all([asks(all.getAllKeys()), asks(all.getAll())]);
  if (keys.length !== values.length) throw new Error('the browser gave only a part of it');
  keys.forEach((key, i) => files.put(key, values[i]));
  navigator.storage?.persist?.().catch(() => {});
  const waiting = new Map();
  let timer = 0;
  const write = () => {
    clearTimeout(timer); timer = 0;
    const now = [...waiting], fails = why => { tell(`What is new is not kept: ${why?.message ?? 'the browser does not say why'}. Do not close this until it works.`); timer ||= setTimeout(write, 3000); };
    try {
      const change = base.transaction('files', 'readwrite', { durability: 'strict' }), to = change.objectStore('files');
      for (const [path, bytes] of now) if (bytes) to.put(bytes, path); else to.delete(path);
      change.oncomplete = () => { for (const [path, bytes] of now) if (waiting.get(path) === bytes) waiting.delete(path); if (!waiting.size) tell(''); };
      change.onabort = () => fails(change.error);
    } catch (error) { fails(error); }
  };
  files.listeners.push(changed => {
    const own = changed.filter(([path]) => path.startsWith(folder) && !/\.[0-9a-f]{16}$/.test(path));
    if (!own.length) return;
    for (const [path, bytes] of own) waiting.set(path, bytes);
    write();
  });
}
