// The sources of the checkout, as somebody opens them who has checked nothing yet: the first look has to end, and what
// it says of a right text is wrong, but for the remarks that `puckc check` says of the same file too. One of each folder,
// since the files of a folder are one program or lie in the same.
const assert = require('node:assert/strict');
const { execFile } = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');
const { after, test } = require('node:test');
const { fileURLToPath, pathToFileURL } = require('node:url');
const { Editor, folder, root } = require('./editor.js');
const { pooled, servers_at_once, remarks_of_check, unsaid } = require('./judge.js');
const puckc = require('./puckc.js');

const named = file => path.relative(root, path.resolve(root, file)).replaceAll('\\', '/');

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
    // The first answer checks this text with its imports. The whole program follows it.
    await editor.until(`the first look at ${file}`, () => said('check for one text: done'));
    // The answer to a question comes behind what the look found.
    await editor.ask('textDocument/documentSymbol', { textDocument: { uri } });
    // A program has many files, and each message is of the one that it was published for.
    return [...editor.problems.values()].flatMap(one => one.diagnostics.map(x => ({ file: named(fileURLToPath(one.uri)), severity: x.severity, line: x.range.start.line + 1, character: x.range.start.character + 1, code: x.code, problem: x.message.split('\n')[0] })));
  } finally {
    editor.child.kill();
    await editor.ended;
    fs.rmSync(kept, { recursive: true, force: true });
  }
}

// The programs of the checkout that `check --program` knows. A source that none of them has is checked in its folder.
const programs = ['node', 'host-windows', 'host-linux', 'host-web', 'launcher', 'system-memory', 'net', 'net-page', 'tools', 'puckc', 'channel', 'trials', 'worlds', 'worlds-fall'];

const check = words => new Promise(done => execFile(puckc, ['check', '--json', ...words], { cwd: root, timeout: 600000, maxBuffer: 1 << 28 }, (error, stdout, stderr) => done(`${stdout}\n${stderr}`)));

// Of [shown] what no check of the same files says. The checks run one at a time, and only while something is left.
async function not_checked(shown) {
  const said = new Set();
  const read = name => fs.readFileSync(path.resolve(root, name));
  let left = unsaid(shown, said);
  const ask = async words => {
    for (const one of remarks_of_check(await check(words), read, named)) said.add(one);
    left = unsaid(left, said);
  };
  const remarks = () => left.filter(x => x.severity === 3);
  for (const word of programs) if (remarks().length) await ask(['--program', word]);
  for (const at of new Set(remarks().map(x => path.posix.dirname(x.file)))) if (remarks().some(x => path.posix.dirname(x.file) === at)) await ask([at]);
  return left;
}

test(`the first look says of ${sources.length} right sources no more than the check`, async () => {
  const shown = new Map();
  await pooled(sources, servers_at_once, async (file, nth) => {
    for (const one of await first(file, nth)) shown.set(JSON.stringify(one), one);
  });
  const wrong = await not_checked([...shown.values()]);
  assert.deepEqual(wrong.map(x => `${x.file}:${x.line}:${x.character} ${x.code} ${x.problem}`).sort(), []);
});
