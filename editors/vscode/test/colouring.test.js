// What the grammar says of sources before puckc answers.
const assert = require('node:assert/strict');
const { test } = require('node:test');
const fs = require('node:fs');
const path = require('node:path');

// Everything else here needs nothing but Node and the compiler. These need what `npm ci` brings, and fail without it.
const textmate = require('vscode-textmate');
const oniguruma = require('vscode-oniguruma');

const ready = (async () => {
  const wasm = fs.readFileSync(require.resolve('vscode-oniguruma/release/onig.wasm'));
  await oniguruma.loadWASM(wasm.buffer.slice(wasm.byteOffset, wasm.byteOffset + wasm.byteLength));
  const registry = new textmate.Registry({
    onigLib: Promise.resolve({ createOnigScanner: all => new oniguruma.OnigScanner(all), createOnigString: text => new oniguruma.OnigString(text) }),
    loadGrammar: async () => JSON.parse(fs.readFileSync(path.join(__dirname, '../syntaxes/puck.tmLanguage.json'), 'utf8'))
  });
  return registry.loadGrammar('source.puck');
})();

async function scope(line, word, nth = 0) {
  const grammar = await ready;
  let at = -1;
  for (let k = 0; k <= nth; k++) at = line.indexOf(word, at + 1);
  assert.ok(at >= 0, word);
  return grammar.tokenizeLine(line).tokens.find(one => one.startIndex <= at && one.endIndex > at).scopes.at(-1);
}

const cases = [
  ['unsafe fn peek(p: ptr)', 'unsafe', 'storage.modifier.puck'],
  ['module Bytes implements Store', 'Bytes', 'entity.name.namespace.puck'],
  ['module Bytes implements Store', 'implements', 'storage.modifier.puck'],
  ['node Windowless from Desktop', 'Desktop', 'entity.name.namespace.puck'],
  ['  takes Bytes', 'takes', 'storage.modifier.puck'],
  ['program Measure {', 'Measure', 'entity.name.namespace.puck'],
  ['target Portable {', 'Portable', 'entity.name.namespace.puck'],
  ['  bind Store = Bytes', 'bind', 'storage.modifier.puck'],
  ['  disk = image Bytes()', 'image', 'storage.modifier.puck'],
  ['import Lists', 'Lists', 'entity.name.namespace.puck'],
  ['export positional fn copy(to: ptr) {', 'copy', 'entity.name.function.puck'],
  ['export positional fn copy(to: ptr) {', 'positional', 'storage.modifier.puck'],
  ['export positional fn copy(to: ptr) {', 'ptr', 'storage.type.primitive.puck'],
  ['struct Edit { start: u32 = 0 }', 'Edit', 'entity.name.type.puck'],
  ['  let x = 5u8 + 0x1Fu32', '5', 'constant.numeric.puck'],
  ['  let x = 5u8 + 0x1Fu32', 'u8', 'storage.type.primitive.puck'],
  ['  let x = 5u8 + 0x1Fu32', '0x1F', 'constant.numeric.puck'],
  ['  let x = 5u8 + 0x1Fu32', 'x =', 'variable.other.readwrite.puck'],
  ['  if d.doing == .holding { return }', 'if', 'keyword.control.puck'],
  ['  if d.doing == .holding { return }', 'doing', 'variable.object.property.puck'],
  ['  if d.doing == .holding { return }', 'holding', 'constant.other.enum.puck'],
  ['  while true unbounded {', 'unbounded', 'keyword.control.puck'],
  ['  let y = sat(a + 1)', 'sat', 'support.function.builtin.puck'],
  ['  let y = Texts.find(text = a)', 'find', 'entity.name.function.call.puck'],
  ['  let y = Texts.find(text = a)', 'Texts', 'entity.name.namespace.puck'],
  ['  let y = Texts.find(text = a)', 'text =', 'variable.parameter.puck'],
  ['  let c = \'"\' // it', '//', 'comment.line.double-slash.puck'],
  ['  let c = "a // b\\n"', '//', 'string.quoted.double.puck'],
  ['  let c = "a // b\\n"', '\\n', 'constant.character.escape.puck'],
  ['/// See [Lists.push] and `x`.', 'Lists.push', 'markup.underline.link.puck'],
  ['  pos: fixed64x2 = (0, 0)', 'fixed64x2', 'storage.type.primitive.puck'],
  ['example { clear(1) == 1 }', 'example', 'keyword.declaration.block.puck'],
  ['  for k in 0..count {', 'in', 'keyword.control.puck'],
  ['  port raids from new dungeon.clear', 'new', 'keyword.control.puck'],
  ['  port raids from new dungeon.clear', 'dungeon', 'entity.name.namespace.puck'],
  ['  budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck }', 'KiB', 'keyword.other.unit.puck'],
  ['  wait 2 seconds', 'wait', 'keyword.control.puck'],
  ['  wait 2 seconds', 'seconds', 'keyword.other.unit.puck'],
  ['  rate = 60', 'rate', 'variable.other.readwrite.puck']
];
for (const [line, word, wanted] of cases) test(`${word.trim()} in \`${line.trim()}\``, async () => assert.equal(await scope(line, word), wanted));

