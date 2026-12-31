// Keeps a page that `HtmlTexts` wrote alive: tells its program what somebody does, and does the steps that come back
// (`Patches`). The page shows and can be read before any of this has arrived.

// The parts in each element of an interface, as its program counts them. What somebody else puts between them later, such
// as an extension of the browser, is in none of these, and neither is what the page puts into a `place`.
const kin = new WeakMap();
const holder = document.createElement('template');
// A page that only takes markup from those it trusts can name this one.
const policy = globalThis.trustedTypes?.createPolicy('puck', { createHTML: text => text });
// `LivePages.Act`, and the events that tell of some.
const acts = { press: 1, write: 2, turn: 3, send: 4, given: 5, begin: 6, key: 7, close: 8, answer: 9, hear: 10, draw: 11 };
const events = { click: acts.press, input: acts.write, change: acts.turn, submit: acts.send };
// `Parts.Key`, by the names that a browser has for them.
const keys = ['', 'Enter', 'Escape', 'Tab', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'PageUp', 'PageDown', 'Home', 'End',
  ...Array.from({ length: 12 }, (_, n) => `F${n + 1}`)];
// `Patches.Wrong`.
const wrongs = ['',
  'the view has more parts or more text than its `Parts.Ui` has room for, so the page stays as it was',
  'the view has more than one part on the outside, so the page stays as it was',
  'a part of the view stands in one that cannot hold it, so the page stays as it was',
  'more was asked for at once than there is room for, so some of it never comes'];
// Where the parts of `LivePages.Told` lie, and how deep parts can stand one in another (`Parts.deepest`).
const deepest = 32, way_at = 8, many_at = way_at + 4 * deepest, most_at = many_at + 4, value_at = most_at + 4;
// The field in which an input method makes a word now, which nobody else may write to.
let composing = null;

function made(html) {
  holder.innerHTML = policy ? policy.createHTML(html) : html;
  return holder.content;
}

