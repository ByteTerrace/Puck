// Runs the program of a page that `HtmlTexts` wrote: reports user actions to it and applies the steps that it returns
// (`Patches`). The page is visible and readable before this script and the program arrive.

// The child parts of each element of an interface, in the numbering of its program. Elements that others insert later,
// such as a browser extension, are not included, nor is the content that the page puts into a `place`.
const kin = new WeakMap();
const holder = document.createElement('template');
// A page with Trusted Types can allow this policy by its name.
const policy = globalThis.trustedTypes?.createPolicy('puck', { createHTML: text => text });
// `LivePages.Act`, and the browser events for some of them.
const acts = { press: 1, write: 2, turn: 3, send: 4, given: 5, begin: 6, key: 7, close: 8, answer: 9, hear: 10, draw: 11 };
const events = { click: acts.press, input: acts.write, change: acts.turn, submit: acts.send };
// `Parts.Key`, by the key names of the browser.
const keys = ['', 'Enter', 'Escape', 'Tab', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'PageUp', 'PageDown', 'Home', 'End',
  ...Array.from({ length: 12 }, (_, n) => `F${n + 1}`)];
// The messages for `Patches.Wrong`.
const wrongs = ['',
  'the view has more parts or more text than its `Parts.Ui` has room for, so the page stays as it was',
  'the view has more than one part on the outside, so the page stays as it was',
  'a part of the view stands in one that cannot hold it, so the page stays as it was',
  'more was asked for at once than there is room for, so some of it never comes'];
