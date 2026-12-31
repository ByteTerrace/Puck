// Keeps a page that `HtmlTexts` wrote alive: tells its program what somebody does, and does the steps that come back
// (`Patches`). The page shows and can be read before any of this has arrived.

// The parts in an element. In a line of text the words between them count too.
const parts = element => /^(P|LABEL)$/.test(element.tagName) ? element.childNodes : element.children;
const holder = document.createElement('template');
// `LivePages.Act`, and the events that tell of some.
const acts = { press: 1, write: 2, turn: 3, send: 4, given: 5, begin: 6, key: 7, close: 8, answer: 9, hear: 10, draw: 11 };
const events = { click: acts.press, input: acts.write, change: acts.turn, submit: acts.send };
// `Parts.Key`, by the names that a browser has for them.
const keys = ['', 'Enter', 'Escape', 'Tab', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'PageUp', 'PageDown', 'Home', 'End',
  ...Array.from({ length: 12 }, (_, n) => `F${n + 1}`)];
// Where the parts of `LivePages.Told` lie, and how deep parts can stand one in another (`Parts.deepest`).
const deepest = 32, way_at = 8, many_at = way_at + 4 * deepest, most_at = many_at + 4, value_at = most_at + 4;

function made(html) {
  holder.innerHTML = html;
  return holder.content;
}

// Gives [element] the attributes of [other]. What somebody did to it since is no attribute, and only goes if the program
// says so: these stay as the page came with them, and what shows is set beside them.
function dress(element, other) {
  const is_field = element.tagName === 'INPUT' && !/^(checkbox|radio|file)$/.test(element.type);
  const is_state = name => name === 'checked' || name === 'selected' || (is_field && name === 'value')
    || (name === 'open' && element.tagName === 'DIALOG');
  for (const name of element.getAttributeNames()) {
    if (!other.hasAttribute(name) && !is_state(name) && !/^(data-|style$)/.test(name)) element.removeAttribute(name);
  }
  for (const { name, value } of other.attributes) {
    if (!is_state(name) && element.getAttribute(name) !== value) element.setAttribute(name, value);
  }
  if (element.tagName === 'OPTION') element.selected = other.selected;
  if ('checked' in element) element.checked = other.checked;
  if (is_field) write(element, other.value);
}
function write(field, value) { if (field.value !== value) field.value = value; }

const logs = root => root.querySelectorAll('[role=log]');

// Does [steps] on the page, from [root] on.
export function apply(root, steps, is_drawn = false) {
  if (steps.length === 0) return;
  // A log shows its last line, unless somebody looked further up.
  const left = new Set([...logs(root)].filter(log => log.scrollHeight - log.scrollTop - log.clientHeight > 8));
  walk(root, steps);
  settle(root, left, is_drawn);
}

// Does what only a browser can for the parts that are there now.
function settle(root, left = new Set(), is_drawn = false) {
  for (const dialog of root.querySelectorAll('dialog:not([open])')) if (is_drawn) dialog.show(); else dialog.showModal();
  if (is_drawn) {
    // A dialog that nobody sees must not take the pointer from the page, so what is behind it goes out of reach here.
    const dialog = [...root.querySelectorAll('dialog')].at(-1);
    for (const one of dialog?.parentNode.children ?? root.querySelectorAll('[inert]')) one.inert = Boolean(dialog) && one !== dialog;
  }
  for (const log of logs(root)) if (!left.has(log)) log.scrollTop = log.scrollHeight;
  const first = root.querySelector('[autofocus]:not([data-had])');
  if (first) {
    first.dataset.had = '';
    first.focus();
  }
}

