// Shows a program that `tools/interfaces` made for a `<canvas>`. The program does all layout and painting itself.
//
// The canvas contains the page itself as invisible elements. Screen readers read and operate these elements, and the
// Tab key moves through them. The program is therefore a live page (`interface.js`) that also draws.
import { open, parts } from './interface.js';

const keys = {
  Tab: 1, Enter: 2, ' ': 4, Escape: 8, ArrowLeft: 16, ArrowRight: 32, ArrowUp: 64, ArrowDown: 128, Home: 256, End: 512,
  PageUp: 1024, PageDown: 2048, Backspace: 4096, Delete: 8192,
};
for (let n = 0; n < 12; n += 1) keys[`F${n + 1}`] = 2 ** (20 + n);
const shift = 16384, all = 32768, copy = 65536, cut = 131072;
// The offset of the text in `Told`, the size of `Told`, and the largest number of pixels, the same as in the program. A
// picture is drawn at a higher resolution than CSS pixels only up to [sharp] pixels.
const text = 48, told = 4096, most = 8294400, sharp = 4194304;
const draw = 11, key = 7;
// The offsets of the areas that a picture changed and of the part positions, behind the capacity for these
// (`Drawings.Areas`).
const areas = 8, positions = 12 + 16 * 8;

// Starts [module] on [canvas]. Returns the result of `open` with two more functions: `paint()`, and `places(wide,
// high)`, which returns the left edge, top, width and height of each part in a window of that size, in the order of the
// view. [follow] opens a link.
export async function show(module, canvas, follow = link => { if (link) location.href = link; }, blank = {}) {
  const dark = matchMedia('(prefers-color-scheme: dark)');
  const still = matchMedia('(prefers-reduced-motion: reduce)'), coarse = matchMedia('(pointer: coarse)');
  const context = canvas.getContext('2d', { alpha: false });
  const given = { x: 0, y: 0, pointer: 0, wheel: 0, keys: 0, typed: '', focused: 0 };
  let waits = false, copied = null, where = 0, page = null, moves = false;

  // Returns the element at a path of child numbers in the memory of the program.
  const element_of = (bytes, from, count) => {
    const all = bytes(from, 4n * count), way = new DataView(all.buffer, all.byteOffset, all.byteLength);
    let one = page.root;
    for (let k = 0; k < Number(count); k += 1) {
      one = parts(one)[way.getUint32(4 * k, true)];
    }
    return one;
  };
  page = await open(module, canvas, blank, {
    changed: ask,
    placed: places => { where = places; },
    imports: bytes => {
      const text = (from, count) => new TextDecoder().decode(bytes(from, count));
      return {
        follow: (from, count) => follow(text(from, count)),
        copy: (from, count) => { copied = text(from, count); },
        pick: (from, count) => element_of(bytes, from, count).click(),
        focus: (from, count) => {
          moves = true;
          element_of(bytes, from, count).focus({ preventScroll: true });
          moves = false;
        },
      };
    },
  });

  const data = () => new DataView(page.memory.buffer);
  // What the user has chosen for all pages, as `Viewports.Media` has it. The page around can decide the colors itself.
  const media = () => {
    const scheme = getComputedStyle(canvas).colorScheme;
    const is_dark = scheme === 'dark' || (dark.matches && scheme !== 'light');
    return (is_dark ? 2 : 1) | (still.matches ? 4 : 0) | (coarse.matches ? 8 : 0);
  };

  // Runs the program for a window of this size. With a scale of 0 it only computes positions.
  function tell(wide, high, scale, given) {
    const room = new Uint8Array(page.memory.buffer, page.state + text, told - text);
    const { written } = new TextEncoder().encodeInto(given.typed ?? '', room);
    const holder = given.focused === 1 ? canvas.getRootNode().activeElement : null;
    const numbers = [wide, high, scale, performance.now(), given.x * 64, given.y * 64, given.pointer, given.wheel, given.keys,
      media(), holder && !holder.matches(':focus-visible') ? 3 : given.focused, written];
    numbers.forEach((value, k) => data().setInt32(page.state + 4 * k, value ?? 0, true));
    const focused = holder && page.way_to(holder);
    return page.ask(draw, focused ?? []);
  }
  // Returns the size of the window for which the program draws. If the canvas has more pixels than the program can
  // draw, the picture is smaller and the browser enlarges it.
  function size() {
    const wide = Math.max(1, canvas.clientWidth), high = Math.max(1, canvas.clientHeight);
    const by = Math.min(1, Math.sqrt(most / (wide * high)), 16384 / Math.max(wide, high));
    return [Math.max(1, Math.floor(wide * by)), Math.max(1, Math.floor(high * by))];
  }
  // Passes the input since the last call to the program.
  function take(scale) {
    const now = { ...given };
    // The position of the pointer and whether it is present persist. Everything else is reported once.
    Object.assign(given, { pointer: given.pointer & 1, wheel: 0, keys: 0, typed: '', focused: 0 });
    return tell(...size(), scale, now);
  }
  // Draws, and returns whether the input since the last call had an effect.
  function paint() {
    waits = false;
    if (!page) return false;
    const [wide, high] = size();
    let scale = Math.min(4, Math.ceil(devicePixelRatio));
    while (scale > 1 && wide * high * scale * scale > sharp) scale -= 1;
    const says = take(scale);
    // Setting the size clears the canvas, even to the same one.
    if (canvas.width !== wide * scale) canvas.width = wide * scale;
    if (canvas.height !== high * scale) canvas.height = high * scale;
    const told = data(), number = at => told.getUint32(where + at, true);
    put(Array.from({ length: number(areas) }, (_, n) => [0, 4, 8, 12].map(k => number(areas + 4 + 16 * n + k))));
    if (says & 1) ask();
    return (says & 4) !== 0;
  }
  // Copies these areas of the picture to the canvas. Each is given by its left, top, right and bottom edge.
  function put(all) {
    if (all.length === 0) return;
    // The pixels follow the part positions, which have a fixed capacity.
    const from = where + positions + 16 * data().getUint32(where, true);
    const pixels = new Uint8ClampedArray(page.memory.buffer, from, 4 * canvas.width * canvas.height);
    const picture = new ImageData(pixels, canvas.width);
    for (const [left, top, past, below] of all) context.putImageData(picture, 0, 0, left, top, past - left, below - top);
  }
  // The browser can drop what a canvas in the background shows.
  canvas.addEventListener('contextrestored', () => put([[0, 0, canvas.width, canvas.height]]));
  function ask() { if (!waits) { waits = true; requestAnimationFrame(paint); } }
  const at = event => {
    const box = canvas.getBoundingClientRect();
    // The canvas can be scaled, for example by a CSS transform.
    const [wide, high] = size();
    given.x = (event.clientX - box.left) * wide / box.width;
    given.y = (event.clientY - box.top) * high / box.height;
  };
  // The mouse rests where it has stayed for a moment.
  let resting = 0;
  const rests = () => { given.pointer |= 33; ask(); };
  canvas.addEventListener('pointermove', event => {
    at(event); given.pointer |= 1; ask();
    clearTimeout(resting);
    if (event.pointerType === 'mouse') resting = setTimeout(rests, 300);
  });
  canvas.addEventListener('pointerleave', () => { clearTimeout(resting); given.pointer = 0; ask(); });
  // What can be done with a part. Shift always leads to the menu of the browser. The key for it has no place.
  canvas.addEventListener('contextmenu', event => {
    if (event.shiftKey) return;
    if (event.button === 2 && (event.clientX || event.clientY)) { at(event); given.pointer = 17; } else { given.keys |= 1 << 18; }
    if (paint()) event.preventDefault();
  });
  canvas.addEventListener('pointerdown', event => {
    if (event.button) return;
    at(event); given.pointer = 3;
    canvas.setPointerCapture(event.pointerId);
    paint();
  });
  canvas.addEventListener('pointerup', event => {
    if (event.button) return;
    at(event);
    given.pointer = 5;
    paint();
  });
  canvas.addEventListener('pointercancel', () => { given.pointer = 8; paint(); });
  // The program decides which part has the focus. A press outside all parts removes it.
  canvas.addEventListener('mousedown', event => event.preventDefault());
  canvas.addEventListener('wheel', event => {
    at(event);
    given.pointer |= 1;
    given.wheel -= Math.round(event.deltaY);
    // If nothing in the canvas scrolls, let the surrounding page scroll.
    if (take(0) & 4) event.preventDefault();
    ask();
  }, { passive: false });
  canvas.addEventListener('focusin', () => { if (!moves) { given.focused = 1; ask(); } });
  canvas.addEventListener('focusout', event => { if (!moves && !canvas.contains(event.relatedTarget)) { given.focused = 2; ask(); } });
  let leaves = false;
  canvas.addEventListener('keydown', event => {
    const name = event.key;
    if (event.isComposing || event.altKey) return;
    if (name === 'Escape') leaves = true;
    // The browser moves the focus between the parts and out of the canvas, unless Tab inserts spaces.
    if (name === 'Tab') {
      const way = page.way_to(event.target);
      if (event.shiftKey || leaves || !way || page.ask(key, way, '', 3) !== 2) { leaves = false; return; }
    }
    if (event.ctrlKey || event.metaKey) { if (name !== 'a') return; given.keys |= all; }
    else if (name === ' ') { given.keys |= keys[' ']; given.typed += ' '; }
    else if (keys[name]) given.keys |= keys[name] | (event.shiftKey ? shift : 0);
    else if ([...name].length === 1) given.typed += name;
    else return;
    // Leave a function key to the browser if nothing here handles it.
    if (paint() || !/^F\d/.test(name)) event.preventDefault();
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
  canvas.addEventListener('paste', event => {
    given.typed += event.clipboardData.getData('text');
    event.preventDefault();
    paint();
  });
  new ResizeObserver(ask).observe(canvas);
  for (const one of [dark, still, coarse]) one.addEventListener('change', ask);
  paint();
  return {
    ...page,
    get root() { return page.root; },
    paint,
    places(wide = canvas.clientWidth, high = canvas.clientHeight) {
      tell(wide, high, 0, {});
      return Array.from({ length: data().getUint32(where + 4, true) }, (_, i) =>
        [0, 4, 8, 12].map(k => data().getInt32(where + positions + 16 * i + k, true) / 64));
    },
  };
}
