// What the grammar says of sources before puckc answers.
const assert = require('node:assert/strict');
const { test } = require('node:test');
const fs = require('node:fs');
const path = require('node:path');

// Everything else here needs nothing but Node and the compiler.
let textmate, oniguruma;
try { textmate = require('vscode-textmate'); oniguruma = require('vscode-oniguruma'); } catch { }
const skip = textmate && oniguruma ? false : 'it needs `npm ci`';

const ready = (async () => {
  if (skip) return undefined;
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
  ['raw module Bytes takes Os', 'raw', 'storage.modifier.puck'],
  ['raw module Bytes takes Os', 'Bytes', 'entity.name.namespace.puck'],
  ['raw module Bytes takes Os', 'takes', 'storage.modifier.puck'],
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
  ['  for k in 0..count {', 'in', 'keyword.control.puck']
];
for (const [line, word, wanted] of cases) test(`${word.trim()} in \`${line.trim()}\``, { skip }, async () => assert.equal(await scope(line, word), wanted));

test('a text that is not closed ends with its line', { skip }, async () => {
  const grammar = await ready;
  const first = grammar.tokenizeLine('let a = "open');
  assert.equal(grammar.tokenizeLine('return', first.ruleStack).tokens[0].scopes.at(-1), 'keyword.control.puck');
});