test('a text that is not closed ends with its line', async () => {
  const grammar = await ready;
  const first = grammar.tokenizeLine('let a = "open');
  assert.equal(grammar.tokenizeLine('return', first.ruleStack).tokens[0].scopes.at(-1), 'keyword.control.puck');
});

// Each word of the language, in the line that `src/puckc/vocabulary.puck` shows of it.
const table = fs.readFileSync(path.join(__dirname, '../../../src/puckc/vocabulary.puck'), 'utf8');
const words = [...table.matchAll(/"([^"\\]+)",\s*\.(\w+),\s*"((?:[^"\\]|\\.)*)"/g)].map(([, word, place, shows]) => ({ word, place, line: shows.replace(/\\(.)/g, '$1') }));
const looks = {
  function: /^support\.function|^keyword\.control/, type: /^storage\.type|^entity\.name\.type/, member: /^(entity|variable|support)\./,
  item: /^(keyword|storage)\./, statement: /^(keyword|constant|storage)\./, world: /^(keyword|storage)\./
};
test('the words of the language have the colour of what they are', async () => {
  assert.ok(words.length > 150);
  const grammar = await ready;
  const wrong = [];
  for (const { word, place, line } of words) {
    if (!looks[place]) continue;
    // Parts of a world stand below its head.
    const text = place === 'world' ? `  ${line}` : line;
    const at = new RegExp(`(?<![A-Za-z_0-9])${word}(?![A-Za-z_0-9])`).exec(text)?.index ?? -1;
    assert.ok(at >= 0, `${word} in ${line}`);
    const own = grammar.tokenizeLine(text).tokens.find(one => one.startIndex <= at && one.endIndex > at).scopes.at(-1);
    if (!looks[place].test(own)) wrong.push(`${word} in \`${text}\`: ${own}`);
  }
  assert.deepEqual(wrong, []);
});

test('a long text is one until its end', async () => {
  const grammar = await ready;
  let state = textmate.INITIAL;
  const own = ['  let page = """', 'if x { "a }', '', '  """', '  let more = 1'].map(line => {
    const found = grammar.tokenizeLine(line, state);
    state = found.ruleStack;
    return found.tokens.map(one => one.scopes[1] ?? '');
  });
  assert.deepEqual(own.map(all => all.some(one => one.startsWith('string.quoted.triple'))), [true, true, true, true, false]);
});

// Each form that the pages on the language show.
for (const page of ['syntax.md', 'lang.md', 'author.md']) {
  test(`the words in the samples of ${page} look like words`, async () => {
    const grammar = await ready;
    const own = new Set(words.filter(one => one.place === 'statement').map(one => one.word));
    const wrong = [];
    let count = 0;
    for (const [, sample] of fs.readFileSync(path.join(__dirname, '../../../spec', page), 'utf8').matchAll(/^```puck\r?\n([^]*?)^```/gm)) {
      let state = textmate.INITIAL;
      count++;
      for (const line of sample.split(/\r?\n/)) {
        const { tokens, ruleStack } = grammar.tokenizeLine(line, state);
        state = ruleStack;
        for (const one of tokens) {
          const scope = one.scopes.at(-1);
          const text = line.slice(one.startIndex, one.endIndex).trim();
          if (scope.startsWith('invalid') || (own.has(text) && !/^(keyword|constant|storage|string|comment|markup)/.test(scope))) wrong.push(`${text} in ${line.trim()}: ${scope}`);
        }
      }
    }
    assert.ok(count > 0);
    assert.deepEqual(wrong, []);
  });
}

// No source may have a character that the grammar calls wrong, or a text or a comment that goes on to its end.
test('sources come out of the grammar as they should', async () => {
  const grammar = await ready;
  const wrong = [];
  const walk = at => fs.readdirSync(at, { withFileTypes: true }).flatMap(one => one.isDirectory() ? walk(path.join(at, one.name)) : one.name.endsWith('.puck') ? [path.join(at, one.name)] : []);
  for (const file of ['src/std', 'src/puckc', 'src/os', 'worlds'].flatMap(name => walk(path.join(__dirname, '../../..', name)))) {
    let state = textmate.INITIAL;
    for (const [k, line] of fs.readFileSync(file, 'utf8').split(/\r?\n/).entries()) {
      const { tokens, ruleStack } = grammar.tokenizeLine(line, state);
      state = ruleStack;
      if (tokens.some(one => one.scopes.at(-1).startsWith('invalid'))) wrong.push(`${file}:${k + 1} ${line}`);
    }
    if (grammar.tokenizeLine('x', state).tokens[0].scopes.length !== 2) wrong.push(`${file} ends in a text`);
  }
  assert.deepEqual(wrong, []);
});
