// Drives `puckc language` as an editor does, without one. PUCKC names the program, or else it is the seed.
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { pathToFileURL } = require('node:url');

const root = path.join(__dirname, '../../..');
const seed = path.join(root, 'bootstrap/seed', process.platform === 'win32' ? 'puckc.exe' : 'puckc');
const folder = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), 'puck language ')));

// How VS Code writes the name of a file: with a small letter for a disk, and `%3A` behind it.
const asCode = uri => uri.replace(/^file:\/\/\/([A-Z]):/, (_, disk) => `file:///${disk.toLowerCase()}%3A`);

class Editor {
  // With [kept] nothing of earlier checks is known, but for what that folder has.
  constructor(options = {}, uriOf = file => pathToFileURL(file).href, kept = undefined, folders = undefined) {
    this.uriOf = uriOf;
    this.next = 1;
    this.waits = new Map();
    this.problems = new Map();
    this.heard = [];
    this.child = spawn(process.env.PUCKC ?? seed, ['language', '--out', path.join(kept ?? folder, 'out')], { cwd: folder, env: { ...process.env, ...(kept ? { PUCK_KEPT_AT: kept } : {}) }, stdio: ['pipe', 'pipe', 'inherit'] });
    this.ended = new Promise(done => this.child.on('exit', code => {
      this.code = code ?? 'killed';
      for (const answer of this.waits.values()) answer({ error: { message: `the server ended with ${this.code}` } });
      this.waits.clear();
      done(code);
    }));
    // What is written to a server that ended says nothing more than its end does.
    this.child.stdin.on('error', () => {});
    let rest = Buffer.alloc(0);
    this.child.stdout.on('data', more => {
      rest = Buffer.concat([rest, more]);
      for (;;) {
        const head = rest.indexOf('\r\n\r\n');
        if (head < 0) return;
        const size = Number(/Content-Length: (\d+)/i.exec(rest.subarray(0, head).toString())[1]);
        if (rest.length < head + 4 + size) return;
        this.take(JSON.parse(rest.subarray(head + 4, head + 4 + size).toString()));
        rest = rest.subarray(head + 4 + size);
      }
    });
    this.ready = this.ask('initialize', { processId: null, rootUri: this.uriOf(folder), ...(folders ? { workspaceFolders: folders.map(one => ({ uri: this.uriOf(one), name: path.basename(one) })) } : {}), capabilities: { textDocument: { completion: { completionItem: { snippetSupport: true } } } }, initializationOptions: options, trace: kept ? 'messages' : 'off' })
      .then(said => { this.can = said.capabilities; this.tell('initialized', {}); });
  }
  take(message) {
    if (message.id !== undefined && !message.method) { this.waits.get(message.id)(message); this.waits.delete(message.id); }
    if (message.method === 'textDocument/publishDiagnostics') this.problems.set(message.params.uri, message.params);
    if (message.method) this.heard.push(message);
    if (message.id !== undefined && message.method) this.send({ id: message.id, result: null });
  }
  send(message) {
    const text = JSON.stringify({ jsonrpc: '2.0', ...message });
    this.child.stdin.write(`Content-Length: ${Buffer.byteLength(text)}\r\n\r\n${text}`);
  }
  tell(method, params) { this.send({ method, params }); }
  ask(method, params) {
    const id = this.next++;
    this.send({ id, method, params });
    return new Promise((done, fail) => this.waits.set(id, answer => answer.error ? fail(new Error(answer.error.message)) : done(answer.result)));
  }
  async until(what, ask) {
    for (const begun = Date.now(); Date.now() - begun < 30000;) {
      const found = await ask();
      if (found) return found;
      if (this.code !== undefined) throw new Error(`the server ended with ${this.code}, before ${what}`);
      await new Promise(done => setTimeout(done, 3));
    }
    throw new Error(`waited too long for ${what}`);
  }
}

class Text {
  constructor(editor, name, text) {
    this.editor = editor;
    this.file = path.join(folder, name);
    this.uri = editor.uriOf(this.file);
    this.text = text;
    this.version = 1;
    fs.mkdirSync(path.dirname(this.file), { recursive: true });
    fs.writeFileSync(this.file, text);
  }
  open() { this.editor.tell('textDocument/didOpen', { textDocument: { uri: this.uri, languageId: 'puck', version: 1, text: this.text } }); return this; }
  place(at) { const front = this.text.slice(0, at).split('\n'); return { line: front.length - 1, character: front.at(-1).length }; }
  at(word, by = 1) { const k = this.text.indexOf(word); assert.ok(k >= 0, word); return this.place(k + by); }
  put(was, now) {
    const k = this.text.indexOf(was);
    assert.ok(k >= 0, was);
    const range = { start: this.place(k), end: this.place(k + was.length) };
    this.text = this.text.slice(0, k) + now + this.text.slice(k + was.length);
    this.editor.tell('textDocument/didChange', { textDocument: { uri: this.uri, version: ++this.version }, contentChanges: [{ range, text: now }] });
  }
  ask(method, more = {}) { return this.editor.ask(method, { textDocument: { uri: this.uri }, ...more }); }
  problems() { const said = this.editor.problems.get(this.uri); return said?.version === undefined || said.version === this.version ? said?.diagnostics : undefined; }
  wrong(code) { return this.editor.until(`${code} in ${this.file}`, () => this.problems()?.find(one => one.code === code)); }
  right() { return this.editor.until(`no mistake in ${this.file}`, () => this.problems()?.length === 0); }
}

module.exports = { root, Editor, Text, asCode, folder };
