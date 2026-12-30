// The sources of the checkout, as somebody opens them who has checked nothing yet: the first look has to end, and what
// it says of a right text is wrong. One of each folder, since the files of a folder are one program or lie in the same.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { after, test } = require('node:test');
const { pathToFileURL } = require('node:url');
const { Editor, folder, root } = require('./editor.js');
const { pooled, servers_at_once } = require('./judge.js');

after(() => fs.rmSync(folder, { recursive: true, force: true }));

const sources = [];
const walk = at => {
  const all = fs.readdirSync(at, { withFileTypes: true });
  const own = all.filter(one => one.isFile() && one.name.endsWith('.puck')).map(one => path.join(at, one.name));
  sources.push(...own.slice(0, 1), ...own.slice(1).slice(-1));
  for (const one of all) if (one.isDirectory()) walk(path.join(at, one.name));
};
for (const name of ['src', 'worlds']) walk(path.join(root, name));

async function first(file, nth) {
  const kept = path.join(folder, 'kept', `source${nth}`);
  const editor = new Editor({}, undefined, kept);
  try {
    await editor.ready;
    const uri = pathToFileURL(file).href;
    editor.tell('textDocument/didOpen', { textDocument: { uri, languageId: 'puck', version: 1, text: fs.readFileSync(file, 'utf8') } });
    const said = message => editor.heard.some(x => x.method === '$/logTrace' && x.params.message === message);
    // The first look is the check of the whole program: there is no look at one text yet.
    await editor.until(`the first look at ${file}`, () => said('check of all: done'));
    // The answer to a question comes behind what the look found.
    await editor.ask('textDocument/documentSymbol', { textDocument: { uri } });
    return [...editor.problems.values()].flatMap(one => one.diagnostics.map(x => `${file}:${x.range.start.line + 1} ${x.code} ${x.message}`));
  } finally {
    editor.child.kill();
    await editor.ended;
    fs.rmSync(kept, { recursive: true, force: true });
  }
}

test(`the first look says nothing of ${sources.length} right sources`, async () => {
  const wrong = [];
  await pooled(sources, servers_at_once, async (file, nth) => wrong.push(...await first(file, nth)));
  assert.deepEqual(wrong, []);
});