function walk(root, steps) {
  const text = new TextDecoder();
  let at = 0, here = root;
  const number = () => {
    let sum = 0, by = 1, byte;
    do { byte = steps[at++]; sum += (byte & 127) * by; by *= 128; } while (byte > 127);
    return sum;
  };
  const take = count => text.decode(steps.subarray(at, at += count));
  // The page itself, whose tag no template takes, only ever gets other attributes.
  const html = () => made(take(new DataView(steps.buffer, steps.byteOffset + at, 4).getUint32((at += 4, 0), true)).replace(/^<body/, '<div'));
  while (at < steps.length) {
    switch (steps[at++]) {
      case 1: here = parts(here)[number()]; break;
      case 2: here = here.parentNode; break;
      case 3: {
        const said = take(number());
        if (here.tagName === 'TEXTAREA') write(here, said); else here.textContent = said;
        break;
      }
      case 4: dress(here, html().firstElementChild); break;
      case 5: { const next = parts(here)[number()] ?? null; here.insertBefore(html(), next); break; }
      case 6: {
        const one = parts(here)[number()];
        // One that is closed gives the focus back to where it was.
        for (const dialog of [one, ...one.querySelectorAll?.('dialog') ?? []]) if (dialog.open && dialog.close) dialog.close();
        one.remove();
        break;
      }
      case 7: { const one = parts(here)[number()]; here.insertBefore(one, parts(here)[number()]); break; }
    }
  }
}

// Makes the memory of the program [module] and starts it, with what it asks for in [imports] beside that: a function
// that hears what lies at an address. Returns the way into the program and where its own memory begins.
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

// Makes an event of what a program says (`Said`): `what` is its name, and all else its `detail`, for which
// [blank] has the texts that are empty, as JSON leaves these out.
export function tell_of({ what, ...rest }, around, blank) {
  around.dispatchEvent(new CustomEvent(what, { detail: { ...blank, ...rest }, bubbles: true, composed: true }));
}

