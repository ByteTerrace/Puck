// What only time would show: that nobody waits for a check whose text is an old one. The server says when each check
// begins and how it ends, so these tests compare what comes first and measure nothing.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { after, test } = require('node:test');
const { Editor, Text, folder } = require('./editor.js');

after(() => fs.rmSync(folder, { recursive: true, force: true }));

const all = 'check of all', one = 'check for one text', look = 'look at one text';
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
let count = 0;
async function opened(modules, functions, text) {
  const name = `slow${count++}`;
  for (let k = 0; k < modules; k++) new Text({ uriOf: String }, `${name}/part${k}.puck`, `/// Part ${k}.\nmodule Part${k}\n${work('step', functions)}`);
  const editor = new Editor({}, undefined, path.join(folder, 'kept', name));
  await editor.ready;
  return { editor, top: new Text(editor, `${name}/top.puck`, text).open() };
}
const small = '/// The top.\nmodule Top\nimport Part0\n\n/// One.\nexport fn first(a: u32 in 0..=9) -> u32 { return Part0.step0(a = a, b = 1) }\n';
const traces = editor => editor.heard.filter(x => x.method === '$/logTrace').map(x => x.params.message);
const hears = (editor, what) => editor.until(what, () => traces(editor).includes(what));
async function gone(editor) { editor.child.stdin.end(); await editor.ended; }

test('the first mistake shows before the check of all is done', async () => {
  const { editor, top } = await opened(24, 60, small.replace('Part0.step0', 'Part0.stop0'));
  try {
    await top.wrong('N010');
    assert.ok(!traces(editor).includes(`${all}: done`));
    await hears(editor, `${all}: done`);
  } finally { await gone(editor); }
});

test('a check of all gives way to a new text', async () => {
  const { editor, top } = await opened(24, 60, small);
  try {
    await hears(editor, `${all}: begins`);
    for (const [was, now] of [['b = 1)', 'b = 1) + mroe'], ['mroe', 'mreo']]) {
      const begun = traces(editor).length;
      top.put(was, now);
      await top.wrong('N001');
      const since = traces(editor).slice(begun);
      assert.ok(!since.includes(`${all}: done`), since.join('\n'));
      await editor.until('the check to begin again', () => traces(editor).slice(begun).includes(`${all}: begins`));
    }
    assert.ok(traces(editor).filter(x => x === `${all}: given up`).length >= 2);
    top.put(' + mreo', '');
    await top.right();
    await hears(editor, `${all}: done`);
    // Of all that began just the last one ran to its end.
    assert.equal(traces(editor).filter(x => x === `${all}: done`).length, 1);
  } finally { await gone(editor); }
});

test('a question about what is known does not wait for a check, and does not end it', async () => {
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

test('a look at a long text gives way to a new one', async () => {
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

test('a check ends with the text that it was for, and with the editor', async () => {
  const { editor, top } = await opened(24, 60, small);
  await hears(editor, `${all}: begins`);
  editor.tell('textDocument/didClose', { textDocument: { uri: top.uri } });
  await editor.until('the check to begin again', () => traces(editor).filter(x => x === `${all}: begins`).length === 2);
  await gone(editor);
  assert.deepEqual(traces(editor), [`${one}: begins`, `${one}: done`, `${look}: begins`, `${look}: done`, `${all}: begins`, `${all}: given up`, `${all}: begins`, `${all}: given up`]);
});
