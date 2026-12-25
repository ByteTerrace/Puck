// Drives `puckc language` as an editor does, without one. PUCKC names the program, or else it is the seed.
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const { after, test } = require('node:test');

const root = path.join(__dirname, '../../..');
const seed = path.join(root, 'bootstrap/seed', process.platform === 'win32' ? 'puckc.exe' : 'puckc');
const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'puck language '));

// How VS Code writes the name of a file: with a small letter for a disk, and `%3A` behind it.
const asCode = uri => uri.replace(/^file:\/\/\/([A-Z]):/, (_, disk) => `file:///${disk.toLowerCase()}%3A`);

class Editor {
  constructor(options = {}, uriOf = file => pathToFileURL(file).href) {
    this.uriOf = uriOf;
    this.next = 1;
    this.waits = new Map();
    this.problems = new Map();
    this.heard = [];
    this.child = spawn(process.env.PUCKC ?? seed, ['language', '--out', path.join(folder, 'out')], { cwd: folder, stdio: ['pipe', 'pipe', 'inherit'] });
    this.ended = new Promise(done => this.child.on('exit', done));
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
    this.ready = this.ask('initialize', { processId: null, rootUri: this.uriOf(folder), capabilities: { textDocument: { completion: { completionItem: { snippetSupport: true } } } }, initializationOptions: options })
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

const editor = new Editor({ triesOnSave: true });
const sums = new Text(editor, 'src/sums.puck', '/// Sums.\nmodule Sums\n\n/// Adds [a] and 1.\nexport positional fn next(a: u32 in 0..=100) -> u32 in 1..=101 { return a + 1 }\n\n/// A pair.\nexport struct Pair { first: u32 = 0 second: u32 = 0 }\n\n/// Both of [of] together.\nexport fn both(of: &Pair) -> u32 { return sat(of.first + of.second) }\n');
const counts = new Text(editor, 'src/counts.puck', 'module Counts\nimport Sums\n\n/// Twice 😀 what [n] is.\nexport positional fn twice(n: u32 in 0..=9) -> u32 {\n  let more = Sums.next(n)\n  return more * 2\n}\n\nexample { twice(1) == 4 }\n');
after(async () => { await editor.ask('shutdown'); editor.tell('exit'); assert.equal(await editor.ended, 0); fs.rmSync(folder, { recursive: true, force: true }); });

test('a program without a mistake has none', async () => {
  await editor.ready;
  counts.open();
  await editor.until('the first check', async () => await counts.ask('textDocument/hover', { position: counts.at('next(n)') }));
  await counts.right();
});

test('a name shows how it is declared, and what a value is there', async () => {
  const card = await counts.ask('textDocument/hover', { position: counts.at('next(n)') });
  assert.match(card.contents.value, /positional fn next\(a: u32 in 0\.\.=100\)/);
  assert.match(card.contents.value, /Adds `a` and 1\./);
  assert.match((await counts.ask('textDocument/hover', { position: counts.at('(n)') })).contents.value, /n: u32 in 0\.\.=9/);
});

test('it leads to where it is declared, and to all its uses', async () => {
  const to = await counts.ask('textDocument/definition', { position: counts.at('next(n)') });
  assert.equal(to.uri, sums.uri);
  assert.deepEqual(to.range.start, sums.at('next', 0));
  assert.equal((await counts.ask('textDocument/references', { position: counts.at('next(n)'), context: { includeDeclaration: true } })).length, 2);
});

test('a mistake shows and brings its fix', async () => {
  counts.put('return more', 'return mroe');
  const one = await counts.wrong('N001');
  const fixes = await counts.ask('textDocument/codeAction', { range: one.range, context: { diagnostics: [one] } });
  assert.equal(fixes[0].edit.changes[counts.uri][0].newText, 'more');
  counts.put('return mroe', 'return more');
  await counts.right();
});

test('a text that is half written has completions and is nobody else\'s mistake', async () => {
  counts.put('  return more', '  let pair = Sums.Pair()\n  let all = pair.\n  return more');
  const all = await counts.ask('textDocument/completion', { position: counts.at('pair.\n', 5) });
  assert.deepEqual(all.items.map(one => one.label).sort(), ['both', 'first', 'second']);
  assert.ok((await counts.ask('textDocument/documentSymbol'))[0].children.some(one => one.name === 'twice'));
  counts.put('  let pair = Sums.Pair()\n  let all = pair.\n', '  let all = Sums.both(\n');
  const call = await counts.ask('textDocument/signatureHelp', { position: counts.at('both(', 5) });
  assert.match(call.signatures[0].label, /both\(of: &Pair\) -> u32/);
  counts.put('  let all = Sums.both(\n', '');
  await counts.right();
});

test('what a change does to another file shows after a while', async () => {
  sums.open();
  sums.put('fn next(a', 'fn following(a');
  await editor.until('the mistake in the other file', () => counts.problems()?.length > 0);
  sums.put('fn following(a', 'fn next(a');
  await counts.right();
});

test('a new name goes everywhere, and one that is taken nowhere', async () => {
  const all = await counts.ask('textDocument/rename', { position: counts.at('next(n)'), newName: 'following' });
  assert.deepEqual(Object.keys(all.changes).sort(), [counts.uri, sums.uri].sort());
  await assert.rejects(counts.ask('textDocument/rename', { position: counts.at('next(n)'), newName: 'both' }), /already declared/);
  const local = await counts.ask('textDocument/rename', { position: counts.at('more'), newName: 'most' });
  assert.equal(local.changes[counts.uri].length, 2);
  // What a module keeps to itself: its uses, its declaration and the link in a comment.
  counts.put('example {', '// How many there are.\nconst many: u32 = 3\n\n/// Gives [many].\nexport fn all() -> u32 { return many }\n\nexample {');
  await counts.right();
  await counts.ask('textDocument/semanticTokens/full');
  const own = await counts.ask('textDocument/rename', { position: counts.at('many:'), newName: 'most' });
  assert.equal(own.changes[counts.uri].length, 3);
});

test('the layout is that of `puckc format`', async () => {
  counts.put('  return more * 2', '    return   more*2');
  const [edit] = await counts.ask('textDocument/formatting', { options: { tabSize: 8, insertSpaces: false } });
  assert.ok(edit);
  counts.put('    return   more*2', '  return more * 2');
  assert.deepEqual(await counts.ask('textDocument/formatting', { options: {} }), []);
});

test('a block is tried where it stands', async () => {
  const [one] = await counts.ask('puck/blocks');
  assert.equal(one.word, 'example');
  assert.equal((await counts.ask('puck/try', { line: one.range.start.line })).passed, true);
  counts.put('== 4', '== 5');
  const failed = await counts.ask('puck/try', { line: one.range.start.line });
  assert.equal(failed.passed, false);
  assert.match(failed.failures[0].message, /Observed 4 is not 5/);
  counts.put('== 5', '== 4');
  editor.tell('textDocument/didSave', { textDocument: { uri: counts.uri } });
  const tried = await editor.until('the blocks after saving', () => editor.heard.find(message => message.method === 'puck/tried'));
  assert.equal(tried.params.passed, true);
  await counts.right();
});

test('a file that comes and goes changes the program', async () => {
  const more = new Text(editor, 'src/more.puck', 'module More\n\n/// Three.\nexport const three: u32 = 3\n');
  editor.tell('workspace/didChangeWatchedFiles', { changes: [{ uri: more.uri, type: 1 }] });
  counts.put('import Sums\n', 'import More\nimport Sums\n');
  counts.put('return more * 2', 'return more * 2 + More.three');
  counts.put('== 4', '== 7');
  await counts.right();
  await editor.until('the new module', async () => await counts.ask('textDocument/definition', { position: counts.at('three') }));
  fs.rmSync(more.file);
  editor.tell('workspace/didChangeWatchedFiles', { changes: [{ uri: more.uri, type: 3 }] });
  await editor.until('a mistake without it', () => counts.problems()?.length > 0);
});

test('a file has the name that VS Code gives it, whether it is open or not', async () => {
  const other = new Editor({}, file => asCode(pathToFileURL(file).href));
  try {
    await other.ready;
    const below = new Text(other, 'names/below.puck', '/// Below.\nmodule Below\n\n/// Three.\nexport const three: u32 = 3\n');
    const above = new Text(other, 'names/above.puck', 'module Above\nimport Below\n\n/// Three more.\nexport const six: u32 = Below.three + 3\n\nexample { six == 6 }\n').open();
    await above.right();
    const to = await other.until('the declaration', () => above.ask('textDocument/definition', { position: above.at('three') }));
    assert.equal(to.uri, below.uri);
    below.open();
    below.put('three: u32', 'four: u32');
    await other.until('the mistake above', () => above.problems()?.length > 0);
    below.put('four: u32', 'three: u32');
    await above.right();
    for (const uri of other.problems.keys()) assert.equal(uri, asCode(uri));
  } finally {
    // An editor that is gone says nothing more, and the server goes too.
    other.child.stdin.end();
    await other.ended;
  }
});

test('a text with the line ends of Windows is right, and keeps its places', async () => {
  const text = 'module Ends\r\n\r\n/// Four.\r\nexport const four: u32 = 4\r\n\r\nexample { four == 4 }\r\n';
  const ends = new Text(editor, 'ends/ends.puck', text).open();
  await ends.right();
  ends.put('four ==', 'fuor ==');
  const one = await ends.wrong('N001');
  assert.deepEqual(one.range.start, { line: 5, character: 10 });
  ends.put('fuor ==', 'four ==');
  await ends.right();
});

test('what the first look cannot know waits for the check of all', async () => {
  const other = new Editor();
  try {
    await other.ready;
    new Text(other, 'first/user.puck', 'module User\nimport Used\n\nfn all() -> u32 { return Used.five }\n\nexample { all() == Used.five }\n');
    const used = new Text(other, 'first/used.puck', '/// Used.\nmodule Used\n\n/// Five.\nexport const five: u32 = 5\n').open();
    const context = { includeDeclaration: true };
    assert.equal((await used.ask('textDocument/references', { position: used.at('five'), context })).length, 3);
    // A mistake that only a block of a file has which nobody opened.
    used.put('five: u32', 'fvie: u32');
    const user = other.uriOf(path.join(folder, 'first/user.puck'));
    await other.until('both mistakes there', () => other.problems.get(user)?.diagnostics.length === 1);
    used.put('fvie: u32', 'five: u32');
    await other.until('none there', () => other.problems.get(user)?.diagnostics.length === 0);
  } finally {
    other.child.stdin.end();
    await other.ended;
  }
});