// Starts the program [module], and returns once it answers. It takes over the page that [root] is, or fills [root] if
// that is an empty shadow root. What the program says to the page around it becomes an event of the element that has the
// root, or of the document.
//
// A program that draws has [how] it does that: functions that it calls beside those here, `placed` that it calls to say
// where its live part lies, and `changed`, which hears that there may be something new to draw.
//
// What comes back is `tell(name, ...values)`, which calls the function `hear_<name>` of the interface, the part [root], and
// the files that somebody chose, by the names of their fields.
export async function open(module, root = document.body, blank = {}, how = null, value = () => {}) {
  const around = root.host ?? document;
  const said = [], files = new Map();
  let is_dead = false, leaves = false, start;
  const { run, memory, state } = await load(module, bytes => {
    const text = (from, count) => new TextDecoder().decode(bytes(from, count));
    return {
      ui: {
        ...how?.imports(bytes),
        placed: (live, places) => {
          start = Number(live);
          how.placed(Number(places));
        },
        apply: (from, count) => apply(root, bytes(from, count), how !== null),
        tell: (from, count) => said.push(JSON.parse(text(from, count))),
        value: (from, count) => value(text(from, count)),
        after: (milliseconds, number) => { setTimeout(() => ask(acts.answer, [number, 1]), milliseconds); },
        load: (from, count, number) => {
          get(text(from, count)).then(value => ask(acts.answer, [number, 1], value), why => ask(acts.answer, [number, 0], String(why.message)));
        },
      },
    };
  });
  start ??= state;
  const told = () => new DataView(memory.buffer, start);
  const most = () => told().getUint32(most_at, true);

  async function get(address) {
    if (address === '') throw new Error('not an address');
    const answer = await fetch(new URL(address, document.baseURI));
    if (!answer.ok) throw new Error(`${answer.status} ${answer.statusText}`);
    const value = await answer.text();
    if (new TextEncoder().encode(value).length > most()) throw new Error('too long');
    return value;
  }

  // Asks the program what becomes of something: 0 if nobody waits for it, and 2 if two blanks are to be written.
  function ask(act, way = [], value = '', many = undefined) {
    if (is_dead) return 0;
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
    try {
      becomes = run();
    } catch (why) {
      // What it would show from here on could be anything, so the page stays as it is.
      is_dead = true;
      console.error(why);
      throw why;
    }
    // Only now, since whoever hears it can say something in turn.
    for (const one of said.splice(0)) tell_of(one, around, blank);
    if (act !== acts.draw) how?.changed();
    return becomes;
  }

  // The way from [root] to [element], or null if it does not lie there.
  function way_to(element) {
    const way = [];
    for (let one = element; one !== root; one = one.parentNode) {
      if (!one?.parentNode) return null;
      way.unshift([].indexOf.call(parts(one.parentNode), one));
    }
    return way.length > deepest ? null : way;
  }

  // The part that something happened to. What an element shows for the page around it lies elsewhere.
  const part_of = event => event.composedPath().find(one => one instanceof Node && root.contains(one));

  function hear(act, element) {
    const way = element && way_to(element);
    if (!way) return 0;
    const is_box = /^(checkbox|radio)$/.test(element.type);
    let value = is_box ? (element.checked ? 'on' : '') : element.type === 'file' ? element.files[0]?.name ?? '' : String(element.value ?? '');
    // A program gets the name of a file alone. The page around it finds the file under the name of the field.
    if (element.type === 'file') { if (value) files.set(element.name, element.files[0]); else files.delete(element.name); }
    if (act === acts.write) {
      // What the program has no room for is not written either.
      const { read } = new TextEncoder().encodeInto(value, new Uint8Array(Math.min(most(), value.length * 3)));
      if (read < value.length) element.value = value = value.slice(0, read);
    }
    return ask(act, way, value);
  }

  const has_choice = element => element?.tagName === 'SELECT' || /^(checkbox|radio|file)$/.test(element?.type);
  for (const [name, act] of Object.entries(events)) {
    root.addEventListener(name, event => {
      const element = part_of(event);
      if (act === (has_choice(element) ? acts.write : acts.turn)) return;
      // Whoever holds one of these wants the link in a place of its own.
      if (act === acts.press && (event.ctrlKey || event.metaKey || event.shiftKey) && element?.closest?.('a')) return;
      if (hear(act, element)) event.preventDefault();
    });
  }
  // One that draws hears the keys itself.
  if (!how) root.addEventListener('keydown', event => {
    const element = part_of(event), key = keys.indexOf(event.key);
    if (key < 1 || event.isComposing || event.ctrlKey || event.altKey || event.metaKey || event.shiftKey) return;
    const way = element && way_to(element);
    if (!way) return;
    if (event.key === 'Escape') leaves = true;
    if (event.key === 'Tab' && leaves) { leaves = false; return; }
    const becomes = ask(acts.key, way, '', key);
    if (becomes) event.preventDefault();
    if (becomes === 2 && !element.readOnly) {
      // As if somebody had written them, so that one step takes them back.
      if (!document.execCommand?.('insertText', false, '  ')) {
        element.setRangeText('  ', element.selectionStart, element.selectionEnd, 'end');
        element.dispatchEvent(new Event('input', { bubbles: true }));
      }
    }
  });
  root.addEventListener('focusout', () => { leaves = false; });
  // The program says whether a dialog goes. A browser that closes it all the same has it opened again if it stays.
  root.addEventListener('cancel', event => {
    if (event.target.tagName !== 'DIALOG') return;
    event.preventDefault();
    hear(acts.close, part_of(event));
  }, true);
  root.addEventListener('close', event => {
    const dialog = event.target;
    if (dialog.tagName !== 'DIALOG' || !dialog.isConnected) return;
    hear(acts.close, dialog);
    if (dialog.isConnected && !dialog.open) dialog.showModal();
  }, true);

  // The first time it only makes its tree, and says how long a value can be.
  ask(0);
  const pieces = values => {
    const all = values.map(value => new TextEncoder().encode(String(value)));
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
  const given = (values, act = acts.given) => ask(act, [], pieces(Object.entries(values).flat()));
  if (how || root instanceof ShadowRoot) {
    // The whole of it takes the place of what stood there.
    const had = [...root.childNodes];
    given(how ? {} : around.values(), acts.begin);
    for (const one of had) one.remove();
    root = root.firstElementChild;
  } else {
    settle(root);
    // Somebody was faster than the program, or the browser filled in what stood there before.
    for (const one of root.querySelectorAll('input, textarea, select')) {
      if (one.type === 'file') continue;
      const is_other = one.tagName === 'SELECT'
        ? one.selectedIndex !== Math.max(0, [...one.options].findIndex(option => option.defaultSelected))
        : has_choice(one) ? one.checked !== one.defaultChecked : one.value !== one.defaultValue;
      if (is_other) hear(has_choice(one) ? acts.turn : acts.write, one);
    }
  }
  const tell = (name, ...values) => {
    if (is_dead) throw new Error('the interface has stopped at a fault');
    if (!ask(acts.hear, [], pieces([name, ...values]))) throw new Error(`the interface does not hear "${name}"`);
  };
  return { given, tell, root, files, ask, way_to, run, memory, state };
}

// Makes an element [tag] of the program and the style sheet at two addresses. [attributes] says of each what it is:
// 'boolean', 'number' or 'string'. Each is a property too, and what the program says becomes an event of the element.
// [heard] names what it hears, and [is_field] says whether it has a value for a form.
export function define(tag, program, sheet, attributes, blank, heard = [], is_field = false) {
  const module = WebAssembly.compileStreaming(fetch(program));
  const style = fetch(sheet).then(answer => answer.text()).then(async text => {
    const all = await new CSSStyleSheet({ baseURL: sheet }).replace(text);
    // A browser takes no font from a sheet within an element, so the page itself gets those.
    const fonts = Array.from(all.cssRules).filter(rule => rule.type === 5).map(rule => rule.cssText).join('');
    if (fonts) document.adoptedStyleSheets = [...document.adoptedStyleSheets, await new CSSStyleSheet({ baseURL: sheet }).replace(fonts)];
    return all;
  });
  class Element extends HTMLElement {
    static formAssociated = is_field;
    #inside = this.attachInternals();
    // What was said to it before its program was there.
    #early = [];
    #has_begun = false;

    static observedAttributes = Object.keys(attributes);

    async connectedCallback() {
      if (this.#has_begun) return;
      this.#has_begun = true;
      // The page can have brought what stands in it already. That goes once the program has made the same.
      const root = this.shadowRoot ?? this.attachShadow({ mode: 'open', delegatesFocus: true });
      root.adoptedStyleSheets = [await style];
      this.program = await open(await module, root, blank, null, text => this.#inside.setFormValue(text));
      for (const one of this.#early.splice(0)) this.program.tell(...one);
    }

    tell(...all) { if (this.program) this.program.tell(...all); else this.#early.push(all); }

    // What a form does with its fields.
    formResetCallback() { if (heard.includes('reset')) this.tell('reset'); }
    formDisabledCallback(is) { if (heard.includes('disabled')) this.tell('disabled', is); }

    attributeChangedCallback() { this.program?.given(this.values()); }

    // Only those that the page gives. The program knows the others.
    values() {
      const all = Object.keys(attributes).filter(name => this.hasAttribute(name));
      return Object.fromEntries(all.map(name => [name, this[name]]));
    }
  }
  for (const [name, kind] of Object.entries(attributes)) {
    Object.defineProperty(Element.prototype, name, {
      get() {
        const text = this.getAttribute(name);
        return kind === 'boolean' ? text !== null : kind === 'number' ? Number(text ?? 0) : text ?? '';
      },
      set(value) {
        if (kind === 'boolean') this.toggleAttribute(name, Boolean(value)); else this.setAttribute(name, value);
      },
    });
  }
  customElements.define(tag, Element);
  return Element;
}
