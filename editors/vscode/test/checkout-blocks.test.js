// Blocks that are tried in a checkout: a folder that has the library of the engine.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { after, test } = require('node:test');
const { Editor, Text, folder } = require('./editor.js');

// A block that holds, one that fails, and one of more steps than the interpreter takes, which only machine code ends.
const tallies = name => `/// Tallies.
module ${name}

/// Returns how many numbers below [n] are even.
export positional fn evens(n: u32 in 0..=20000000) -> u32 {
  var count: u32 = 0
  for k in 0..n { if k % 2 == 0 { count = count + 1 } }
  return count
}

example { evens(8) == 4 }
example { evens(8) == 5 }
example { evens(20000000) == 10000000 }
`;

// The server takes a folder for a checkout by this file, so it is there before the server starts.
const memory = path.join(folder, 'src/std/memory/memory.puck');
fs.mkdirSync(path.dirname(memory), { recursive: true });
fs.writeFileSync(memory, '/// Memory.\nmodule Memory\n');
const editor = new Editor();
const library = new Text(editor, 'src/std/maths/tallies.puck', tallies('Tallies'));
const engine = new Text(editor, 'src/puckc/scores.puck', tallies('Scores'));
new Text(editor, 'src/std/maths/broken.puck', '/// Broken.\nmodule Broken\n\n/// Returns a number.\nexport fn number() -> u32 { return true }\n');
const user = new Text(editor, 'src/std/maths/user.puck', '/// User.\nmodule User\nimport Broken\n\n/// Returns what [Broken.number] does.\nexport fn taken() -> u32 { return Broken.number() }\n\nexample { taken() == 1 }\n');
after(async () => { await editor.ask('shutdown'); editor.tell('exit'); assert.equal(await editor.ended, 0); fs.rmSync(folder, { recursive: true, force: true }); });

for (const [kind, text] of [['library', library], ['engine', engine]]) {
  test(`a block of a file of the ${kind} is tried in a checkout`, async () => {
    await editor.ready;
    text.open();
    const [holds, fails, long] = await text.ask('puck/blocks');
    for (const [block, passed] of [[holds, true], [fails, false], [long, true]]) {
      const line = block.range.start.line;
      const tried = await text.ask('puck/try', { line });
      assert.deepEqual(tried.blocks, [{ line, passed }], tried.said);
    }
  });
}

test('a mistake elsewhere is named with its place', async () => {
  user.open();
  const [block] = await user.ask('puck/blocks');
  const tried = await user.ask('puck/try', { line: block.range.start.line });
  assert.equal(tried.passed, false);
  assert.deepEqual(tried.blocks, []);
  assert.match(tried.said, /^This text was not tried because of a mistake elsewhere, at src\/std\/maths\/broken\.puck:5 \(T\d+\): \S/);
});

test('a test whose syntax is wrong leaves all else judged, and says at it why it is not', async () => {
  const wrong = new Text(editor, 'src/apart/wrong.puck', 'module Wrong\n\nfn number() -> u32 { return true }\n\nexample { number() == 1 }\n').open();
  const code = await editor.until('the wrong type', () => wrong.problems()?.find(one => one.code.startsWith('T')));
  const torn = new Text(editor, 'src/apart/torn.puck', 'module Torn\n\nfn one() -> u32 { return true }\n\nexample { one() == }\n\nfn two() -> u32 { return false }\n').open();
  const why = await editor.until('the reason', () => torn.problems()?.find(one => /This test does not read/.test(one.message)));
  assert.deepEqual([why.range.start, why.range.end, why.severity], [{ line: 4, character: 0 }, { line: 4, character: 7 }, 3]);
  // What the torn test does not touch is judged, in its own file too.
  const lines = code => (torn.problems() ?? []).filter(one => one.code.startsWith(code)).map(one => one.range.start.line);
  assert.deepEqual([lines('S'), lines('T')], [[4], [2, 6]]);
  assert.deepEqual(wrong.problems().map(one => one.code), [code.code]);
  // A block of another file is tried as usual, and one of this file says why not.
  const try_first = async text => text.ask('puck/try', { line: (await text.ask('puck/blocks'))[0].range.start.line });
  assert.equal((await try_first(wrong)).said, 'The check finds mistakes in this text.');
  const not_tried = await try_first(torn);
  assert.deepEqual([not_tried.passed, not_tried.blocks], [false, []]);
  assert.match(not_tried.said, /^This block was not tried, since a test of this text does not read, at line 5 \(S\d+\): \S/);
  // A test that nothing closes, with an item behind it, is a mistake of syntax as any other, to `puckc check` too.
  torn.put('== }', '== 1');
  await editor.until('the unclosed test', () => lines('S').join() === '6' && lines('T').join() === '2,6' && torn.problems()?.every(one => !/does not read/.test(one.message)));
  torn.put('== 1', '== 1 }');
  await editor.until('a test that reads', () => lines('S').length === 0);
});