// The parts in [element], in the order of the view.
export const parts = element => kin.get(element) ?? [];
// Finds the parts in [element] and in all of them.
function adopt(element) {
  let all = [];
  if (/^(P|LABEL)$/.test(element.tagName)) {
    // Here the words between the elements count too. A comment ends some, which can be none or stand beside others.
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

// Gives [element] the attributes of [other]. What somebody did to it since only goes if the program says something else
// than before, which [flags] tell: 1 for a value, and 2 for being checked, chosen or open.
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
  // The caret stays where it was, as far as there is text.
  const at = focused(field) === field && typeof field.selectionStart === 'number' ? [field.selectionStart, field.selectionEnd] : null;
  field.value = value;
  if (at) field.setSelectionRange(...at.map(one => Math.min(one, value.length)));
}

// The parts under [root] that a selector finds.
const own = (root, selector) => [...root.querySelectorAll(selector)].filter(one => kin.has(one));

// Does [steps] on [top], the part of [root] around all others, and returns the part that is that now.
function apply(root, top, steps, is_drawn = false) {
  if (steps.length === 0) return top;
  // A log shows its last line, unless somebody looked further up.
  const left = new Set(own(root, '[role=log]').filter(log => log.scrollHeight - log.scrollTop - log.clientHeight > 8));
  const had = focused(root);
  const now = walk(root, top, steps);
  // A browser takes the focus from what changes its place.
  if (had && kin.has(had) && focused(root) !== had && root.contains(had)) had.focus({ preventScroll: true });
  settle(root, left, is_drawn);
  return now;
}

// Does what only a browser can for the parts that are there now.
function settle(root, left = new Set(), is_drawn = false) {
  const dialogs = own(root, 'dialog');
  for (const dialog of dialogs) if (!dialog.open) { if (is_drawn) dialog.show(); else dialog.showModal(); }
  if (is_drawn) {
    // A dialog that nobody sees must not take the pointer from the page, so what is behind it goes out of reach here.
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
  // No template takes the tag of the page itself, which only ever gets other attributes.
  const html = () => made(take(new DataView(steps.buffer, steps.byteOffset + at, 4).getUint32((at += 4, 0), true)).replace(/^<body/, '<div'));
  const put = (one, next) => here.insertBefore(one, next?.parentNode === here ? next : null);
  // A dialog that is closed gives the focus back to where it was.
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
        // Where a browser can move something it keeps all that it is in, such as a film that plays.
        if (here.moveBefore && one.parentNode === here && here.isConnected) here.moveBefore(one, next.parentNode === here ? next : null);
        else put(one, next);
        break;
      }
      case 8: {
        // An interface that shows nothing keeps its place.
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

const opened = new WeakSet();

// Starts the program [module], and returns once it answers. It takes over the page that [root] is, or fills [root] if
// that is an empty shadow root. What the program says to the page around it becomes an event of the element that has the
// root, or of the document.
//
// A program that draws has [how] it does that: functions that it calls beside those here, `placed` that it calls to say
// where its live part lies, and `changed`, which hears that there may be something new to draw. [value] hears what a form
// sends for it.
//
// What comes back is `tell(name, ...values)`, which calls the function `hear_<name>` of the interface, the part [root], and
// the files that somebody chose, by the names of their fields.
export async function open(module, root = document.body, blank = {}, how = null, value = () => {}) {
  if (opened.has(root)) throw new Error('an interface is open here already');
  opened.add(root);
  const around = root.host ?? document;
  const is_filled = !how && !(root instanceof ShadowRoot);
  let top = is_filled ? adopt(root) : null;
  const said = [], files = new Map(), waiting = [];
  // What is asleep takes no answers, since nobody sees it: these wait until it wakes up.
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

  // A browser counts no further than this at once.
  const farthest = 2 ** 31 - 1;
  function wait(milliseconds, then) {
    if (milliseconds > farthest) setTimeout(() => wait(milliseconds - farthest, then), farthest); else setTimeout(then, milliseconds);
  }
  const answer = (...all) => { if (is_asleep) missed.push(all); else ask(acts.answer, ...all); };

  async function get(address) {
    if (address === '') throw new Error('not an address');
    const answer = await fetch(new URL(address, document.baseURI));
    if (!answer.ok) throw new Error(`${answer.status} ${answer.statusText}`);
    // No more of it is taken than there is room for.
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

  // Asks the program what becomes of something: 0 if nobody waits for it, and 2 if two blanks are to be written.
  function ask(act, way = [], value = '', many = undefined) {
    if (is_dead) return 0;
    if (is_busy) {
      // Whoever hears of a step can say something in turn, which has to wait for the last one.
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
      // What it would show from here on could be anything, so the page stays as it is.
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

  // The way from the part around all to [element], or null if that is none of its parts.
  function way_to(element) {
    const way = [];
    for (let one = element; one !== top;) {
      // Something that translates a page can put an element of its own around one of these.
      let up = one?.parentNode;
      while (up && !parts(up).includes(one)) up = up.parentNode;
      if (!up) return null;
      way.unshift(parts(up).indexOf(one));
      one = up;
    }
    return way.length > deepest ? null : way;
  }

  // The part that somebody pressed, which can hold something that is none.
  const part_of = event => event.composedPath().find(one => kin.has(one));
  // The part that something else happened to. What happens to a field of somebody else is not for this interface.
  const own_of = event => kin.has(event.target) ? event.target : null;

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
      if (read < value.length) write(element, value = value.slice(0, read));
    }
    return ask(act, way, value);
  }

  const has_choice = element => element?.tagName === 'SELECT' || /^(checkbox|radio|file)$/.test(element?.type);
  for (const [name, act] of Object.entries(events)) {
    root.addEventListener(name, event => {
      const element = act === acts.press ? part_of(event) : own_of(event);
      if (act === (has_choice(element) ? acts.write : acts.turn)) return;
      // Whoever holds one of these wants the link in a place of its own.
      if (act === acts.press && (event.ctrlKey || event.metaKey || event.shiftKey) && element?.closest?.('a')) return;
      if (hear(act, element)) event.preventDefault();
    });
  }
  root.addEventListener('compositionstart', event => { composing = event.target; });
  root.addEventListener('compositionend', event => {
    composing = null;
    hear(acts.write, own_of(event));
  });
  // One that draws hears the keys itself.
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

  // The first time it only makes its tree, and says how long a value can be.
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
  // Texts that are too long together are cut, the longest ones first.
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
    // Somebody was faster than the program, or the browser filled in what stood there before.
    for (const one of own(root, 'input, textarea, select')) {
      if (one.type === 'file') continue;
      const is_other = one.tagName === 'SELECT'
        ? one.selectedIndex !== Math.max(0, [...one.options].findIndex(option => option.defaultSelected))
        : one.type === 'radio' ? one.checked && !one.defaultChecked
        : one.type === 'checkbox' ? one.checked !== one.defaultChecked : one.value !== one.defaultValue;
      if (is_other) hear(has_choice(one) ? acts.turn : acts.write, one);
    }
  } else {
    // The whole of it takes the place of what stood there.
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

// Makes an element [tag] of the program and the style sheet at two addresses. [attributes] has what each is where the page
// does not say it: a boolean, a number or a text. Each is a property too, and what the program says becomes an event of
// the element. [heard] names what it hears, and [is_field] says whether it has a value for a form.
export function define(tag, program, sheet, attributes, blank, heard = [], is_field = false) {
  let module = null;
  // One that does not come is asked for again by the next element.
  const program_of = () => module ??= WebAssembly.compileStreaming(fetch(program)).catch(why => {
    module = null;
    throw why;
  });
  program_of().catch(() => {});
  const style = fetch(sheet).then(answer => answer.text()).then(async text => {
    const all = await new CSSStyleSheet({ baseURL: sheet }).replace(text);
    // A browser takes no font from a sheet within an element, so the page itself gets those.
    const fonts = Array.from(all.cssRules).filter(rule => rule.type === 5).map(rule => rule.cssText).join('');
    if (fonts) document.adoptedStyleSheets = [...document.adoptedStyleSheets, await new CSSStyleSheet({ baseURL: sheet }).replace(fonts)];
    return all;
  });
  // What an attribute says, in the type of its own. HTML knows no capitals in their names.
  const read = (element, name) => {
    const text = element.getAttribute(name.toLowerCase()), none = attributes[name];
    return typeof none === 'boolean' ? text !== null : text === null ? none : typeof none === 'number' ? Number(text) : text;
  };
  class Element extends HTMLElement {
    static formAssociated = is_field;
    #inside = this.attachInternals();
    // What was said to it before its program was there.
    #early = [];
    #has_begun = false;
    // What a form sends for it now.
    #sent = null;

    static observedAttributes = Object.keys(attributes).map(name => name.toLowerCase());

    async connectedCallback() {
      this.program?.sleep(false);
      if (this.#has_begun) return;
      this.#has_begun = true;
      // A page can have set these before anybody knew what the element is.
      for (const name of Object.keys(attributes)) {
        if (!Object.hasOwn(this, name)) continue;
        const value = this[name];
        delete this[name];
        this[name] = value;
      }
      // The page can have brought what stands in it already. That goes once the program has made the same.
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

    // What a form does with its fields.
    formResetCallback() { if (heard.includes('reset')) this.tell('reset'); }
    formDisabledCallback(is) { if (heard.includes('disabled')) this.tell('disabled', is); }

    attributeChangedCallback() { this.program?.given(this.values()); }

    // Only those that the page gives. The program knows the others.
    values() {
      const all = Object.keys(attributes).filter(name => this.hasAttribute(name.toLowerCase()));
      return Object.fromEntries(all.map(name => [name, read(this, name)]));
    }

    // Of a field, `value` is the one that it has now, as with those of the browser.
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