// The byte offsets of the members of `LivePages.Told`, and the maximum nesting depth of parts (`Parts.deepest`).
const deepest = 32, way_at = 8, many_at = way_at + 4 * deepest, most_at = many_at + 4, value_at = most_at + 4;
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
    if (!other.hasAttribute(name) && !is_state(name) && !/^(data-|style$)/.test(name)) element.removeAttribute(name);
  }
  for (const { name, value } of other.attributes) {
    if (!is_state(name) && element.getAttribute(name) !== value) element.setAttribute(name, value);
  }
  if (flags & 2) {
    if (element.tagName === 'OPTION') element.selected = other.selected;
    if (element.tagName === 'DETAILS') element.open = other.open;
    if ('checked' in element) element.checked = other.checked;
  }
  if (is_typed && flags & 1) write(element, other.value);
}
function write(field, value) {
  if (field.value === value || field === composing) return;
  // Keep the caret where it was, limited to the length of the new text.
  const at = focused(field) === field && typeof field.selectionStart === 'number' ? [field.selectionStart, field.selectionEnd] : null;
  field.value = value;
  if (at) field.setSelectionRange(...at.map(one => Math.min(one, value.length)));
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

// Updates what only the browser controls for the current parts: open dialogs, scrolled logs and the initial focus.
function settle(root, left = new Set(), is_drawn = false) {
  const dialogs = own(root, 'dialog');
  for (const dialog of dialogs) if (!dialog.open) { if (is_drawn) dialog.show(); else dialog.showModal(); }
  if (is_drawn) {
    // The dialog of a drawn target is invisible and must not block the pointer, so it is not modal. Everything outside
    // it becomes inert instead.
    const dialog = dialogs.at(-1);
    for (const one of dialog?.parentNode.children ?? root.querySelectorAll('[inert]')) one.inert = Boolean(dialog) && one !== dialog;
  }
  for (const log of own(root, '[role=log]')) if (!left.has(log)) log.scrollTop = log.scrollHeight;
  const first = own(root, '[autofocus]:not([data-had])')[0];
  if (first) {
    first.dataset.had = '';
    first.focus();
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
    const text = (from, count) => new TextDecoder().decode(bytes(from, count));
    return {
      ui: {
        ...how?.imports(bytes),
        placed: (live, places) => {
          start = Number(live);
          how.placed(Number(places));
        },
        apply: (from, count) => { top = apply(root, top, bytes(from, count), how !== null); },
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
  function ask(act, way = [], value = '', many = undefined) {
    if (is_dead) return 0;
    if (is_busy) {
      // A listener for a message can itself cause an event, which must wait until the current one is finished.
      waiting.push([act, way, value, many]);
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
    return ask(act, way, value);
  }

  const has_choice = element => element?.tagName === 'SELECT' || /^(checkbox|radio|file)$/.test(element?.type);
  for (const [name, act] of Object.entries(events)) {
    root.addEventListener(name, event => {
      const element = act === acts.press ? part_of(event) : own_of(event);
      if (act === (has_choice(element) ? acts.write : acts.turn)) return;
      // With one of these modifier keys, the user wants to open the link elsewhere.
      if (act === acts.press && (event.ctrlKey || event.metaKey || event.shiftKey) && element?.closest?.('a')) return;
      if (hear(act, element)) event.preventDefault();
    });
  }
  root.addEventListener('compositionstart', event => { composing = event.target; });
  root.addEventListener('compositionend', event => {
    composing = null;
    hear(acts.write, own_of(event));
  });
  // A drawn target handles the keys itself.
  if (!how) root.addEventListener('keydown', event => {
    const element = own_of(event), key = keys.indexOf(event.key);
    if (key < 1 || event.isComposing || event.ctrlKey || event.altKey || event.metaKey || event.shiftKey) return;
    const way = element && way_to(element);
    if (!way) return;
    if (event.key === 'Escape') leaves = true;
    if (event.key === 'Tab' && leaves) { leaves = false; return; }
    const becomes = ask(acts.key, way, '', key);
    if (becomes) event.preventDefault();
    if (becomes === 2 && !element.readOnly) {
      // Insert the spaces as if typed, so that a single undo removes them.
      if (!document.execCommand?.('insertText', false, '  ')) {
        element.setRangeText('  ', element.selectionStart, element.selectionEnd, 'end');
        element.dispatchEvent(new Event('input', { bubbles: true }));
      }
    }
  });
  root.addEventListener('focusout', () => { leaves = false; });
  // The program decides whether a dialog closes. If the browser closes it anyway and it is still in the view, open it
  // again.
  root.addEventListener('cancel', event => {
    if (own_of(event)?.tagName !== 'DIALOG') return;
    event.preventDefault();
    hear(acts.close, event.target);
  }, true);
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
  return { given, tell, sleep, files, ask, way_to, run, memory, state, get root() { return top; } };
}

// Defines the custom element [tag] from the addresses of its program and its style sheet. [attributes] contains the
// default of each attribute: a boolean, a number or a string. Each attribute is a property too, and messages of the
// program become events of the element. [heard] lists the messages that it receives, and [is_field] states whether it
// has a value in a form.
export function define(tag, program, sheet, attributes, blank, heard = [], is_field = false) {
  let module = null;
  // If loading fails, the next element tries again.
  const program_of = () => module ??= WebAssembly.compileStreaming(fetch(program)).catch(why => {
    module = null;
    throw why;
  });
  program_of().catch(() => {});
  const style = fetch(sheet).then(answer => answer.text()).then(async text => {
    const all = await new CSSStyleSheet({ baseURL: sheet }).replace(text);
    // Browsers ignore `@font-face` in the style sheet of a shadow root, so add these rules to the document.
    const fonts = Array.from(all.cssRules).filter(rule => rule.type === 5).map(rule => rule.cssText).join('');
    if (fonts) document.adoptedStyleSheets = [...document.adoptedStyleSheets, await new CSSStyleSheet({ baseURL: sheet }).replace(fonts)];
    return all;
  });
  // Returns the value of an attribute in the type of its default. HTML attribute names are lowercase.
  const read = (element, name) => {
    const text = element.getAttribute(name.toLowerCase()), none = attributes[name];
    return typeof none === 'boolean' ? text !== null : text === null ? none : typeof none === 'number' ? Number(text) : text;
  };
  class Element extends HTMLElement {
    static formAssociated = is_field;
    #inside = this.attachInternals();
    // Messages that arrived before the program was ready.
    #early = [];
    #has_begun = false;
    // The value that a form currently sends for this element.
    #sent = null;

    static observedAttributes = Object.keys(attributes).map(name => name.toLowerCase());

    async connectedCallback() {
      this.program?.sleep(false);
      if (this.#has_begun) return;
      this.#has_begun = true;
      // The page can have set these properties before this element was defined.
      for (const name of Object.keys(attributes)) {
        if (!Object.hasOwn(this, name)) continue;
        const value = this[name];
        delete this[name];
        this[name] = value;
      }
      // The page can already contain the content of this element. It is removed when the program has created the same
      // content.
      const root = this.shadowRoot ?? this.attachShadow({ mode: 'open', delegatesFocus: true });
      try {
        root.adoptedStyleSheets = [await style];
        this.program = await open(await program_of(), root, blank, null, text => {
          this.#sent = text;
          this.#inside.setFormValue(text);
        });
      } catch (why) {
        this.#has_begun = false;
        throw why;
      }
      this.program.sleep(!this.isConnected);
      for (const one of this.#early.splice(0)) this.program.tell(...one);
    }
    disconnectedCallback() { this.program?.sleep(true); }

    tell(...all) { if (this.program) this.program.tell(...all); else this.#early.push(all); }

    // Callbacks from the surrounding form.
    formResetCallback() { if (heard.includes('reset')) this.tell('reset'); }
    formDisabledCallback(is) { if (heard.includes('disabled')) this.tell('disabled', is); }

    attributeChangedCallback() { this.program?.given(this.values()); }

    // Returns only the attributes that the page sets. The program knows the defaults of the others.
    values() {
      const all = Object.keys(attributes).filter(name => this.hasAttribute(name.toLowerCase()));
      return Object.fromEntries(all.map(name => [name, read(this, name)]));
    }

    // For a form field, `value` returns the current value, as with the fields of the browser.
    static {
      for (const [name, none] of Object.entries(attributes)) {
        const is_value = is_field && name === 'value';
        Object.defineProperty(this.prototype, name, {
          get() {
            if (!is_value || this.#sent === null) return read(this, name);
            return typeof none === 'number' ? Number(this.#sent) : this.#sent;
          },
          set(value) {
            if (typeof none === 'boolean') this.toggleAttribute(name.toLowerCase(), Boolean(value));
            else this.setAttribute(name.toLowerCase(), value);
            if (is_value && heard.includes('reset')) this.tell('reset');
          },
        });
      }
    }
  }
  customElements.define(tag, Element);
  return Element;
}
