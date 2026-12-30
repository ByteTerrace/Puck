// What only time would show: that nobody waits for a check whose text is an old one. The server says when each check
// begins and how it ends, so these tests compare what comes first and measure nothing.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { after, test } = require('node:test');
const { Editor, Text, folder } = require('./editor.js');

after(() => fs.rmSync(folder, { recursive: true, force: true }));

const all = 'check of all', one = 'check for one text', look = 'look at one text';
// The server checks only whole programs so far. What needs an early check for one text, or a look at one, waits.
const second_step = { skip: 'waits for the second step: no check or look at one text yet' };
const work = (name, count) => Array.from({ length: count }, (_, k) => `
/// Works on [a] and [b], as number ${k}.
export fn ${name}${k}(a: u32 in 0..=1000, b: u32 in 1..=1000) -> u32 in 0..=2000 {
  let x = a * b + ${k}
  let y = if x % 7 == 3 then x / b else a
  var sum: u32 = 0
  for i in 0..8 { if (x >> i) & 1 == 1 { sat(sum += y / (b + i)) } }
  return min(sum, 1000) + min(y, 1000)
}
`).join('');

// A program that nobody checked yet, whose check takes a second or two. Each test has its own.
// Each part but the first uses that.
const partOf = (k, functions) => `/// Part ${k}.\nmodule Part${k}\n${k ? 'import Part0\n\n/// One of the first.\nexport fn one(a: u32 in 0..=9) -> u32 { return Part0.step0(a = a, b = 1) }\n' : ''}${work('step', functions)}`;
let count = 0;
async function opened(modules, functions, text) {
  const name = `slow${count++}`;
  for (let k = 0; k < modules; k++) new Text({ uriOf: String }, `${name}/part${k}.puck`, partOf(k, functions));
  const editor = new Editor({}, undefined, path.join(folder, 'kept', name));
  await editor.ready;
  return { editor, top: new Text(editor, `${name}/top.puck`, text).open() };
}
const small = '/// The top.\nmodule Top\nimport Part0\n\n/// One.\nexport fn first(a: u32 in 0..=9) -> u32 { return Part0.step0(a = a, b = 1) }\n';
const traces = editor => editor.heard.filter(x => x.method === '$/logTrace').map(x => x.params.message);
const hears = (editor, what) => editor.until(what, () => traces(editor).includes(what));
async function gone(editor) { editor.child.stdin.end(); await editor.ended; }

test('the first mistake shows before the check of all is done', second_step, async () => {
  const { editor, top } = await opened(24, 60, small.replace('Part0.step0', 'Part0.stop0'));
  try {
    await top.wrong('N010');
    assert.ok(!traces(editor).includes(`${all}: done`));
    await hears(editor, `${all}: done`);
  } finally { await gone(editor); }
});

test('a new text does not wait for the first check of all, which goes on', second_step, async () => {
  const { editor, top } = await opened(24, 60, small);
  try {
    await hears(editor, `${all}: begins`);
    for (const [was, now] of [['b = 1)', 'b = 1) + mroe'], ['mroe', 'mreo']]) {
      top.put(was, now);
      await top.wrong('N001');
      assert.ok(!traces(editor).includes(`${all}: done`), traces(editor).join('\n'));
    }
    top.put(' + mreo', '');
    await top.right();
    await hears(editor, `${all}: done`);
    assert.ok(!traces(editor).includes(`${all}: given up`));
  } finally { await gone(editor); }
});

test('a later check of all gives way to a new text', async () => {
  const { editor, top } = await opened(24, 60, small);
  try {
    await hears(editor, `${all}: done`);
    // All that uses the text is checked anew if its functions take something else.
    const part = new Text(editor, `${path.basename(path.dirname(top.file))}/part0.puck`, partOf(0, 60)).open();
    const begun = traces(editor).length;
    const since = word => traces(editor).slice(begun).filter(x => x === `${all}: ${word}`).length;
    part.put('b: u32 in 1..=1000', 'b: u32 in 1..=1001');
    await editor.until('the check of the new text', () => since('begins') === 1);
    part.put('b: u32 in 1..=1001', 'b: u32 in 1..=1002');
    await editor.until('the check of the newest text', () => since('begins') === 2);
    await editor.until('its end', () => since('done') === 1);
    assert.equal(since('given up'), 1);
  } finally { await gone(editor); }
});

