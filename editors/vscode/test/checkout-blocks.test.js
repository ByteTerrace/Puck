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
