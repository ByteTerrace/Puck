// What an editor gets from `puckc language`.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const { after, afterEach, test } = require('node:test');
const { Editor, Text, asCode, folder } = require('./editor.js');

const editor = new Editor({ triesOnSave: true });
const sums = new Text(editor, 'src/sums.puck', '/// Sums.\nmodule Sums\n\n/// Adds [a] and 1.\nexport positional fn next(a: u32 in 0..=100) -> u32 in 1..=101 { return a + 1 }\n\n/// A pair.\nexport struct Pair { first: u32 = 0 second: u32 = 0 }\n\n/// Both of [of] together.\nexport fn both(of: &Pair) -> u32 { return sat(of.first + of.second) }\n');
const counts = new Text(editor, 'src/counts.puck', 'module Counts\nimport Sums\n\n/// Twice 😀 what [n] is.\nexport positional fn twice(n: u32 in 0..=9) -> u32 {\n  let more = Sums.next(n)\n  return more * 2\n}\n\nexample { twice(1) == 4 }\n');
// A test that fails leaves its changes behind, and the next one would be told of them as its own.
const begun = [counts, sums].map(one => [one, one.text]);
afterEach(async () => {
  const changed = begun.filter(([one, text]) => one.text !== text);
  for (const [one, text] of changed) one.put(one.text, text);
  if (changed.length) await counts.right();
});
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

test('a declaration is found by its name in all files', async () => {
  const find = async query => (await editor.ask('workspace/symbol', { query })).map(one => [one.name, one.containerName, path.basename(one.location.uri), one.location.range.start.line]);
  assert.deepEqual(await find('twice'), [['twice', 'Counts', 'counts.puck', 4]]);
  assert.deepEqual((await find('pair')).filter(one => one[1] === 'Sums'), [['Pair', 'Sums', 'sums.puck', 7]]);
  // What begins with the letters stands in front of what only has them.
  const all = await find('ne');
  assert.deepEqual(all[0], ['next', 'Sums', 'sums.puck', 4]);
  assert.deepEqual(await find('zzzz'), []);
});

test('the name that a call gives a value is the parameter', async () => {
  counts.put('  return more', '  let _ = Sums.both(of = &stack(Sums.Pair(first = more)))\n  return more');
  await counts.right();
  const at = counts.at('of = &');
  assert.match((await counts.ask('textDocument/hover', { position: at })).contents.value, /of: &Pair/);
  const to = await counts.ask('textDocument/definition', { position: at });
  assert.equal(to.uri, sums.uri);
  assert.deepEqual(to.range.start, sums.at('of: &Pair', 0));
  // Where it is declared, twice in the function, and in the call.
  const all = await counts.ask('textDocument/references', { position: at, context: { includeDeclaration: true } });
  assert.deepEqual(all.map(one => one.uri === sums.uri), [true, true, true, false]);
  const changes = (await counts.ask('textDocument/rename', { position: at, newName: 'pair' })).changes;
  assert.equal(changes[counts.uri].length, 1);
  // The link in the comment too.
  assert.deepEqual(changes[sums.uri].map(one => one.newText), ['pair', 'pair: &Pair) -> u32 { return sat(pair.first + pair']);
  counts.put('  let _ = Sums.both(of = &stack(Sums.Pair(first = more)))\n  return more', '  return more');
  await counts.right();
});

test('a name whose declaration has just changed leads to no other', async () => {
  counts.put('twice(n: u32', 'twice(k: u32');
  // Nobody has looked at this text yet, or just now. Either way `k` is not what `n` means.
  const at = counts.at('next(n)', 5);
  const context = { includeDeclaration: true };
  const [uses, to] = await Promise.all([counts.ask('textDocument/references', { position: at, context }), counts.ask('textDocument/definition', { position: at })]);
  assert.deepEqual((uses ?? []).filter(one => one.range.start.line !== at.line), []);
  assert.equal(to, null);
  counts.put('twice(k: u32', 'twice(n: u32');
  await counts.right();
});

