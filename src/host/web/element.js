// Registers a Puck interface as a custom element. Live pages that are not components do not load this file.
import { open } from './interface.js';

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
