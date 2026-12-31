// Every name in the sources of some worlds: it says what it is, stands among the uses of what it leads to, and is offered
// where it stands.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { after, test } = require('node:test');
const { fileURLToPath, pathToFileURL } = require('node:url');
const { Editor, folder, root } = require('./editor.js');
const { not_offered } = require('./judge.js');

const editor = new Editor({}, undefined, path.join(folder, 'kept', 'names'));
after(async () => { await editor.ask('shutdown'); editor.tell('exit'); await editor.ended; fs.rmSync(folder, { recursive: true, force: true }); });

const texts = new Map();
const open = uri => {
  if (!texts.has(uri)) {
    const text = fs.readFileSync(fileURLToPath(uri), 'utf8');
    texts.set(uri, text.split('\n'));
    editor.tell('textDocument/didOpen', { textDocument: { uri, languageId: 'puck', version: 1, text } });
  }
  return texts.get(uri);
};
const word = (uri, at) => /^\w*/.exec(open(uri)[at.line].slice(at.character))[0];
// `State` and `own` name the block `state`, and `ask` the function of another world.
const others = { State: 'state', own: 'state' };

for (const world of ['harbor', 'meadow', 'nightshift']) {
  test(`the names of ${world} lead there and back`, async () => {
    await editor.ready;
    const at = path.join(root, 'worlds', world);
    const all = fs.readdirSync(at).filter(name => name.endsWith('.puck')).map(name => pathToFileURL(path.join(at, name)).href);
    const checks = () => editor.heard.filter(x => x.method === '$/logTrace' && x.params.message === 'check of all: done').length;
    const had = checks();
    for (const uri of all) open(uri);
    await editor.until(`a check of ${world}`, () => checks() > had);
    const wrong = [];
    for (const uri of all) {
      for (const [line, text] of open(uri).entries()) {
        const code = text.replace(/\/\/.*$/, '').replace(/"(?:[^"\\]|\\.)*"|'\\?.'/g, x => ' '.repeat(x.length));
        // A letter inside a number, as the `x` of `0x6d`, begins no name.
        for (const { 0: name, index: character } of code.matchAll(/\b[A-Za-z_]\w*/g)) {
          const place = { textDocument: { uri }, position: { line, character } };
          const here = `${path.basename(fileURLToPath(uri))}:${line + 1}:${character + 1} ${name}`;
          if (!await editor.ask('textDocument/hover', place)) wrong.push(`${here} says nothing`);
          const to = await editor.ask('textDocument/definition', place);
          if (!to) continue;
          const own = word(to.uri, to.range.start);
          if (own !== name && own !== others[name] && name !== 'ask') wrong.push(`${here} leads to ${own}`);
          const uses = await editor.ask('textDocument/references', { textDocument: { uri: to.uri }, position: to.range.start, context: { includeDeclaration: true } });
          // Where something gets its name nobody can offer that.
          const is_new = to.uri === uri && to.range.start.line === line && to.range.start.character === character;
          const unoffered = is_new ? null : not_offered(await editor.ask('textDocument/completion', place), name);
          if (unoffered) wrong.push(`${here}: ${unoffered}`);
          // Nothing is an answer that the protocol allows.
          if (!(uses ?? []).some(one => one.uri === uri && one.range.start.line === line && one.range.start.character === character)) wrong.push(`${here} is not among the uses of ${own}`);
        }
      }
    }
    assert.deepEqual(wrong, []);
  });
}
