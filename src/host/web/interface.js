// Runs the program of a page that `HtmlTexts` wrote: reports user actions to it and applies the steps that it returns
// (`Patches`). The page is visible and readable before this script and the program arrive.

// The child parts of each element of an interface, in the numbering of its program. Elements that others insert later,
// such as a browser extension, are not included, nor is the content that the page puts into a `place`.
const kin = new WeakMap();
const holder = document.createElement('template');
// A page with Trusted Types can allow this policy by its name.
const policy = globalThis.trustedTypes?.createPolicy('puck', { createHTML: text => text });
// `LivePages.Act`, and the browser events for some of them.
const acts = { press: 1, write: 2, turn: 3, send: 4, given: 5, begin: 6, key: 7, close: 8, answer: 9, hear: 10, draw: 11,
  select: 12, scroll: 13, point: 14, follow: 15, compose: 16, add: 17, copy: 18, hit: 19, options: 20, open: 21,
  drag: 22, twice: 23 };
const events = { click: acts.press, input: acts.write, change: acts.turn, submit: acts.send };
// `Parts.Key`, by the key names of the browser.
const keys = ['', 'Enter', 'Escape', 'Tab', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'PageUp', 'PageDown', 'Home', 'End',
  ...Array.from({ length: 12 }, (_, n) => `F${n + 1}`)];
// `Parts.Held`.
const held = { command: 1, shift: 2, alt: 4, control: 8 };
// The characters of keys whose own are not ASCII, as on a Russian keyboard, by where the keys are.
const places = { Space: ' ', Minus: '-', Equal: '=', BracketLeft: '[', BracketRight: ']', Backslash: '\\', Semicolon: ';', Quote: "'",
  Backquote: '`', Comma: ',', Period: '.', Slash: '/' };
const is_mac = /^(Mac|iP)/.test(navigator.platform ?? '');
// The messages for `Patches.Wrong`.
const wrongs = ['',
  'the view has more parts or more text than its `Parts.Ui` has room for, so the page stays as it was',
  'the view has more than one part on the outside, so the page stays as it was',
  'a part of the view stands in one that cannot hold it, so the page stays as it was',
  'more was asked for at once than there is room for, so some of it never comes'];
// The byte offsets of the members of `LivePages.Told`, and the maximum nesting depth of parts (`Parts.deepest`).
const deepest = 32, way_at = 8, many_at = way_at + 4 * deepest, most_at = many_at + 4,
  anchor_at = most_at + 4, caret_at = anchor_at + 4, value_at = caret_at + 4;
// The field in which an input method is composing a word. Nothing else may write to it until then.
let composing = null;

function made(html) {
  holder.innerHTML = policy ? policy.createHTML(html) : html;
  return holder.content;
}

// Returns the child parts of [element] in the order of the view.
export const parts = element => kin.get(element) ?? [];
// Records the child parts of [element] and of all its descendants.
function adopt(element) {
  let all = [];
  if (/^(P|LABEL)$/.test(element.tagName)) {
    // In these elements, text nodes count as parts too. A comment ends each text part, because such a part can be empty
    // or next to another one.
    let is_open = false;
    for (const one of [...element.childNodes]) {
      if (one.nodeType === Node.COMMENT_NODE) {
        if (!is_open) all.push(element.insertBefore(document.createTextNode(''), one));
        one.remove();
      } else {
        all.push(one);
      }
      is_open = one.nodeType === Node.TEXT_NODE;
    }
  } else if (element.children && !(element.tagName === 'DIV' && element.id)) {
    all = [...element.children];
  }
  kin.set(element, all);
  if (element.tagName === 'DETAILS') unfolded.set(element, element.open);
  set_on_grid(element);
  all.forEach(adopt);
  return element;
}

const focused = of => of.getRootNode().activeElement;

