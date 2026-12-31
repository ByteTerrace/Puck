// Keeps a page that `HtmlTexts` wrote alive: tells its program what somebody does, and does the steps that come back
// (`Patches`). The page shows and can be read before any of this has arrived.

// The parts in an element. In a line of text the words between them count too.
const parts = element => /^(P|LABEL)$/.test(element.tagName) ? element.childNodes : element.children;
const holder = document.createElement('template');
const acts = { click: 1, input: 2, change: 3, submit: 4 };
// `LivePages.most_value`, and how deep parts can stand one in another (`Parts.deepest`).
const most = 65536, deepest = 32;

function made(html) {
  holder.innerHTML = html;
  return holder.content;
}

// Gives [element] the attributes of [other]. What somebody typed since is only written over if the program says so.
function dress(element, other) {
  for (const name of element.getAttributeNames()) {
    if (!other.hasAttribute(name) && !/^(data-|style$)/.test(name)) element.removeAttribute(name);
  }
  for (const { name, value } of other.attributes) {
    if (element.getAttribute(name) !== value) element.setAttribute(name, value);
  }
  if ('checked' in element) element.checked = other.checked;
  if (element.type !== 'checkbox' && element.type !== 'radio' && element.tagName === 'INPUT') write(element, other.value);
}
function write(field, value) { if (field.value !== value) field.value = value; }

// Does [steps] on the page, from [root] on.
export function apply(root, steps) {
  const text = new TextDecoder();
  let at = 0, here = root;
  const number = () => {
    let sum = 0, by = 1, byte;
    do { byte = steps[at++]; sum += (byte & 127) * by; by *= 128; } while (byte > 127);
    return sum;
  };
  const take = count => text.decode(steps.subarray(at, at += count));
  const html = () => made(take(new DataView(steps.buffer, steps.byteOffset + at, 4).getUint32((at += 4, 0), true)));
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
      case 6: parts(here)[number()].remove(); break;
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

// Starts the program [module], and returns once it answers. It takes over the page that [root] is, or fills [root] if
// that is an empty shadow root. [says] hears what the program tells the page around it.
export async function open(module, root = document.body, says = () => {}) {
  const { run, memory, state } = await load(module, bytes => ({
    ui: {
      apply: (from, count) => apply(root, bytes(from, count)),
      tell: (from, count) => says(JSON.parse(new TextDecoder().decode(bytes(from, count)))),
    },
  }));

  // Tells the program what happened to [element]: whether it waited for that.
  const tell = (act, element = root, value = '') => {
    const way = [];
    for (let one = element; one !== root; one = one.parentNode) {
      if (!one) return false;
      way.unshift([].indexOf.call(parts(one.parentNode ?? root), one));
    }
    if (way.length > deepest) return false;
    const told = new DataView(memory.buffer, state);
    told.setUint32(0, act, true);
    told.setUint32(4, way.length, true);
    way.forEach((nth, k) => told.setUint32(8 + 4 * k, nth, true));
    const { written } = new TextEncoder().encodeInto(value, new Uint8Array(memory.buffer, state + 12 + 4 * deepest, most));
    told.setUint32(8 + 4 * deepest, written, true);
    return run() === 1;
  };
  for (const [name, act] of Object.entries(acts)) {
    root.addEventListener(name, event => {
      const element = event.target;
      const is_box = /^(checkbox|radio)$/.test(element.type);
      if (is_box ? act !== 3 : act === 3) return;
      const value = is_box ? (element.checked ? 'on' : '') : (element.value ?? '');
      if (tell(act, element, String(value))) event.preventDefault();
    });
  }
  run();
  const given = (values, act = 5) => tell(act, root, Object.entries(values).map(([name, value]) => `${name}\0${value}\0`).join(''));
  if (root instanceof ShadowRoot) {
    given(root.host.values(), 6);
    root = root.firstElementChild;
  }
  return { given };
}

// Makes an element [tag] of the program and the style sheet at two addresses. [attributes] says of each what it is:
// 'boolean', 'number' or 'string'. Each is a property too, and what the program says becomes an event of the element.
export function define(tag, program, sheet, attributes) {
  const module = WebAssembly.compileStreaming(fetch(program));
  const style = fetch(sheet).then(answer => answer.text()).then(async text => {
    const all = await new CSSStyleSheet({ baseURL: sheet }).replace(text);
    // A browser takes no font from a sheet within an element, so the page itself gets those.
    const fonts = Array.from(all.cssRules).filter(rule => rule.type === 5).map(rule => rule.cssText).join('');
    if (fonts) document.adoptedStyleSheets = [...document.adoptedStyleSheets, await new CSSStyleSheet({ baseURL: sheet }).replace(fonts)];
    return all;
  });
  class Element extends HTMLElement {
    static observedAttributes = Object.keys(attributes);

    async connectedCallback() {
      if (this.shadowRoot) return;
      const root = this.attachShadow({ mode: 'open', delegatesFocus: true });
      root.adoptedStyleSheets = [await style];
      this.program = await open(await module, root, said => {
        const [type, detail] = typeof said === 'string' ? [said, null] : Object.entries(said)[0];
        this.dispatchEvent(new CustomEvent(type, { detail, bubbles: true, composed: true }));
      });
    }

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