test('the words of the language say what they mean', async () => {
  counts.put('  return more', '  let _ = max(more, 3)\n  return more');
  await counts.right();
  const said = async (text, by) => (await counts.ask('textDocument/hover', { position: counts.at(text, by) }))?.contents.value;
  assert.match(await said('max('), /The greatest of them[^]*Here: `u32 in 3\.\.=101`/);
  assert.match(await said('let _'), /A name for a value/);
  assert.match(await said('u32'), /A whole number from 0/);
  assert.match(await said('module'), /Begins a module/);
  assert.match(await said('example'), /must hold/);
  const all = await counts.ask('textDocument/completion', { position: counts.at('max(', 2) });
  assert.match(all.items.find(one => one.label === 'max').documentation.value, /The greatest/);
  counts.put('  let _ = max(more, 3)\n  return more', '  return more');
  await counts.right();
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

test('a constant follows the functions of other modules that it takes', async () => {
  const times = (name, by) => `/// [a] times ${by}.\nexport positional fn ${name}(a: u32 in 0..=100) -> u32 in 0..=400 {\n  let all = a * ${by}\n  return all\n}\n\n`;
  const more = times('thrice', 3) + times('fourfold', 4);
  sums.put('/// A pair.', `${more}/// A pair.`);
  counts.put('example {', '/// What is left.\nexport const left: u32 = 5 - Sums.next(4)\n\nexample {');
  await counts.right();
  const shows = async value => assert.match((await counts.ask('textDocument/hover', { position: counts.at('left: u32') })).contents.value, value);
  await shows(/= 0\b/);
  counts.put('left: u32', 'left');
  assert.match((await counts.ask('textDocument/hover', { position: counts.at('left =') })).contents.value, /It is `0`/);
  counts.put('left =', 'left: u32 =');
  // While something else is wrong, one look follows another, and no check of all sets right what the last one kept.
  counts.put('example {', '/// Too much.\nexport const much: u8 = 300\n\nexample {');
  await counts.wrong('T002');
  let now = '5 - Sums.next(4)';
  for (const [next, value] of [['5 - Sums.thrice(1)', 2], ['5 - Sums.fourfold(1)', 1], ['5 - Sums.fourfold(2)'], ['9 - Sums.thrice(Sums.next(1))', 3], ['4 + 0', 4], ['5 - Sums.next(4)', 0]]) {
    counts.put(now, next);
    await editor.until(next, () => counts.problems()?.length === (value === undefined ? 2 : 1));
    if (value !== undefined) await shows(new RegExp(`= ${value}\\b`));
    now = next;
  }
  counts.put('/// Too much.\nexport const much: u8 = 300\n\n', '');
  await counts.right();
  // What the function gives changes in its own file.
  sums.put('{ return a + 1 }', '{ return if a > 100 then 1 else min(a + 2, 101) }');
  await counts.wrong('R001');
  sums.put('{ return if a > 100 then 1 else min(a + 2, 101) }', '{ return a + 1 }');
  await counts.right();
  await shows(/= 0\b/);
  counts.put('/// What is left.\nexport const left: u32 = 5 - Sums.next(4)\n\n', '');
  sums.put(more, '');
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
  const link = await counts.ask('textDocument/hover', { position: counts.at('[many]', 2) });
  assert.match(link.contents.value, /const many: u32/);
  assert.deepEqual(link.range, { start: counts.at('[many]', 1), end: counts.at('[many]', 5) });
  assert.equal(await counts.ask('textDocument/hover', { position: counts.at('Gives') }), null);
  await counts.ask('textDocument/semanticTokens/full');
  const own = await counts.ask('textDocument/rename', { position: counts.at('many:'), newName: 'most' });
  assert.equal(own.changes[counts.uri].length, 3);
});

test('an editor of a large text asks for the sorts of the names in some of its lines', async () => {
  const { data } = await counts.ask('textDocument/semanticTokens/full');
  const lines = [];
  for (let k = 0, line = 0; k < data.length; k += 5) lines.push([line += data[k], data.slice(k + 2, k + 5)]);
  const part = await counts.ask('textDocument/semanticTokens/range', { range: { start: { line: 4, character: 0 }, end: { line: 6, character: 0 } } });
  assert.equal(part.data[0], 4);
  const some = [];
  for (let k = 0, line = 0; k < part.data.length; k += 5) some.push([line += part.data[k], part.data.slice(k + 2, k + 5)]);
  assert.ok(some.length > 0 && some.length < lines.length);
  assert.deepEqual(some, lines.filter(([line]) => line === 4 || line === 5));
});

test('a rename that is not applied writes nothing', async () => {
  const read = () => [counts, sums].map(one => fs.readFileSync(one.file));
  const before = read();
  // The name of an export, which both files have, and that of a module that is alone in its file.
  for (const [text, word, by, newName] of [[counts, 'next(n)', 1, 'following'], [sums, 'module Sums', 7, 'Totals']]) {
    const { changes } = await text.ask('textDocument/rename', { position: text.at(word, by), newName });
    assert.ok(Object.keys(changes).length > 0);
    assert.deepEqual(read(), before);
    assert.ok(fs.existsSync(sums.file) && !fs.existsSync(path.join(path.dirname(sums.file), 'totals.puck')));
  }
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
  const good = await counts.ask('puck/try', { line: one.range.start.line });
  assert.equal(good.passed, true);
  // The answer is of this text, and has a result for the block.
  assert.equal(good.version, counts.version);
  assert.deepEqual(good.blocks, [{ line: one.range.start.line, passed: true }]);
  counts.put('== 4', '== 5');
  const failed = await counts.ask('puck/try', { line: one.range.start.line });
  assert.equal(failed.passed, false);
  assert.match(failed.failures[0].message, /Example failed/);
  assert.equal(failed.version, counts.version);
  assert.deepEqual(failed.blocks, [{ line: one.range.start.line, passed: false }]);
  // A text that changes before the answer comes is not what the answer is of.
  const asked = counts.version;
  const late = counts.ask('puck/try', { line: one.range.start.line });
  counts.put('== 5', '== 6');
  assert.equal((await late).version, asked);
  counts.put('== 6', '== 5');
  counts.put('== 5', '== 4');
  editor.tell('textDocument/didSave', { textDocument: { uri: counts.uri } });
  const tried = await editor.until('the blocks after saving', () => editor.heard.find(message => message.method === 'puck/tried'));
  assert.equal(tried.params.passed, true);
  await counts.right();
});

test('a block is tried without the others of its text', async () => {
  counts.put('example { twice(1) == 4 }', 'example { twice(1) == 5 }\n\nexample { twice(1) == 4 }');
  const [wrong, right] = await counts.ask('puck/blocks');
  const one = await counts.ask('puck/try', { line: right.range.start.line });
  assert.deepEqual([one.passed, one.failures, one.blocks], [true, [], [{ line: right.range.start.line, passed: true }]]);
  const both = await counts.ask('puck/try');
  assert.deepEqual(both.blocks, [{ line: wrong.range.start.line, passed: false }, { line: right.range.start.line, passed: true }]);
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

test('a file with another name is the same module', async () => {
  const more = new Text(editor, 'src/before.puck', 'module Moved\n\n/// Four.\nexport const four: u32 = 4\n');
  editor.tell('workspace/didChangeWatchedFiles', { changes: [{ uri: more.uri, type: 1 }] });
  const user = new Text(editor, 'src/user.puck', 'module User\nimport Moved\n\n/// Five.\nexport const five: u32 = Moved.four + 1\n');
  user.open();
  await user.right();
  const now = path.join(path.dirname(more.file), 'after.puck');
  fs.renameSync(more.file, now);
  editor.tell('workspace/didChangeWatchedFiles', { changes: [{ uri: more.uri, type: 3 }, { uri: editor.uriOf(now), type: 1 }] });
  await editor.until('the module in its new file', async () => (await user.ask('textDocument/definition', { position: user.at('four') }))?.uri === editor.uriOf(now));
  await user.right();
  editor.tell('textDocument/didClose', { textDocument: { uri: user.uri } });
  fs.rmSync(now);
  fs.rmSync(user.file);
});

test('of several folders the root is the one of this server', async () => {
  const other = path.join(folder, 'other');
  fs.mkdirSync(other, { recursive: true });
  const own = new Editor({ programs: ['left right'] }, undefined, undefined, [other, folder]);
  const given = new Text(own, 'right/given.puck', 'module Given\n\n/// Six.\nexport const six: u32 = 6\n');
  const taker = new Text(own, 'left/taker.puck', 'module Taker\nimport Given\n\n/// Seven.\nexport const seven: u32 = Given.six + 1\n').open();
  await own.until('the import', async () => (await taker.ask('textDocument/definition', { position: taker.at('six') }))?.uri === given.uri);
  await taker.right();
  await own.ask('shutdown');
  own.tell('exit');
  assert.equal(await own.ended, 0);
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
    await other.until('both mistakes there', () => other.problems.get(user)?.diagnostics.length === 2);
    used.put('fvie: u32', 'five: u32');
    await other.until('none there', () => other.problems.get(user)?.diagnostics.length === 0);
  } finally {
    other.child.stdin.end();
    await other.ended;
  }
});

test('worlds lead to what they play, and to each other', async () => {
  const text = 'module Ferry\ninput wind: u32?\nexport state { speed: u32 = 0 }\ntick { speed = wind else 0 }\n\nworld river {\n  rate 60\n  port wind from lake.speed\n  Ferry(wind = wind)\n  export speed = Ferry.speed\n  budget { cpu 64 KiB, gpu 1 MiB }\n}\n\nworld lake {\n  rate 60\n  port gust from river.speed\n  slow: Ferry(wind = gust)\n  export speed = slow.speed\n  budget { cpu 64 KiB, gpu 1 MiB }\n}\n';
  const ferry = new Text(editor, 'worlds/ferry/ferry.puck', text);
  ferry.open();
  await ferry.right();
  const leads = async (from, by, to, into = 0) => {
    const found = await ferry.ask('textDocument/definition', { position: ferry.at(from, by) });
    assert.deepEqual(found?.range.start, ferry.at(to, into), `${from} leads to ${to}`);
  };
  await leads('lake.speed', 0, 'lake {');
  await leads('lake.speed', 5, 'speed = slow');
  await leads('river.speed', 6, 'speed = Ferry');
  await leads('Ferry(wind = wind', 0, 'Ferry\n');
  await leads('(wind = wind', 1, 'wind: u32');
  await leads('(wind = wind', 8, 'wind from lake');
  await leads('= Ferry.speed', 8, 'speed: u32');
  await leads('= slow.speed', 2, 'slow: ');
  await leads('= slow.speed', 7, 'speed: u32');
  assert.match((await ferry.ask('textDocument/hover', { position: ferry.at('rate') })).contents.value, /How often in a second/);
  assert.match((await ferry.ask('textDocument/hover', { position: ferry.at('lake.speed', 5) })).contents.value, /world lake\nexport speed = slow\.speed/);
  const uses = await ferry.ask('textDocument/references', { position: ferry.at('speed: u32'), context: { includeDeclaration: false } });
  assert.deepEqual(uses.map(one => one.range.start.line), [3, 9, 17]);
  // A port gets another name everywhere, and an instance keeps the one that a save has.
  const renamed = async (from, by, newName) => {
    const { changes } = await ferry.ask('textDocument/rename', { position: ferry.at(from, by), newName });
    assert.deepEqual(Object.keys(changes), [ferry.uri]);
    return changes[ferry.uri].map(one => [one.range.start.line, one.newText]).sort((a, b) => a[0] - b[0]);
  };
  assert.deepEqual(await renamed('(wind = gust', 8, 'gale'), [[15, 'gale'], [16, 'gale']]);
  assert.deepEqual(await renamed('slow: ', 1, 'heavy'), [[16, 'heavy'], [16, ' from slow'], [17, 'heavy']]);
  await assert.rejects(ferry.ask('textDocument/rename', { position: ferry.at('slow: '), newName: 'gust' }), /stands here already/);
  assert.equal(await ferry.ask('textDocument/prepareRename', { position: ferry.at('river {') }), null);
});
