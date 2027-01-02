// Holds `puckc language` against `puckc check` over drawn sessions: edits, openings, closings, files that change, go and
// come under it, and questions at any place. What the editor shows in the end has to be what the command says of the
// same texts (with the one case that [Session.checked] writes down), every answer has to name places that are there, and the server has to leave when it is told to.
//   node test/drawn.js [seed] [sessions] [steps]      PUCKC names the program ([puckc.js]).
const { execFile, spawn } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { pathToFileURL, fileURLToPath } = require('node:url');
const puckc = require('./puckc.js');
const { unended, differences } = require('./judge.js');

const wait = time => new Promise(done => setTimeout(done, time));

const programs = {
  'sums.puck': '/// Sums, and é too.\nmodule Sums\n\n/// The most that [next] takes.\nexport const most: u32 = 100\n\n/// Adds [a] and 1.\nexport positional fn next(a: u32 in 0..=100) -> u32 in 1..=101 { return a + 1 }\n\nexample { next(1) == 2 }\n\n/// A pair.\nexport struct Pair {\n  first: u32 = 0   /// One,\n  second: u32 = 0  /// and the other.\n}\n\n/// Both of [of] together.\nexport fn both(of: &Pair) -> u32 { return sat(of.first + of.second) }\n\n/// A way 😀.\nexport enum Way: u8 { up = 0 down = 1 }\n\n/// The other one.\nexport positional fn other(way: Way) -> Way {\n  match way {\n    up { return .down }\n    down { return .up }\n  }\n}\n\nproperty(way: Way) { other(other(way)) == way }\n',
  'counts.puck': 'module Counts\nimport Sums\n\n/// Twice 😀 what [n] is.\nexport positional fn twice(n: u32 in 0..=9) -> u32 {\n  let more = Sums.next(n)\n  let 𝑛o: u32 = 0\n  return more * 2\n}\n'.replace("  let 𝑛o: u32 = 0\n", '') + '\nexample { twice(1) == 4 }\n\n/// Counts what is set in [of].\nexport fn set(of: [u8]) -> u32 {\n  var count: u32 = 0\n  // é, 😀 and more.\n  for c in of { if c != 0 { sat(count += 1) } }\n  return count\n}\n\nexample { set(of = "a😀") == 5 }\n',
  'pairs.puck': 'module Pairs\nimport Counts\nimport Sums\n\nconst none_of: Sums.Pair = Sums.Pair()\n// Changes with another module.\nconst left: u32 = 5 - Counts.twice(1)\nconst past: u32 = Sums.next(left)\n\n/// Makes one of [a].\nexport fn make(a: u32 in 0..=9) -> Sums.Pair {\n  var made = none_of\n  made.first = Counts.twice(a)\n  if a > 3 { made.second = Sums.most } else { made.second = a }\n  return made\n}\n\nexample {\n  let made = stack(make(a = 1))\n  Sums.both(of = &made) == 5 and past == left + 1\n}\n\n/// The greater of two.\nexport fn greater(a: T, b: T) -> T where T in unsigned { return if a > b then a else b }\n\nproperty(a: u8, b: u8) { greater(a = a, b = b) >= a }\n',
  'alone.puck': '/// Nobody needs it.\nmodule Alone\n\n/// Five.\nexport const five: u32 = 5\n\nexample { five == 5 }\n',
  'ferry.puck': 'module Ferry\ninput wind: u32?\nexport state { speed: u32 = 0 }\ntick { speed = wind else 0 }\n\nworld river {\n  rate 60\n  port wind from lake.speed\n  Ferry(wind = wind)\n  export speed = Ferry.speed\n  budget { cpu 64 KiB, gpu 1 MiB }\n}\n\nworld lake {\n  rate 60\n  port gust from river.speed\n  slow: Ferry(wind = gust)\n  export speed = slow.speed\n  budget { cpu 64 KiB, gpu 1 MiB }\n}\n',
};
// A world with a mistake that only the check of worlds finds: nothing has the name that an input is given.
const wrong_ferry = programs['ferry.puck'].replace('Ferry(wind = wind)', 'Ferry(wind = other)');