test('a question about what is known does not wait for a check, and does not end it', second_step, async () => {
  const { editor, top } = await opened(24, 60, small);
  try {
    await hears(editor, `${all}: begins`);
    const shown = await top.ask('textDocument/hover', { position: top.at('step0') });
    assert.match(JSON.stringify(shown), /step0/);
    assert.equal(traces(editor).at(-1), `${all}: begins`);
    await hears(editor, `${all}: done`);
    assert.ok(!traces(editor).includes(`${all}: given up`));
  } finally { await gone(editor); }
});

test('a look at a long text gives way to a new one', second_step, async () => {
  const { editor, top } = await opened(1, 1, `/// Long.\nmodule Top\n${work('step', 1500)}`);
  try {
    await hears(editor, `${all}: done`);
    await editor.until('the first look', () => traces(editor).at(-1) === `${look}: done`);
    const begun = traces(editor).length;
    // At first just what changed is looked at, and the rest once nobody types.
    top.put('return min(sum, 1000)', 'return mni(sum, 1000)');
    await top.wrong('N001');
    await editor.until('the look at the rest', () => traces(editor).slice(begun).filter(x => x === `${look}: begins`).length === 2);
    top.put('return mni(sum, 1000)', 'return min(sum, 1000)');
    await top.right();
    assert.deepEqual(traces(editor).slice(begun, begun + 4), [`${look}: begins`, `${look}: done`, `${look}: begins`, `${look}: given up`]);
  } finally { await gone(editor); }
});

test('a question about what is known does not end the look at a long text', second_step, async () => {
  const { editor, top } = await opened(1, 1, `/// Long.\nmodule Top\n${work('step', 1500)}`);
  try {
    await hears(editor, `${all}: done`);
    await editor.until('the first look', () => traces(editor).at(-1) === `${look}: done`);
    const begun = traces(editor).length;
    top.put('return min(sum, 1000)', 'return mni(sum, 1000)');
    await editor.until('the look at the rest', () => traces(editor).slice(begun).filter(x => x === `${look}: begins`).length === 2);
    assert.match(JSON.stringify(await top.ask('textDocument/hover', { position: top.at('step0') })), /step0/);
    assert.equal(traces(editor).at(-1), `${look}: begins`);
    await editor.until('its end', () => traces(editor).slice(begun).filter(x => x === `${look}: done`).length === 2);
    assert.ok(!traces(editor).includes(`${look}: given up`));
  } finally { await gone(editor); }
});

test('beside a look, a name whose declaration has just changed leads to no other', second_step, async () => {
  const { editor, top } = await opened(1, 1, `/// Long.\nmodule Top\n${work('step', 1500)}`);
  try {
    await hears(editor, `${all}: done`);
    await editor.until('the first look', () => traces(editor).at(-1) === `${look}: done`);
    const begun = traces(editor).length;
    // In front of all uses, which so stay what they were.
    top.put('step0(a: u32 in 0..=1000', 'step0(a: u32 in 0..=1001');
    await editor.until('the look at the rest', () => traces(editor).slice(begun).filter(x => x === `${look}: begins`).length === 2);
    // What is known is of the text before, where `a` was declared in what changes now.
    const at = top.at('a * b', 0);
    top.put('step0(a: u32', 'step0(other: u32');
    const uses = await top.ask('textDocument/references', { position: at, context: { includeDeclaration: true } });
    assert.deepEqual((uses ?? []).filter(x => x.range.end.character - x.range.start.character !== 1 || top.text.split('\n')[x.range.start.line][x.range.start.character] !== 'a'), []);
  } finally { await gone(editor); }
});

test('what one server checked is there for the next one', async () => {
  const { editor } = await opened(24, 60, small);
  await hears(editor, `${all}: done`);
  await gone(editor);
  // The proofs, in a pack under the folder of `--out`.
  const kept = fs.readdirSync(path.join(folder, 'kept', `slow${count - 1}`, 'out', 'cache'));
  assert.ok(kept.length >= 1, `${kept.length} files`);
});

test('the check of all ends with the editor', async () => {
  const { editor, top } = await opened(24, 60, small);
  await hears(editor, `${all}: begins`);
  
  await gone(editor);
  // With the second step the check and the look for one text stand in front of these.
  assert.deepEqual(traces(editor), [`${all}: begins`, `${all}: given up`]);
});
