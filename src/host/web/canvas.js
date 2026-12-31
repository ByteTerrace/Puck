// Shows a program that `tools/interfaces` made for a `<canvas>`, and tells it what somebody does there. The program lays
// out and paints all by itself. A page made of HTML is what a reader of screens understands, so take that one if you can.
import { load, tell_of } from './interface.js';

const keys = {
  Tab: 1, Enter: 2, ' ': 4, Escape: 8, ArrowLeft: 16, ArrowRight: 32, ArrowUp: 64, ArrowDown: 128, Home: 256, End: 512,
  PageUp: 1024, PageDown: 2048, Backspace: 4096, Delete: 8192,
};
for (let n = 0; n < 12; n += 1) keys[`F${n + 1}`] = 2 ** (20 + n);
const shift = 16384, all = 32768, copy = 65536, cut = 131072;
// Where the numbers of `Told` end, all of it, and the most pixels, as the program has them.
const text = 44, told = 4096, most = 4194304;

// Starts [module] on [canvas], and returns how to ask where its parts are in a window of some size: the left edge, the
// top, the width and the height of each, in the order of the view.
export async function show(module, canvas, follow = link => { location.href = link; }, blank = {}) {
  let copied = null;
  const { run, memory, state } = await load(module, bytes => {
    const text = (from, count) => new TextDecoder().decode(bytes(from, count));
    return {
      ui: {
        follow: (from, count) => follow(text(from, count)),
        copy: (from, count) => { copied = text(from, count); },
        tell(from, count) {
          const said = JSON.parse(text(from, count));
          queueMicrotask(() => tell_of(said, canvas, blank));
        },
      },
    };
  });
  const dark = matchMedia('(prefers-color-scheme: dark)');
  const context = canvas.getContext('2d', { alpha: false });
  const given = { x: 0, y: 0, pointer: 0, wheel: 0, keys: 0, typed: '' };
  let waits = false;

  const data = () => new DataView(memory.buffer, state);
  const is_dark = () => {
    const scheme = getComputedStyle(canvas).colorScheme;
    return scheme === 'dark' || (dark.matches && scheme !== 'light');
  };

  // Runs the program for a window of this size. With a scale of 0 it only finds the places.
  function tell(wide, high, scale, given) {
    const { written } = new TextEncoder().encodeInto(given.typed ?? '', new Uint8Array(memory.buffer, state + text, told - text));
    [wide, high, scale, performance.now(), given.x * 64, given.y * 64, given.pointer, given.wheel, given.keys, is_dark(), written]
      .forEach((value, k) => data().setInt32(4 * k, value, true));
    return run();
  }
  function paint() {
    waits = false;
    const wide = Math.max(1, canvas.clientWidth), high = Math.max(1, canvas.clientHeight);
    let scale = Math.min(4, Math.ceil(devicePixelRatio));
    while (scale > 1 && wide * high * scale * scale > most) scale -= 1;
    const says = tell(wide, high, scale, given);
    // The pointer stays where it is. All else has been told.
    Object.assign(given, { pointer: given.pointer & 1, wheel: 0, keys: 0, typed: '' });
    canvas.width = wide * scale;
    canvas.height = high * scale;
    // Behind the places, for as many parts as there is room for.
    const from = state + told + 8 + 16 * data().getUint32(told, true);
    const pixels = new Uint8ClampedArray(memory.buffer, from, 4 * canvas.width * canvas.height);
    context.putImageData(new ImageData(pixels, canvas.width), 0, 0);
    if (says & 1) ask();
  }
  function ask() { if (!waits) { waits = true; requestAnimationFrame(paint); } }
  const at = event => {
    const box = canvas.getBoundingClientRect();
    // Somebody may have made the canvas larger or smaller as a whole.
    given.x = (event.clientX - box.left) * canvas.clientWidth / box.width;
    given.y = (event.clientY - box.top) * canvas.clientHeight / box.height;
  };
  canvas.tabIndex = 0;
  canvas.addEventListener('pointermove', event => { at(event); given.pointer |= 1; ask(); });
  canvas.addEventListener('pointerleave', () => { given.pointer = 0; ask(); });
  canvas.addEventListener('pointerdown', event => { at(event); given.pointer = 3; canvas.setPointerCapture(event.pointerId); paint(); });
  canvas.addEventListener('pointerup', event => { at(event); given.pointer = 5; paint(); });
  canvas.addEventListener('wheel', event => { event.preventDefault(); given.wheel -= Math.round(event.deltaY); ask(); }, { passive: false });
  canvas.addEventListener('keydown', event => {
    const { key } = event;
    if (event.ctrlKey || event.metaKey) { if (key !== 'a') return; given.keys |= all; }
    else if (key === ' ') { given.keys |= keys[' ']; given.typed += ' '; }
    else if (keys[key]) given.keys |= keys[key] | (event.shiftKey ? shift : 0);
    else if (key.length === 1 || [...key].length === 1) given.typed += key;
    else return;
    event.preventDefault();
    paint();
  });
  for (const [name, key] of [['copy', copy], ['cut', cut]]) {
    canvas.addEventListener(name, event => {
      given.keys |= key;
      copied = null;
      paint();
      if (copied === null) return;
      event.clipboardData.setData('text/plain', copied);
      event.preventDefault();
    });
  }
  canvas.addEventListener('paste', event => { given.typed += event.clipboardData.getData('text'); paint(); });
  new ResizeObserver(ask).observe(canvas);
  dark.addEventListener('change', ask);
  paint();
  return {
    paint,
    places(wide = canvas.clientWidth, high = canvas.clientHeight) {
      tell(wide, high, 0, {});
      return Array.from({ length: data().getUint32(told + 4, true) }, (_, i) =>
        [0, 4, 8, 12].map(k => data().getInt32(told + 8 + 16 * i + k, true) / 64));
    },
  };
}