// Sets the attributes of [element] to those of [other]. State that the user changed is replaced only if the program
// changed it too, as [flags] states: 1 for the value, 2 for checked, selected or open.
function dress(element, other, flags) {
  const is_typed = element.tagName === 'INPUT' && !/^(checkbox|radio|file)$/.test(element.type);
  const is_state = name => /^(checked|selected|open)$/.test(name) || (is_typed && name === 'value');
  for (const name of element.getAttributeNames()) {
    if (!other.hasAttribute(name) && !is_state(name) && !/^(data-had$|style$|id$|aria-(controls|activedescendant|autocomplete)$)/.test(name)) element.removeAttribute(name);
  }
  for (const { name, value } of other.attributes) {
    if (!is_state(name) && element.getAttribute(name) !== value) element.setAttribute(name, value);
  }
  if (flags & 2) {
    if (element.tagName === 'OPTION') element.selected = other.selected;
    if (element.tagName === 'DETAILS') { element.open = other.open; unfolded.set(element, other.open); }
    if ('checked' in element) element.checked = other.checked;
  }
  if (is_typed && flags & 1) write(element, other.value);
  set_on_grid(element);
}
// Whether the program knows that details are open.
const unfolded = new WeakMap();
// Gives a part its place on the grid of characters (`Parts.Cells`), or takes it away. A policy for the page can forbid
// styles in HTML but not these.
export function set_on_grid(element) {
  cut_out(element);
  if (element.dataset?.tells?.includes('hit')) element.style.cursor = 'pointer';
  else if (element.style?.cursor === 'pointer') element.style.cursor = '';
  // A finger that drags it does not scroll.
  if (element.dataset?.tells?.includes('drag')) element.style.touchAction = 'none';
  else if (element.style?.touchAction) element.style.touchAction = '';
  const said = element.dataset?.at ?? '';
  if (said === (grids.get(element) ?? '')) return;
  grids.set(element, said);
  const [placed, column, line, columns, lines, per = 1] = said.split(' '), style = element.style;
  const across = count => `calc(${count / per} * var(--cell-wide, 1ch))`, down = count => `calc(${count / per} * var(--cell-high, 1lh))`;
  // Only a box with `Styles.Flow.shares` has a use for these.
  const far = (from, size) => `calc(${size}%${Number(from) + Number(size) < 100 ? ' - 1px' : ''})`;
  for (const [name, text] of [['left', `${column}%`], ['top', `${line}%`], ['wide', far(column, columns)], ['high', far(line, lines)],
    ['by', `${columns === '0' ? '-50%' : 0} ${lines === '0' ? '-50%' : 0}`]]) {
    if (placed === 'share') style.setProperty(`--at-${name}`, text); else style.removeProperty(`--at-${name}`);
  }
  const is_over = placed === 'at' || placed === 'above';
  style.position = is_over ? 'absolute' : '';
  style.left = is_over ? across(column) : '';
  style.top = is_over ? down(line) : '';
  style.translate = placed === 'above' ? '0 -100%' : '';
  for (const [name, size] of [['width', across(columns)], ['height', down(lines)]]) {
    const is_some = is_over && !/\(0 /.test(size);
    style[name] = is_some ? size : '';
    style[`min-${name}`] = placed === 'large' ? size : is_some ? '0' : '';
  }
}
const grids = new WeakMap();
// Cuts a part down to its rectangles on the grid (`Parts.shape_by`). The browser takes only pixels there, so this comes
// again when the cells change.
function cut_out(element) {
  const said = element.dataset?.shape, box = said && element.parentElement?.closest('[data-tells~=scroll]');
  if (!box) { if (said === undefined && shapes.delete(element)) element.style.clipPath = ''; return; }
  const [wide, high] = ['wide', 'high'].map(name => parseFloat(box.style.getPropertyValue(`--cell-${name}`)) / (element.dataset.at?.split(' ')[5] ?? 1));
  const now = `${wide} ${high} ${said}`;
  if (!wide || shapes.get(element) === now) return;
  shapes.set(element, now);
  const all = said.split(' ').map(Number), path = [], put = number => Math.round(number * 100) / 100;
  for (let k = 0; k < all.length; k += 4) path.push(`M${put(all[k] * wide)} ${put(all[k + 1] * high)}h${put(all[k + 2] * wide)}v${put(all[k + 3] * high)}h${-put(all[k + 2] * wide)}z`);
  element.style.clipPath = `path("${path.join('')}")`;
}
const shapes = new WeakMap();
function write(field, value) {
  if (field.value === value || field === composing) return;
  // Keep the caret where it was, limited to the length of the new text.
  const at = focused(field) === field && typeof field.selectionStart === 'number' ? [field.selectionStart, field.selectionEnd] : null;
  field.value = value;
  if (at) field.setSelectionRange(...at.map(one => Math.min(one, value.length)));
}

// Returns where the selection of a field starts and where its caret is.
const ends_of = field => {
  const ends = [field.selectionStart ?? 0, field.selectionEnd ?? 0];
  return field.selectionDirection === 'backward' ? ends.reverse() : ends;
};
// What the program knows of the selection in each field.
const told_at = new WeakMap();
function set_selection(field, anchor, caret) {
  const [from, to] = ends_of(field);
  if (from !== anchor || to !== caret) {
    field.setSelectionRange(Math.min(anchor, caret), Math.max(anchor, caret), caret < anchor ? 'backward' : 'forward');
  }
}

// Returns the parts under [root] that match a selector.
const own = (root, selector) => [...root.querySelectorAll(selector)].filter(one => kin.has(one));

// Applies [steps] to [top], the root part inside [root], and returns the resulting root part.
function apply(root, top, steps, is_drawn = false) {
  if (steps.length === 0) return top;
  // A log keeps its last line in view unless the user scrolled up.
  const left = new Set(own(root, '[role=log]').filter(log => log.scrollHeight - log.scrollTop - log.clientHeight > 8));
  const had = focused(root);
  const now = walk(root, top, steps);
  // A browser removes the focus from an element that is moved.
  if (had && kin.has(had) && focused(root) !== had && root.contains(had)) had.focus({ preventScroll: true });
  settle(root, left, is_drawn);
  return now;
}

// Where the pointer was when the user asked what can be done with a part, and the menus that came of it.
let asked_at = null;
const hung = new WeakMap();
// Puts a menu under the part before it, or over that where there is no room. One that was asked for at a place stands
// there, and one that covers that part has its middle there.
function hang(menu) {
  if (!hung.has(menu)) hung.set(menu, asked_at);
  const place = hung.get(menu);
  const by = place ?? menu.previousElementSibling?.getBoundingClientRect(), edge = 8, covers = !place && 'covers' in menu.dataset, gap = place ? 0 : 4;
  if (!by) return;
  const { width, height } = menu.getBoundingClientRect();
  const top = covers ? by.top : by.bottom + gap + height + edge <= innerHeight || by.top - gap - height < edge ? by.bottom + gap : by.top - gap - height;
  const within = (at, most) => Math.max(edge, Math.min(at, most - edge)) + 'px';
  Object.assign(menu.style, { margin: 0, inset: 'auto', left: within(covers ? (by.left + by.right - width) / 2 : by.left, innerWidth - width), top: within(top, innerHeight - height) });
}

// Updates what only the browser controls for the current parts: open dialogs, scrolled logs and the initial focus.
function settle(root, left = new Set(), is_drawn = false) {
  const dialogs = own(root, 'dialog');
  for (const dialog of dialogs) if (!dialog.open) { if (is_drawn) dialog.show(); else dialog.showModal(); }
  for (const dialog of dialogs) if ('beside' in dialog.dataset && !is_drawn) hang(dialog);
  if (is_drawn) {
    // The dialog of a drawn target is invisible and must not block the pointer, so it is not modal. Everything outside
    // it becomes inert instead.
    const dialog = dialogs.at(-1);
    for (const one of dialog?.parentNode.children ?? root.querySelectorAll('[inert]')) one.inert = Boolean(dialog) && one !== dialog;
  }
  for (const log of own(root, '[role=log]')) if (!left.has(log)) log.scrollTop = log.scrollHeight;
  // What the program shows or gives the focus by a number that it has not used before.
  for (const [name, act] of [['focuses', one => one.focus({ preventScroll: true })],
    ['shows', one => one.scrollIntoView({ block: 'nearest', inline: 'nearest' })]]) {
    for (const one of own(root, `[data-${name}]`)) {
      const nth = one.dataset[name], had = numbers.get(one) ?? {};
      if (had[name] === nth) continue;
      numbers.set(one, { ...had, [name]: nth });
      act(one);
    }
  }
  offer(root);
  const first = own(root, '[autofocus]:not([data-had])')[0];
  if (first) {
    first.dataset.had = '';
    first.focus();
  }
}

const numbers = new WeakMap();

// Moves the focus by the arrow keys through the rows of the part around it that `Parts.walk_by_arrows` names, and
// returns whether the key was for that. `Gestures.walk` does the same for a drawn page.
const arrows = ['ArrowDown', 'ArrowUp', 'ArrowRight', 'ArrowLeft', 'Home', 'End'];
function walk_rows(event, element) {
  const { key } = event;
  if (!arrows.includes(key) || event.shiftKey || event.ctrlKey || event.altKey || event.metaKey) return false;
  const box = element.closest('[data-walks]');
  if (!box || element.matches('textarea, select, [type=range], [type=number]')) return false;
  if (element.matches('input:not([type=checkbox], [type=radio], [type=file])') && key !== 'ArrowDown' && key !== 'ArrowUp') return false;
  const rows = [...box.querySelectorAll('button:enabled, a[href], summary, input:enabled, select:enabled')]
    .filter(one => one.checkVisibility()).map(one => ({ one, at: one.getBoundingClientRect() }));
  const is_title = element.tagName === 'SUMMARY', fold = element.closest('details');
  let way = key;
  if (key === 'ArrowLeft' || key === 'ArrowRight') {
    if (is_title && fold.open === (key === 'ArrowLeft')) { element.click(); return true; }
    if (is_title && key === 'ArrowRight') way = 'ArrowDown';
    const around = is_title ? fold.parentElement.closest('details') : fold;
    if (key === 'ArrowLeft' && around && box.contains(around)) { around.firstElementChild.focus(); return true; }
  }
  const here = rows.find(({ one }) => one === element)?.at, others = rows.filter(({ one }) => one !== element);
  const in_row = (a, b) => { const middle = (b.top + b.bottom) / 2; return middle >= a.top && middle < a.bottom; };
  const beside = (a, b) => in_row(a, b) || in_row(b, a);
  const fits = ({ at }) => !here || way === 'Home' || way === 'End' ||
    (way === 'ArrowDown' ? at.top >= here.top && !beside(here, at) : way === 'ArrowUp' ? at.top <= here.top && !beside(here, at)
      : way === 'ArrowRight' ? in_row(here, at) && at.left >= here.right : in_row(here, at) && at.right <= here.left);
  // Of two in one row the left one comes first, but for a key that goes along the row.
  const nearest = (all, goes) => all.reduce((last, one) => {
    if (!last) return one;
    if (goes === 'ArrowRight') return one.at.left < last.at.left ? one : last;
    if (goes === 'ArrowLeft') return one.at.right > last.at.right ? one : last;
    if (beside(last.at, one.at)) return one.at.left < last.at.left ? one : last;
    return one.at.top < last.at.top === (goes === 'ArrowDown' || goes === 'Home') ? one : last;
  }, null);
  let to = nearest(others.filter(fits), way);
  // A menu goes round.
  if (!to && 'beside' in box.dataset && /^Arrow(Down|Up)$/.test(way)) to = nearest(others, way === 'ArrowDown' ? 'Home' : 'End');
  to?.one.focus();
  return true;
}

// Has a screen reader read the chosen one of the offers while the focus stays in the field.
let offered = 0;
function offer(root) {
  const list = own(root, '[role=listbox]').at(-1), field = focused(root);
  const names = ['aria-controls', 'aria-activedescendant', 'aria-autocomplete'];
  for (const one of own(root, '[aria-activedescendant]')) if (one !== field || !list) for (const name of names) one.removeAttribute(name);
  if (!list || !/^(INPUT|TEXTAREA)$/.test(field?.tagName)) return;
  const chosen = list.querySelector('[aria-selected=true]');
  for (const one of [list, chosen]) if (one && !one.id) one.id = `offer-${offered += 1}`;
  [list.id, chosen?.id ?? '', 'list'].forEach((value, k) => {
    if (field.getAttribute(names[k]) !== value) field.setAttribute(names[k], value);
  });
  // A positioned panel can be the offset parent of both the list and its rows.
  // Measure from the list's own viewport so only the list scrolls.
  if (chosen) {
    const top = chosen.getBoundingClientRect().top - list.getBoundingClientRect().top - list.clientTop;
    const bottom = top + chosen.offsetHeight - list.clientHeight;
    if (top < 0 || bottom > 0) list.scrollTop += Math.min(top, Math.max(0, bottom));
  }
}

function walk(root, top, steps) {
  const text = new TextDecoder();
  const around = [];
  let at = 0, here = top;
  const number = () => {
    let sum = 0, by = 1, byte;
    do { byte = steps[at++]; sum += (byte & 127) * by; by *= 128; } while (byte > 127);
    return sum;
  };
  const take = count => text.decode(steps.subarray(at, at += count));
  // A template cannot contain a `body` tag. The body itself is never replaced, only its attributes change.
  const html = () => made(take(new DataView(steps.buffer, steps.byteOffset + at, 4).getUint32((at += 4, 0), true)).replace(/^<body/, '<div'));
  const put = (one, next) => here.insertBefore(one, next?.parentNode === here ? next : null);
  // Closing a dialog returns the focus to where it was before.
  const close = one => { for (const dialog of [one, ...one.querySelectorAll?.('dialog') ?? []]) if (dialog.open && dialog.close) dialog.close(); };
  while (at < steps.length) {
    switch (steps[at++]) {
      case 1: around.push(here); here = parts(here)[number()]; break;
      case 2: here = around.pop(); break;
      case 3: {
        const said = take(number());
        if (here.tagName === 'TEXTAREA') write(here, said); else here.textContent = said;
        break;
      }
      case 4: { const flags = steps[at++]; dress(here, html().firstElementChild, flags); break; }
      case 5: {
        const all = parts(here), nth = number(), first = html().firstChild;
        const one = !first || first.nodeType === Node.COMMENT_NODE ? document.createTextNode('') : first;
        put(adopt(one), all[nth]);
        all.splice(nth, 0, one);
        break;
      }
      case 6: {
        const [one] = parts(here).splice(number(), 1);
        close(one);
        one.remove();
        break;
      }
      case 7: {
        const all = parts(here), from = number(), next = all[number()], [one] = all.splice(from, 1);
        all.splice(all.indexOf(next), 0, one);
        // `moveBefore` keeps the state of an element where it is supported, for example a playing video.
        if (here.moveBefore && one.parentNode === here && here.isConnected) here.moveBefore(one, next.parentNode === here ? next : null);
        else put(one, next);
        break;
      }
      case 8: {
        // An empty interface leaves a hidden element as a placeholder.
        const one = adopt(html().firstElementChild ?? Object.assign(document.createElement('div'), { hidden: true }));
        if (top) { close(top); top.replaceWith(one); } else root.append(one);
        here = top = one;
        break;
      }
      case 10: {
        const anchor = number(), caret = number();
        if (here === composing) break;
        set_selection(here, anchor, caret);
        told_at.set(here, ends_of(here));
        break;
      }
      case 9: console.error(`the interface: ${wrongs[number()]}`); break;
    }
  }
  return top;
}

// Creates the memory of the program [module] and starts the program. [imports] provides its additional imports and
// receives a function that returns the bytes at an address. Returns a function that calls the program, its memory, and
// the address of its state.
export async function load(module, imports) {
  const unit = 65536;
  const head = new DataView(WebAssembly.Module.customSections(module, 'puck')[0]);
  const [bytes, places, stack] = [0, 4, 8].map(at => head.getUint32(at, true));
  const constant = value => new WebAssembly.Global({ value: 'i64' }, BigInt(value));
  const up = count => Math.ceil(count / unit) * unit;
  const base = up(2 * unit + stack), state = up(base + bytes);
  const memory = new WebAssembly.Memory({ address: 'i64', initial: BigInt(state / unit), maximum: 65536n });
  const table = new WebAssembly.Table({ element: 'anyfunc', address: 'i64', initial: BigInt(places + 1) });
  const fault = at => {
    const all = new Uint8Array(memory.buffer, Number(at));
    throw new Error(new TextDecoder().decode(all.slice(0, all.indexOf(0))));
  };
  const { exports: { entry } } = await WebAssembly.instantiate(module, {
    env: {
      memory, table, fault, base: constant(base), first: constant(1),
      stack: new WebAssembly.Global({ value: 'i64', mutable: true }, BigInt(base)),
    },
    ...imports((from, count) => new Uint8Array(memory.buffer, Number(from), Number(count))),
  });
  memory.grow(BigInt(up(entry(0n)) / unit));
  return { run: () => entry(BigInt(state)), memory, state };
}

// Dispatches a message of the program (`Said`) as an event: `what` is the event name, and the other members are its
// `detail`. [blank] contains the values of empty members, which JSON leaves out.
export function tell_of({ what, ...rest }, around, blank) {
  around.dispatchEvent(new CustomEvent(what, { detail: { ...blank, ...rest }, bubbles: true, composed: true }));
}

const opened = new WeakSet();

// Starts the program [module] and resolves when it is ready. It takes over the page if [root] is the body, or replaces
// the content of [root] if that is a shadow root. Messages of the program become events of the host element, or of the
// document.
//
// A drawn target passes [how]: `imports` with additional functions for the program, `placed`, which receives the
// address of the part positions, and `changed`, which is called when there may be something new to draw. [value]
// receives the value that a form sends for the component.
//
// Among other members, the result has `tell(name, ...values)`, which calls the function `hear_<name>` of the interface,
// `root`, the root part, and `files`, the files that the user chose, by the names of their fields.
export async function open(module, root = document.body, blank = {}, how = null, value = () => {}) {
  if (opened.has(root)) throw new Error('an interface is open here already');
  opened.add(root);
  const around = root.host ?? document;
  const is_filled = !how && !(root instanceof ShadowRoot);
  let top = is_filled ? adopt(root) : null;
  const said = [], files = new Map(), waiting = [];
  // While a component is not on the page, answers wait in `missed` until it returns.
  let is_dead = false, is_busy = false, is_asleep = false, leaves = false, start, missed = [];
  const { run, memory, state } = await load(module, bytes => {
    const decoder = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true });
    const text = (from, count) => decoder.decode(bytes(from, count));
    return {
      ui: {
        ...how?.imports(bytes),
        placed: (live, places) => {
          start = Number(live);
          how.placed(Number(places));
        },
        apply: (from, count) => {
          top = apply(root, top, bytes(from, count), how !== null);
          watch();
        },
        begin_event: (name, size) => said.push({ __proto__: null, what: text(name, size) }),
        event_text: (name, size, from, count) => { said.at(-1)[text(name, size)] = text(from, count); },
        event_flag: (name, size, flag) => { said.at(-1)[text(name, size)] = !!flag; },
        tell: (from, count) => said.push(JSON.parse(text(from, count))),
        value: (from, count) => value(text(from, count)),
        after: (milliseconds, number) => wait(milliseconds >>> 0, () => answer([number, 1])),
        load: (from, count, number) => {
          get(text(from, count)).then(value => answer([number, 1], value), why => answer([number, 0], String(why.message)));
        },
      },
    };
  });
  start ??= state;
  const told = () => new DataView(memory.buffer, start);
  const most = () => told().getUint32(most_at, true);

  // The longest delay that `setTimeout` supports.
  const farthest = 2 ** 31 - 1;
  function wait(milliseconds, then) {
    if (milliseconds > farthest) setTimeout(() => wait(milliseconds - farthest, then), farthest); else setTimeout(then, milliseconds);
  }
  const answer = (...all) => { if (is_asleep) missed.push(all); else ask(acts.answer, ...all); };

  async function get(address) {
    if (address === '') throw new Error('not an address');
    const answer = await fetch(new URL(address, document.baseURI));
    if (!answer.ok) throw new Error(`${answer.status} ${answer.statusText}`);
    // Stop loading as soon as the text is longer than the program can receive.
    const reader = answer.body?.getReader(), pieces = [];
    let size = 0;
    for (let one; reader && !(one = await reader.read()).done;) {
      size += one.value.length;
      if (size > most()) {
        reader.cancel();
        throw new Error('too long');
      }
      pieces.push(one.value);
    }
    return new Blob(pieces).text();
  }

  // Passes an event to the program and returns what the page does next: 0 if nothing handled it, 1 if it was handled,
  // and 2 to insert two spaces.
  function ask(act, way = [], value = '', many = undefined, ends = [0, 0]) {
    if (is_dead) return 0;
    if (is_busy) {
      // A listener for a message can itself cause an event, which must wait until the current one is finished.
      waiting.push([act, way, value, many, ends]);
      return 1;
    }
    const at = told();
    at.setUint32(0, act, true);
    at.setUint32(4, way.length, true);
    way.forEach((nth, k) => at.setUint32(way_at + 4 * k, nth, true));
    const room = new Uint8Array(memory.buffer, start + value_at, most());
    if (typeof value === 'string') {
      many ??= new TextEncoder().encodeInto(value, room).written;
    } else {
      room.set(value);
      many = value.length;
    }
    at.setUint32(many_at, many, true);
    at.setUint32(anchor_at, ends[0], true);
    at.setUint32(caret_at, ends[1], true);
    let becomes = 0;
    is_busy = true;
    try {
      becomes = run();
    } catch (why) {
      // After a fault the state of the program is unreliable, so the page stays as it is.
      is_dead = true;
      console.error(why);
      throw why;
    } finally {
      is_busy = false;
    }
    for (const one of said.splice(0)) tell_of(one, around, blank);
    if (act !== acts.draw) how?.changed();
    while (waiting.length > 0) ask(...waiting.shift());
    return becomes;
  }

  // Returns the path from the root part to [element] as child numbers, or null if it is not a part of this interface.
  function way_to(element) {
    const way = [];
    for (let one = element; one !== top;) {
      // A translation tool can wrap an element of its own around a part.
      let up = one?.parentNode;
      while (up && !parts(up).includes(one)) up = up.parentNode;
      if (!up) return null;
      way.unshift(parts(up).indexOf(one));
      one = up;
    }
    return way.length > deepest ? null : way;
  }

  // Returns the innermost part that was pressed. The pressed element itself can be one that is not a part.
  const part_of = event => event.composedPath().find(one => kin.has(one));
  // Returns the innermost part around an event that matches [selector].
  const own_path = (event, selector) => event.composedPath().find(one => kin.has(one) && one.matches(selector));
  // Returns the part that another event occurred on. Events in fields that belong to others are not for this interface.
  const own_of = event => kin.has(event.target) ? event.target : null;

  function hear(act, element) {
    const way = element && way_to(element);
    if (!way) return 0;
    const is_box = /^(checkbox|radio)$/.test(element.type);
    let value = is_box ? (element.checked ? 'on' : '') : element.type === 'file' ? element.files[0]?.name ?? '' : String(element.value ?? '');
    // The program receives only the name of a file. The surrounding page finds the file in `files` by the name of its
    // field.
    if (element.type === 'file') { if (value) files.set(element.name, element.files[0]); else files.delete(element.name); }
    if (act === acts.write) {
      // Remove from the field what the program cannot receive.
      const { read } = new TextEncoder().encodeInto(value, new Uint8Array(Math.min(most(), value.length * 3)));
      if (read < value.length) write(element, value = value.slice(0, read));
    }
    if (tells(element, 'select')) told_at.set(element, ends_of(element));
    return ask(act, way, value, undefined, /^(INPUT|TEXTAREA)$/.test(element.tagName) ? ends_of(element) : undefined);
  }

  // ---- What a part tells besides its event (`Parts.Telling`)
  const tells = (element, what) => kin.has(element) && (element.dataset.tells ?? '').split(' ').includes(what);
  const seen = new Map();
  const tell_part = (element, what, value = '', ends = undefined) => {
    const way = way_to(element);
    return way ? ask(acts[what], way, value, undefined, ends) : 0;
  };
  // A browser tells of a selection later than of a text, and at the document or at the field, so each is compared with
  // the last one told.
  function hear_selection(is_new = false) {
    const field = focused(root);
    if (!tells(field, 'select') || field === composing) return;
    const known = told_at.get(field);
    // When a patch closes a dialog, returning focus can reset a textarea to zero.
    // Keep any selection the patch just set, including a jump to a different line.
    if (is_new && is_busy && known && field.tagName === 'TEXTAREA') set_selection(field, ...known);
    const ends = ends_of(field);
    if (!is_new && known && ends[0] === known[0] && ends[1] === known[1]) return;
    told_at.set(field, ends);
    tell_part(field, 'select', '', ends);
  }
  // The size of a character in the font of [element]. A browser rounds the height of each line and the width of each
  // letter by rules of its own, which add up in a long text, so many real ones are measured.
  function cell_of(element) {
    const probe = document.createElement('div'), own = getComputedStyle(element);
    for (const [name, value] of Object.entries({ position: 'absolute', visibility: 'hidden', border: '0', padding: '0', width: 'auto', whiteSpace: 'pre', font: own.font, lineHeight: own.lineHeight })) probe.style[name] = value;
    probe.textContent = Array(100).fill('0'.repeat(100)).join('\n');
    element.append(probe);
    const { width, height } = probe.getBoundingClientRect();
    probe.remove();
    return [width / 100 || 8, height / 100 || 16];
  }
  // Tells which cells the box [element] shows, if they are others than before.
  function hear_scroll(element, is_new = false) {
    const last = seen.get(element);
    if (!last) return;
    if (is_new) last.cell = cell_of(element);
    const [wide, high] = last.cell;
    // What stands on the grid inside goes by these ([set_on_grid]).
    if (is_new) for (const [name, size] of [['--cell-wide', wide], ['--cell-high', high]]) element.style.setProperty(name, `${size}px`);
    if (is_new) for (const one of element.querySelectorAll('[data-shape]')) cut_out(one);
    const now = [Math.max(0, element.scrollLeft) / wide, Math.max(0, element.scrollTop) / high, element.clientWidth / wide, element.clientHeight / high]
      .map(one => Math.floor(one + 0.01)).join(' ');
    if (now === last.now || element.clientHeight === 0) return;
    last.now = now;
    tell_part(element, 'scroll', now);
  }
  const sizes = globalThis.ResizeObserver && new ResizeObserver(all => { for (const { target } of all) hear_scroll(target, true); });
  // Notes the parts that tell of scrolling, which come and go with the steps.
  function watch() {
    if (how) return;
    for (const one of seen.keys()) if (!root.contains(one)) { seen.delete(one); sizes?.unobserve(one); }
    for (const one of own(root, '[data-tells~=scroll]')) {
      if (seen.has(one)) continue;
      seen.set(one, { cell: [8, 16], now: '' });
      one.addEventListener('scroll', () => hear_scroll(one), { passive: true });
      sizes?.observe(one);
    }
  }
  // Returns the cell of [element] under the pointer, or with a half as [more] the one behind the nearest edge of two.
  const cell_at = (element, event, more = 0) => {
    const { left, top } = element.getBoundingClientRect(), around = element.closest('[data-tells~=scroll]');
    const [wide, high] = seen.get(around)?.cell ?? cell_of(element.parentNode), per = Number(element.dataset.at?.split(' ')[5] ?? 1);
    return `${Math.floor((event.clientX - left) / wide * per + more)} ${Math.floor((event.clientY - top) / high * per)} 1 1`;
  };
  let resting = 0, pointed = null;
  // A part hears that the pointer left it behind what the next one hears, and so knows where the pointer went.
  function rest(event, element) {
    clearTimeout(resting);
    if (!element && !pointed) return;
    resting = setTimeout(() => {
      const last = pointed;
      pointed = element;
      if (element && root.contains(element)) tell_part(element, 'point', cell_at(element, event));
      if (last && last !== element && root.contains(last)) tell_part(last, 'point');
    }, 350);
  }

  const has_choice = element => element?.tagName === 'SELECT' || /^(checkbox|radio|file)$/.test(element?.type);
  for (const [name, act] of Object.entries(events)) {
    root.addEventListener(name, event => {
      const element = act === acts.press ? part_of(event) : own_of(event);
      if (act === (has_choice(element) ? acts.write : acts.turn)) return;
      // With one of these modifier keys, the user wants to open the link elsewhere.
      if (act === acts.press && (event.ctrlKey || event.metaKey || event.shiftKey) && element?.closest?.('a')) return;
      if (act === acts.press && (is_mac ? event.metaKey : event.ctrlKey) && tells(element, 'follow')) {
        hear_selection();
        if (tell_part(element, 'follow', cell_at(element, event))) event.preventDefault();
        return;
      }
      if (hear(act, element)) event.preventDefault();
    });
  }
  root.addEventListener('compositionstart', event => {
    if (tells(event.target, 'compose')) tell_part(event.target, 'compose', 'on');
    composing = event.target;
  });
  root.addEventListener('compositionend', event => {
    composing = null;
    if (tells(event.target, 'compose')) tell_part(event.target, 'compose');
    hear(acts.write, own_of(event));
  });
  // A field with a text of the program to copy, such as what several carets have selected, gives that.
  for (const name of ['copy', 'cut']) root.addEventListener(name, event => {
    const field = own_of(event), text = field?.dataset.copies;
    if (!text || !event.clipboardData) return;
    event.clipboardData.setData('text/plain', text);
    event.preventDefault();
    tell_part(field, 'copy', name);
  });
  // Returns the chord of a key press (`Parts.Chord`) as the program reads it, or 0 for one that only writes a character.
  function chord_of(event) {
    const command = is_mac ? event.metaKey : event.ctrlKey, control = is_mac && event.ctrlKey;
    // The key for more characters is Ctrl and Alt at once on Windows, and there the key with the logo is the system's.
    if (event.isComposing || event.getModifierState?.('AltGraph') || (!is_mac && event.metaKey)) return 0;
    const key = Math.max(keys.indexOf(event.key), 0);
    let character = '', has_shift = event.shiftKey;
    if (key === 0) {
      if (!command && !control && !event.altKey) return 0;
      character = event.key.length === 1 ? event.key.toLowerCase() : '';
      if (!/^[ -~]$/.test(character) || (is_mac && event.altKey)) {
        character = /^(Key|Digit)(.)$/.exec(event.code)?.[2].toLowerCase() ?? places[event.code] ?? '';
      }
      if (character === '') return 0;
      // For other characters, Shift is how some keyboards write them.
      has_shift &&= /[a-z0-9 ]/.test(character);
    }
    const by = (command ? held.command : 0) + (has_shift ? held.shift : 0) + (event.altKey ? held.alt : 0) + (control ? held.control : 0);
    return key + 256 * (character ? character.charCodeAt(0) : 0) + 65536 * by;
  }
  const press = (element, chord) => {
    const way = element && way_to(element);
    return way ? ask(acts.key, way, '', chord, ends_of(element)) : 0;
  };
  // A drawn target handles the keys itself.
  if (!how) root.addEventListener('keydown', event => {
    const element = own_of(event), chord = chord_of(event);
    const is_tab = event.key === 'Tab' && !event.ctrlKey && !event.altKey && !event.metaKey;
    if (is_tab && leaves) { leaves = false; return; }
    if (!/^(Shift|Control|Alt|Meta|Escape)$/.test(event.key)) leaves = false;
    if (chord === 0) return;
    hear_selection();
    const becomes = press(element, chord);
    // Escape and then Tab always leads out of a field that has a use for Tab. Where Escape closes something first, it
    // takes another one.
    if (event.key === 'Escape') leaves = !becomes || was_escape;
    was_escape = event.key === 'Escape';
    if (becomes || (element && walk_rows(event, element))) event.preventDefault();
    if (becomes === 2 && !element.readOnly) {
      // Insert the spaces as if typed, so that a single undo removes them.
      if (!document.execCommand?.('insertText', false, '  ')) {
        element.setRangeText('  ', element.selectionStart, element.selectionEnd, 'end');
        element.dispatchEvent(new Event('input', { bubbles: true }));
      }
    }
  });
  let was_escape = false;
  // The menu of a browser and the gestures of a phone undo without a key, and a program that undoes itself hears the key.
  root.addEventListener('beforeinput', event => {
    const nth = ['historyUndo', 'historyRedo'].indexOf(event.inputType);
    if (nth >= 0 && press(own_of(event), 256 * 122 + 65536 * (held.command + nth * held.shift))) event.preventDefault();
  });
  if (!how) {
    document.addEventListener('selectionchange', () => hear_selection());
    for (const name of ['selectionchange', 'select', 'keyup', 'pointerup']) root.addEventListener(name, () => hear_selection());
    // A field that gets the focus says where its caret is, also where the program put it.
    root.addEventListener('focusin', () => hear_selection(true));
    root.addEventListener('pointerdown', event => { if (own_path(event, '[data-leaves-focus]')) event.preventDefault(); });
    root.addEventListener('mousedown', event => { if (own_path(event, '[data-leaves-focus]')) event.preventDefault(); });
    root.addEventListener('mousedown', event => {
      const field = event.altKey && event.button === 0 ? own_path(event, '[data-tells~=add]') : null;
      if (!field) return;
      event.preventDefault();
      if (focused(root) !== field) field.focus({ preventScroll: true });
      hear_selection();
      tell_part(field, 'add', cell_at(field, event, 0.5));
    });
    // What can be done with a part. Shift always leads to the menu of the browser. The key for it has no place.
    root.addEventListener('contextmenu', event => {
      const element = event.shiftKey ? null : own_path(event, '[data-tells~=options]');
      if (!element || event.defaultPrevented) return;
      const has_place = event.button === 2 && (event.clientX || event.clientY);
      const { clientX: x, clientY: y } = event;
      asked_at = has_place ? { left: x, right: x, top: y, bottom: y } : null;
      if (tell_part(element, 'options', has_place && element.closest('[data-tells~=scroll]') ? cell_at(element, event) : '')) event.preventDefault();
      asked_at = null;
    });
    // What the user presses and drags, until the button is up again.
    let held_at = null;
    const hit = event => {
      const [element, last] = held_at, cell = cell_at(element, event);
      if (cell === last || !root.contains(element)) return;
      held_at[1] = cell;
      tell_part(element, 'hit', cell);
    };
    root.addEventListener('pointerdown', event => {
      const element = event.button === 0 ? own_path(event, '[data-tells~=hit]') : null;
      if (!element) return;
      event.preventDefault();
      if (event.isTrusted) element.setPointerCapture(event.pointerId);
      held_at = [element, ''];
      hit(event);
    });
    // What the user presses and moves on with. Only then it is no press.
    let dragged = null;
    const inner = 'a, button, input, select, textarea, summary, label';
    const drag = (event, what) => {
      const { element, last } = dragged, box = shares_of(element).getBoundingClientRect();
      const at = [(event.clientX - box.left) / box.width, (event.clientY - box.top) / box.height].map(one => Math.floor(one * 100 + 0.001)).join(' ');
      if (what === 1 && at === last) return;
      dragged.last = at;
      if (root.contains(element)) tell_part(element, 'drag', `${at} ${what}`);
    };
    const shares_of = element => { while (element.parentElement && !/^share/.test(element.dataset.at ?? '')) element = element.parentElement; return element.parentElement ?? element; };
    root.addEventListener('pointerdown', event => {
      dragged = null;
      const element = event.button === 0 ? own_path(event, '[data-tells~=drag]') : null;
      if (!element || (event.target !== element && element.contains(event.target.closest(inner)) && event.target.closest(inner) !== element)) return;
      dragged = { element, x: event.clientX, y: event.clientY, is_far: false, last: '' };
    });
    for (const name of ['pointerup', 'pointercancel']) root.addEventListener(name, event => {
      held_at = null;
      if (dragged?.is_far) {
        // The click that ends it is none.
        const stop = one => { one.stopPropagation(); one.preventDefault(); };
        root.addEventListener('click', stop, { capture: true, once: true });
        setTimeout(() => root.removeEventListener('click', stop, { capture: true }));
        drag(event, name === 'pointerup' ? 2 : 0);
      }
      dragged = null;
    });
    root.addEventListener('keydown', event => {
      if (event.key !== 'Escape' || !dragged?.is_far) return;
      event.preventDefault();
      event.stopImmediatePropagation();
      if (root.contains(dragged.element)) tell_part(dragged.element, 'drag', `${dragged.last} 0`);
      dragged = null;
    }, true);
    root.addEventListener('dblclick', event => {
      const element = own_path(event, '[data-tells~=twice]');
      if (element) tell_part(element, 'twice');
    });
    root.addEventListener('pointermove', event => {
      if (held_at) hit(event);
      if (dragged && !dragged.is_far && Math.max(Math.abs(event.clientX - dragged.x), Math.abs(event.clientY - dragged.y)) > 4) {
        dragged.is_far = true;
        if (event.isTrusted) dragged.element.setPointerCapture(event.pointerId);
      }
      if (dragged?.is_far) drag(event, 1);
      if (event.pointerType !== 'touch') rest(event, event.buttons === 0 ? own_path(event, '[data-tells~=point]') : null);
    }, { passive: true });
    (root.host ?? root).addEventListener('pointerleave', event => rest(event, null));
  }
  root.addEventListener('focusout', () => { leaves = false; });
  // The browser also tells this of what the program opened itself.
  root.addEventListener('toggle', event => {
    const element = own_of(event);
    if (!element || !tells(element, 'open') || unfolded.get(element) === element.open) return;
    unfolded.set(element, element.open);
    tell_part(element, 'open', element.open ? 'on' : '');
  }, true);
  // The program decides whether a dialog closes. If the browser closes it anyway and it is still in the view, open it
  // again.
  root.addEventListener('cancel', event => {
    if (own_of(event)?.tagName !== 'DIALOG') return;
    event.preventDefault();
    hear(acts.close, event.target);
  }, true);
  // A press outside a menu closes it. What is around it is part of the dialog for the browser, so the press goes on from
  // here to what lies there, but for the part at which the menu hangs.
  root.addEventListener('pointerdown', event => {
    const menu = own_of(event), { clientX: x, clientY: y } = event;
    if (menu?.tagName !== 'DIALOG' || !('beside' in menu.dataset)) return;
    const lies_in = element => {
      const { left, right, top, bottom } = element?.getBoundingClientRect() ?? {};
      return x >= left && x <= right && y >= top && y <= bottom;
    };
    if (lies_in(menu)) return;
    const is_opener = lies_in(menu.previousElementSibling);
    hear(acts.close, menu);
    if (menu.isConnected || is_opener || event.button !== 0) return;
    const there = () => (root.host?.shadowRoot ?? document).elementFromPoint(x, y)?.closest('a, button, input, select, textarea, summary, label, [tabindex]');
    const under = there();
    if (!under) return;
    // The browser moves the focus after this, and from a press that it gave to the menu only away.
    event.preventDefault();
    under.focus({ preventScroll: true });
    addEventListener('pointerup', up => {
      if (up.pointerId === event.pointerId && there() === under && !/^(INPUT|TEXTAREA|SELECT)$/.test(under.tagName)) under.click();
      else if (/^(checkbox|radio)$/.test(under.type)) under.click();
    }, { once: true });
  });
  root.addEventListener('close', event => {
    const dialog = own_of(event);
    if (dialog?.tagName !== 'DIALOG' || dialog.open || !dialog.isConnected) return;
    hear(acts.close, dialog);
    if (dialog.isConnected && !dialog.open) dialog.showModal();
  }, true);

  // The first call only builds the tree and reports the largest size of a value.
  ask(0);
  const bytes_of = text => new TextEncoder().encode(String(text));
  const pieces = values => {
    const all = values.map(one => one instanceof Uint8Array ? one : bytes_of(one));
    const to = new Uint8Array(all.reduce((sum, one) => sum + 4 + one.length, 0));
    if (to.length > most()) throw new Error(`the interface has room for ${most()} bytes at once, and not for ${to.length}`);
    let at = 0;
    for (const one of all) {
      new DataView(to.buffer).setUint32(at, one.length, true);
      to.set(one, at + 4);
      at += 4 + one.length;
    }
    return to;
  };
  // Shortens the longest texts if all of them together do not fit.
  const given = (values, act = acts.given) => {
    const names = Object.keys(values), all = Object.values(values).map(String);
    let free = most() - names.reduce((sum, name) => sum + 8 + bytes_of(name).length, 0), left = names.length;
    const cut = [];
    for (const nth of names.map((_, n) => n).sort((a, b) => all[a].length - all[b].length)) {
      const room = new Uint8Array(Math.max(0, Math.floor(free / left--)));
      cut[nth] = room.subarray(0, new TextEncoder().encodeInto(all[nth], room).written);
      free -= cut[nth].length;
    }
    return ask(act, [], pieces(names.flatMap((name, n) => [name, cut[n]])));
  };
  if (is_filled) {
    settle(root);
    watch();
    // The user can have changed fields before the program was ready, or the browser can have restored them. Report
    // these changes.
    for (const one of own(root, 'input, textarea, select')) {
      if (one.type === 'file') continue;
      const is_other = one.tagName === 'SELECT'
        ? one.selectedIndex !== Math.max(0, [...one.options].findIndex(option => option.defaultSelected))
        : one.type === 'radio' ? one.checked && !one.defaultChecked
        : one.type === 'checkbox' ? one.checked !== one.defaultChecked : one.value !== one.defaultValue;
      if (is_other) hear(has_choice(one) ? acts.turn : acts.write, one);
    }
  } else {
    // The new content replaces what was there.
    const had = [...root.childNodes];
    given(how ? {} : around.values(), acts.begin);
    for (const one of had) one.remove();
  }
  const tell = (name, ...values) => {
    if (is_dead) throw new Error('the interface has stopped at a fault');
    if (!ask(acts.hear, [], pieces([name, ...values]))) throw new Error(`the interface does not hear "${name}"`);
  };
  const sleep = is => {
    is_asleep = is;
    if (!is) for (const one of missed.splice(0)) answer(...one);
  };
  return { given, tell, sleep, files, ask, way_to, cell_at, run, memory, state, get root() { return top; } };
}