let state = 1;
const draw = below => { state = (state * 48271) % 2147483647; return state % below; };
const one_of = list => list[draw(list.length)];
const words = ['Sums', 'Pairs', 'Counts', 'next', 'most', 'twice', 'a', 'n', 'zz', '0', '1', '99', '300', 'u32', 'u8', '{', '}', '(', ')', '.', ',', '==', '+', '-', '"', '//', '///', '\n', 'let x = 1', 'return', 'module Zz', 'import Alone', 'import Sums', 'Way', 'é', '😀', ' ', 'if', 'export ', 'true', 'Sums.next(1)', 'example { 1 == 2 }', '[nobody]'];

// The text without each block of tests in which one of the places [mistakes] lies, with blanks in its place, and where the
// first of these begins. A block goes to the last brace that closes in front of the next line that begins an item, or
// else to that line.
function without_torn(text, mistakes) {
  const item = /^ *(\/\/\/|(module|interface|world|node|unsafe|import|input|state|random|const|struct|enum|flags|begin|tick|migrate|fn|positional|discrete|export|foreign|cell|entry|pass|example|property|identity|workload|script|rules)(?= +[A-Za-z_]| *\{| *\())/gm;
  const lines = [...text.matchAll(item)].map(x => x.index);
  let at, now = text;
  for (const { index: begin } of text.matchAll(/example|property|identity/g)) {
    // The word of a test stands at the front of its line, or in front of its brace; not in a comment, and not where
    // it stands for a type or a value.
    const before = text.slice(text.lastIndexOf('\n', begin) + 1, begin);
    const is_front = /^[ (]*$|\}\W*$/.test(before), is_braced = /^\w* *\{/.test(text.slice(begin));
    if (!is_front && (!is_braced || before.includes('//') || /([:=,>]|\b(let|var|const)) *$/.test(before))) continue;
    const next = lines.find(x => x > begin) ?? text.length;
    const closed = text.lastIndexOf('}', next - 1);
    const end = closed > begin ? closed + 1 : next;
    // A mistake at the word itself, where the word stands in a line of code, is one of that code.
    if (!mistakes.some(m => (is_front ? m >= begin : m > begin) && m <= end)) continue;
    at ??= begin;
    now = now.slice(0, begin) + now.slice(begin, end).replace(/[^\r\n]/gu, c => ' '.repeat(Buffer.byteLength(c))) + now.slice(end);
  }
  return { text: now, at };
}

let server;  // for what is said of a fault
class Fault extends Error {}

class Session {
  puckc = puckc;
  constructor(seed) {
    state = (seed * 7919) % 2147483646 + 1;
    for (let k = 0; k < 5; k++) draw(2);
    this.seed = seed;
    this.said = [];
    this.folder = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), 'puck drawn ')));
    this.here = path.join(this.folder, one_of(['here', 'a b', 'é😀', 'x%20y#z']));
    fs.mkdirSync(this.here);
    this.ends = one_of(['\n', '\n', '\r\n']);
    this.texts = new Map(Object.entries(programs).map(([name, text]) => [name, text.replaceAll('\n', this.ends)]));
    this.disk = new Map(this.texts);
    this.base = new Map(this.texts);
    this.open = new Map();
    this.shown = new Map();
    this.waits = new Map();
    this.next = 1;
    for (const [name, text] of this.texts) fs.writeFileSync(path.join(this.here, name), text);
    this.kept = path.join(os.tmpdir(), 'puck drawn kept');
    const child = this.child = spawn(puckc, ['language', '--out', path.join(this.kept, 'out')], { cwd: this.folder, stdio: ['pipe', 'pipe', 'pipe'] });
    this.words = '';
    child.stderr.on('data', more => this.words += more);
    child.stdin.on('error', () => {});
    this.ended = new Promise(done => child.on('exit', (code, signal) => { this.code = code ?? signal; done(); }));
    let rest = Buffer.alloc(0);
    child.stdout.on('data', more => {
      rest = Buffer.concat([rest, more]);
      for (;;) {
        const head = rest.indexOf('\r\n\r\n');
        if (head < 0) return;
        const size = Number(/^Content-Length: (\d+)$/.exec(rest.subarray(0, head).toString())?.[1]);
        if (!(size > 0)) { this.fault = 'a letter without a length: ' + rest.subarray(0, 80); return; }
        if (rest.length < head + 4 + size) return;
        const text = rest.subarray(head + 4, head + 4 + size).toString();
        rest = rest.subarray(head + 4 + size);
        try { this.take(JSON.parse(text)); } catch (x) { this.fault ??= `${x.message} in ${text.slice(0, 300)}`; }
      }
    });
  }
  name(uri) { try { return path.relative(this.here, fileURLToPath(uri)).replaceAll('\\', '/'); } catch { return uri; } }
  uri(name) { return pathToFileURL(path.join(this.here, name)).href.replace(/^file:\/\/\/([A-Z]):/, (_, disk) => `file:///${disk.toLowerCase()}%3A`); }
  take(message) {
    if (message.method === 'textDocument/publishDiagnostics') {
      const { uri, version, diagnostics } = message.params;
      if (uri !== this.uri(this.name(uri))) throw new Fault(`another name for a file: ${uri}`);
      this.shown.set(this.name(uri), { version, diagnostics });
    } else if (message.method && message.id !== undefined) {
      this.send({ id: message.id, result: null });
    } else if (message.id !== undefined) {
      const ask = this.waits.get(message.id);
      this.waits.delete(message.id);
      if (!ask) throw new Fault(`an answer to nothing: ${message.id}`);
      if (message.error && message.error.code === -32601) throw new Fault(`${ask.method} is unknown`);
      if (!message.error) this.verify(ask, message.result);
    }
  }
  // Every place in an answer lies in the text that was there when somebody asked.
  verify(ask, result) {
    const inside = (uri, range) => {
      const name = this.name(uri);
      const text = ask.texts.get(name) ?? (fs.existsSync(fileURLToPath(uri)) ? fs.readFileSync(fileURLToPath(uri), 'utf8') : undefined);
      const bad = why => { throw new Fault(`${ask.method} at ${JSON.stringify(ask.place)} of ${ask.name}: ${why} ${JSON.stringify(range)} in ${name}`); };
      if (text === undefined) bad('a place in no file');
      const lines = text.split('\n');
      for (const at of [range.start, range.end]) {
        if (at.line >= lines.length || at.character > lines[at.line].length) bad('no such place');
        if (/^[\uDC00-\uDFFF]/.test(lines[at.line].slice(at.character))) bad('half of a letter');
      }
      if (range.end.line < range.start.line || (range.end.line === range.start.line && range.end.character < range.start.character)) bad('an end in front of its start');
      return range.start.line === range.end.line ? lines[range.start.line].slice(range.start.character, range.end.character) : undefined;
    };
    const own = this.uri(ask.name);
    const visit = (x, uri) => {
      if (!x || typeof x !== 'object') return;
      if (Array.isArray(x)) { for (const y of x) visit(y, uri); return; }
      if (x.changes) { for (const [at, edits] of Object.entries(x.changes)) visit(edits, at); return; }
      const at = typeof x.uri === 'string' ? x.uri : uri;
      if (x.start?.line !== undefined && x.end?.line !== undefined) inside(at, x);
      for (const [key, y] of Object.entries(x)) if (key !== 'data') visit(y, at);
    };
    visit(result, own);
    if (ask.method === 'textDocument/references' || ask.method === 'textDocument/documentHighlight') {
      const names = new Set((result ?? []).map(x => inside(x.uri ?? own, x.range)));
      if (names.size > 1) throw new Fault(`${ask.method} at ${JSON.stringify(ask.place)} of ${ask.name} finds ${[...names].join(' and ')}`);
    }
    if (ask.method === 'textDocument/semanticTokens/full') {
      const lines = ask.texts.get(ask.name).split('\n');
      let line = 0, column = 0;
      for (let k = 0; k < (result?.data.length ?? 0); k += 5) {
        const [down, right, length] = result.data.slice(k);
        line += down;
        column = down ? right : column + right;
        const name = lines[line]?.slice(column, column + length) ?? '';
        if (!/^[A-Za-z_][A-Za-z_0-9]*$/.test(name)) throw new Fault(`a colour for ${JSON.stringify(name)} at ${line}:${column} of ${ask.name}`);
      }
    }
  }
  send(message) {
    const text = JSON.stringify({ jsonrpc: '2.0', ...message });
    this.child.stdin.write(`Content-Length: ${Buffer.byteLength(text)}\r\n\r\n${text}`);
  }
  log(...what) { this.said.push(what.map(x => typeof x === 'string' ? x : JSON.stringify(x)).join(' ')); }
  now() { return new Map([...this.disk].map(([name, text]) => [name, this.open.has(name) ? this.texts.get(name) : text]).concat([...this.open.keys()].map(name => [name, this.texts.get(name)]))); }
  ask(method, name, place, more = {}) {
    const id = this.next++;
    this.waits.set(id, { method, name, place, texts: this.now(), since: Date.now() });
    this.send({ id, method, params: { textDocument: { uri: this.uri(name) }, ...(place ? { position: place } : {}), ...more } });
  }
  place(text, at) { const front = text.slice(0, at).split('\n'); return { line: front.length - 1, character: front.at(-1).length }; }
  start_at(name) {
    this.open.set(name, 1);
    this.texts.set(name, this.disk.get(name) ?? '');
    this.log('open', name);
    this.send({ method: 'textDocument/didOpen', params: { textDocument: { uri: this.uri(name), languageId: 'puck', version: 1, text: this.texts.get(name) } } });
  }
  put(name, from, to, now) {
    const text = this.texts.get(name);
    // An editor never cuts a letter or the end of a line in two.
    const whole = at => (/^[\uDC00-\uDFFF]/.test(text.slice(at)) || (text[at] === '\n' && text[at - 1] === '\r') ? at - 1 : at);
    from = whole(from); to = Math.max(from, whole(to));
    const range = { start: this.place(text, from), end: this.place(text, to) };
    this.texts.set(name, text.slice(0, from) + now + text.slice(to));
    this.open.set(name, this.open.get(name) + 1);
    this.log('put', name, from, to, now);
    const changes = draw(8) ? [{ range, text: now }] : [{ text: this.texts.get(name) }];
    this.send({ method: 'textDocument/didChange', params: { textDocument: { uri: this.uri(name), version: this.open.get(name) }, contentChanges: changes } });
  }
  set_text(name, now) { if (this.texts.get(name) !== now) this.put(name, 0, this.texts.get(name).length, now); }
  write(name, text) {
    const file = path.join(this.here, name), had = this.disk.has(name);
    if (text === undefined) { fs.rmSync(file, { force: true }); this.disk.delete(name); } else { fs.writeFileSync(file, text); this.disk.set(name, text); }
    this.log('disk', name, text === undefined ? 'gone' : 'written');
    this.send({ method: 'workspace/didChangeWatchedFiles', params: { changes: [{ uri: this.uri(name), type: text === undefined ? 3 : had ? 2 : 1 }] } });
  }
  question() {
    const name = one_of([...this.open.keys()]);
    const text = this.texts.get(name);
    const names = [...text.matchAll(/[A-Za-z_][A-Za-z_0-9]*/g)];
    const at = names.length && draw(4) ? one_of(names).index : draw(text.length + 1);
    const place = this.place(text, /^[\uDC00-\uDFFF]/.test(text.slice(at)) ? at - 1 : at);
    const method = one_of(['hover', 'definition', 'references', 'documentHighlight', 'completion', 'signatureHelp', 'prepareRename', 'rename', 'documentSymbol', 'foldingRange', 'semanticTokens/full', 'formatting', 'codeAction', 'codeLens']);
    this.log('ask', method, name, place);
    const whole = ['documentSymbol', 'foldingRange', 'semanticTokens/full', 'codeLens'].includes(method);
    const more = { references: { context: { includeDeclaration: draw(2) === 1 } }, rename: { newName: one_of(['fresh', 'Fresh', 'most', 'if', '9']) }, formatting: { options: { tabSize: 2, insertSpaces: true } }, codeAction: { range: { start: place, end: place }, context: { diagnostics: [] } } }[method] ?? {};
    this.ask('textDocument/' + method, name, whole || method === 'formatting' || method === 'codeAction' ? undefined : place, more);
  }
  step() {
    const names = [...this.open.keys()];
    const what = draw(100);
    if (!names.length || what < 6) { const rest = [...this.disk.keys()].filter(x => !this.open.has(x)); if (rest.length) this.start_at(one_of(rest)); return; }
    const name = one_of(names), text = this.texts.get(name);
    if (what < 10) {
      // What was not saved is gone.
      this.open.delete(name);
      this.log('close', name);
      if (this.disk.has(name)) this.texts.set(name, this.disk.get(name));
      this.send({ method: 'textDocument/didClose', params: { textDocument: { uri: this.uri(name) } } });
    } else if (what < 13) {
      this.write(name, text);
      this.send({ method: 'textDocument/didSave', params: { textDocument: { uri: this.uri(name) } } });
    } else if (what < 16) {
      const other = one_of(Object.keys(programs));
      if (!this.open.has(other)) this.write(other, this.disk.has(other) && draw(2) ? undefined : this.base.get(other) ?? programs[other]);
    } else if (what < 55) {
      this.question();
    } else if (what < 62) {
      this.set_text(name, name === 'ferry.puck' && draw(2) ? wrong_ferry.replaceAll('\n', this.ends) : this.base.get(name) ?? '');
    } else {
      const tokens = [...text.matchAll(/[A-Za-z_0-9]+|[^\sA-Za-z_0-9]|\s+/gu)];
      const token = tokens.length ? one_of(tokens) : { index: 0, 0: '' };
      const end = token.index + token[0].length;
      const way = draw(6);
      if (way === 0) this.put(name, token.index, end, '');
      else if (way === 1) this.put(name, token.index, end, one_of(words));
      else if (way === 2) this.put(name, end, end, ' ' + one_of(words) + ' ');
      else if (way === 3) this.put(name, token.index, end, tokens.length ? one_of(tokens)[0] : '');
      else if (way === 4) { const to = Math.min(text.length, end + draw(40)); this.put(name, token.index, to, ''); }
      else this.put(name, token.index, token.index, one_of(tokens.length ? tokens : [['']])[0]);
    }
  }
  // One run of `check` over [texts]: its messages by file, and the files at whose torn test it ended. [of] has the texts
  // whose places the messages are given in, with the same bytes where nothing was blanked.
  async run_check(texts, of = texts) {
    const copy = path.join(this.folder, 'copy');
    fs.rmSync(copy, { recursive: true, force: true });
    fs.mkdirSync(copy);
    for (const [name, text] of texts) fs.writeFileSync(path.join(copy, name), text);
    // Not `spawnSync`, which would hold up what the server says meanwhile.
    const run = await new Promise(done => execFile(this.puckc, ['check', '--json', copy], { cwd: this.folder, timeout: 60000, maxBuffer: 1 << 26 }, (error, stdout, stderr) => done({ error, stdout, stderr })));
    const why = unended(run);
    if (why) throw new Fault(why);
    const all = new Map([...texts.keys()].map(name => [name, []]));
    const said = run.stdout + run.stderr;
    for (const line of said.split(/\r?\n/)) {
      if (!line.startsWith('{"code"')) continue;
      const one = JSON.parse(line), name = path.basename(one.path);
      // What only running shows is said where somebody tries the blocks.
      if (one.code === 'X004' || one.code === 'X011' || one.severity !== 'error' && !all.has(name)) continue;
      if (!all.has(name)) throw new Fault(`the check names a file that is none of these: ${line}`);
      const bytes = Buffer.from(of.get(name));
      const at = byte => bytes.subarray(0, byte).toString().length;
      const end = Math.max(one.start, one.end);
      const from = Buffer.from(texts.get(name)).subarray(0, one.start).toString().length;
      all.get(name).push({ from, code: one.code, line: this.line(of.get(name), at(one.start), at(end), one.code, one.problem) });
    }
    const torn = /the check ended at the syntax, which is wrong in a test of (.*?)\. Of the /.exec(said)?.[1].split(', ').map(x => path.basename(x.replace(/\\+/g, '/'))) ?? [];
    return { all, torn };
  }
  line(text, from, to, code, problem) {
    const show = at => { const { line, character } = this.place(text, at); return `${line + 1}:${character + 1}`; };
    return `${show(from)}-${show(to)} ${code} ${problem}`;
  }
  // What the editor has to show of the texts, by file. That is what the command says of them, but for one case: `check`
  // ends where the syntax of a test is wrong, and the editor goes on. Then it has to show exactly
  //   - what `check` says of the texts, which is the syntax alone,
  //   - what `check` says of the texts without their torn tests ([without_torn]), but no `E018` of a file that had one,
  //     and of such a file nothing at all of this where its torn test left a mistake of syntax behind,
  //   - and for each file with a torn test one line, at the word that begins its first one, which says why.
  async checked() {
    const texts = this.now();
    const first = await this.run_check(texts);
    const want = new Map([...first.all].map(([name, list]) => [name, list.map(x => x.line)]));
    if (!first.torn.length) return want;
    let without = texts, rest = first;
    const had = new Map();
    for (let turn = 0; rest.torn.length; turn++) {
      if (turn === 4) throw new Fault(`the torn tests of ${rest.torn} do not end`);
      without = new Map(without);
      for (const name of rest.torn) {
        const { text, at } = without_torn(without.get(name), (turn ? rest : first).all.get(name).filter(x => /^[SL]|^X001/.test(x.code)).map(x => x.from));
        if (at === undefined) throw new Fault(`no torn test is found in\n${without.get(name)}`);
        without.set(name, text);
        if (!had.has(name)) had.set(name, { at, is_bounded: true });
      }
      rest = await this.run_check(without, texts);
    }
    const syntax = new Set([...first.all.values()].flatMap(list => list.map(x => x.line)));
    for (const [name, list] of rest.all) {
      const torn = had.get(name);
      if (torn && list.some(x => /^[SL]\d/.test(x.code) && !syntax.has(x.line))) torn.is_bounded = false;
      if (torn && !torn.is_bounded) continue;
      for (const x of list) if (!(torn && x.code === 'E018') && !want.get(name).includes(x.line)) want.get(name).push(x.line);
    }
    for (const [name, { at, is_bounded }] of had) {
      const text = texts.get(name);
      const why = is_bounded ? 'This test does not read, so it is neither judged nor run. All else is judged without it' : 'The syntax is wrong here and puckc cannot tell where this test ends, so nothing more of this file is judged';
      want.get(name).push(this.line(text, at, at + /^\w*/.exec(text.slice(at))[0].length, '', why));
    }
    return want;
  }
  // Holds what the editor shows against the check of all texts as they are now. Nothing is put back first.
  async settle(what) {
    const want = await this.checked();
    const begun = Date.now();
    for (;;) {
      if (this.fault) throw new Fault(this.fault);
      if (this.code !== undefined) throw new Fault(`the server ended with ${this.code}: ${this.words}`);
      const wrong = differences(want, this.shown, this.open);
      const late = [...this.waits.values()].find(x => Date.now() - x.since > 20000);
      if (late) throw new Fault(`no answer to ${late.method} at ${JSON.stringify(late.place)} of\n${late.texts.get(late.name)}`);
      if (!wrong.length && !this.waits.size) break;
      if (Date.now() - begun > 25000 || (wrong.length && !this.waits.size && Date.now() - begun > 4000)) throw new Fault(`${what}: the editor shows something else than the check\n  ${wrong.join('\n  ')}`);
      await wait(15);
    }
    this.log('settled');
    if ([...want.values()].every(x => !x.length) && this.disk.size === Object.keys(programs).length && this.now().size === Object.keys(programs).length) this.base = this.now();
  }
  async run(steps) {
    server = this;
    const id = this.next++;
    const ready = new Promise(done => this.waits.set(id, { method: 'initialize', get texts() { done(); return new Map(); }, name: '', since: Date.now() }));
    this.send({ id, method: 'initialize', params: { processId: process.pid, rootUri: this.uri('').replace(/\/$/, ''), capabilities: {}, initializationOptions: { triesOnSave: draw(2) === 1 } } });
    await Promise.race([wait(200), ready]);
    this.send({ method: 'initialized', params: {} });
    this.start_at(one_of(Object.keys(programs)));
    for (let k = 0; k < steps; k++) {
      this.step();
      if (draw(3) === 0) await wait(draw(40));
      if (draw(10) === 0) await this.settle(`after step ${k}`);
    }
    await this.settle('at the end');
    // Then it goes, whichever way the editor does.
    const way = draw(3);
    if (way === 0) { this.send({ id: 0, method: 'shutdown' }); this.waits.set(0, { method: 'shutdown', texts: new Map(), name: '', since: Date.now() }); this.send({ method: 'exit' }); }
    if (way === 1) this.child.stdin.end();
    if (way === 2) { this.set_text([...this.open.keys()][0] ?? (this.start_at('sums.puck'), 'sums.puck'), programs['sums.puck'] + '\n'); this.child.stdin.destroy(); }
    const is_gone = await Promise.race([this.ended.then(() => true), wait(5000)]);
    if (!is_gone) throw new Fault(`the server stays, way ${way}`);
    if (this.fault) throw new Fault(this.fault);
  }
  close() { if (this.code === undefined) this.child.kill(); fs.rmSync(this.folder, { recursive: true, force: true, maxRetries: 5 }); }
}

module.exports = { Session, programs, wrong_ferry };

if (require.main === module) (async () => {
  const [first = 1, sessions = 40, steps = 30] = process.argv.slice(2).map(Number);
  const begun = Date.now();
  let faults = 0;
  for (let seed = first; seed < first + sessions; seed++) {
    const session = new Session(seed);
    try {
      await session.run(steps);
    } catch (x) {
      if (!(x instanceof Fault)) { session.close(); throw x; }
      faults++;
      console.log(`session ${seed} (${JSON.stringify(session.ends)}, ${path.basename(session.here)}): ${x.message}`);
      if (process.env.SAID) { console.log(session.said.slice(-Number(process.env.SAID)).join('\n')); for (const [name, text] of session.now()) if (text !== programs[name]) console.log(`--- ${name}\n${text}`); }
      await session.ended.constructor.resolve();
    }
    session.close();
    await Promise.race([session.ended, wait(1000)]);
  }
  console.log(`${sessions} sessions of ${steps} steps from ${first} on: ${faults ? `${faults} went wrong` : 'all right'}, ${((Date.now() - begun) / 1000).toFixed(0)} s`);
  process.exit(faults ? 1 : 0);
})();
