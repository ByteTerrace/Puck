// The tests of the tests: what would let them pass where something is wrong.
const assert = require('node:assert/strict');
const { execFile, spawnSync } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { test } = require('node:test');
const { unended, differences, remarks_of_check, unsaid, not_offered, servers_at_once, pooled } = require('./judge.js');
const { Session, programs, wrong_ferry } = require('./drawn.js');

const run = (script, options = {}) => new Promise(done => execFile(process.execPath, ['-e', script], options, (error, stdout, stderr) => done({ error, stdout, stderr })));
const mistake = JSON.stringify({ code: 'N001', severity: 'error' });
const says = text => `process.stdout.write(${JSON.stringify(text)})`;

test('a check that dies, is cut or ends without a reason did not come to its end', async () => {
  assert.equal(unended(await run('')), null);
  assert.equal(unended(await run(`${says(mistake + '\n')}; process.exitCode = 1`)), null);
  // What a mistake itself leaves unjudged does not cut the check.
  const left = "1 function was not judged whole for memory: a use (E019) can stand untold (1 called into a module with mistakes). `puckc check .. --unjudged` lists them.";
  assert.equal(unended(await run(`${says(mistake + '\n')}; process.stderr.write(${JSON.stringify(left)}); process.exitCode = 1`)), null);
  const named = "puckc: 2 functions were not judged whole for memory: a use (E019) can stand untold, since there are mistakes in `Arenas`: a.f, b.g\n";
  assert.equal(unended(await run(`${says(mistake + '\n')}; process.stderr.write(${JSON.stringify(named)}); process.exitCode = 1`)), null);
  for (const [script, options] of [
    ['process.kill(process.pid, "SIGKILL")'],
    ['setTimeout(() => {}, 60000)', { timeout: 500 }],
    ['process.exitCode = 1'],
    ['process.exitCode = 3'],
    [`${says(mistake)}`],
    [`${says(mistake.slice(0, 20))}; process.exitCode = 1`],
    ['process.stderr.write("puckc: out of memory\\n"); process.exitCode = 1'],
    ['process.stderr.write("puckc: 2 blocks were not tried to their end, for want of AES\\n")'],
    [`${says(mistake + '\n')}; process.stderr.write("2 functions were not judged whole for memory: untold (1 took more work; 1 called into a module with mistakes). \\n"); process.exitCode = 1`],
  ]) assert.notEqual(unended(await run(script, options)), null, script);
});

// A session without a server.
const session = more => Object.assign(Object.create(Session.prototype), { said: [], shown: new Map(), open: new Map(), waits: new Map(), disk: new Map(), base: new Map(), texts: new Map(), ...more });

test('a comparison fails where the check dies', async () => {
  const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'puck judge '));
  try {
    // Node, asked to check, ends at once and says no message.
    const one = session({ folder, puckc: process.execPath, kept: folder, texts: new Map([['a.puck', 'module A\n']]), open: new Map([['a.puck', 1]]) });
    await assert.rejects(one.checked(), /check/);
  } finally { fs.rmSync(folder, { recursive: true, force: true }); }
});

test('of a right source only a remark that the check says too is let through', () => {
  const printed = severity => JSON.stringify({ code: 'T019', path: 'a.puck', start: 9, severity, problem: 'x' });
  const said = new Set(remarks_of_check(printed('info'), () => Buffer.from('// é\n  sat\n')));
  const shown = { file: 'a.puck', severity: 3, line: 2, character: 4, code: 'T019', problem: 'x' };
  assert.deepEqual(unsaid([shown], said), []);
  for (const other of [{ severity: 1 }, { severity: 2 }, { line: 3 }, { character: 5 }, { code: 'T032' }, { problem: 'y' }, { file: 'b.puck' }]) {
    assert.equal(unsaid([{ ...shown, ...other }], said).length, 1, JSON.stringify(other));
  }
  // An error of the check confirms nothing.
  assert.deepEqual(remarks_of_check(printed('error'), () => Buffer.from('// é\n  sat\n')), []);
});

test('a completion that answers nothing is told, and ends no test', () => {
  assert.equal(not_offered(null, 'a'), 'no completion at all');
  assert.equal(not_offered({ items: [] }, 'a'), 'is not offered');
  assert.equal(not_offered({ items: [{ label: 'a = ' }] }, 'a'), null);
  assert.equal(not_offered([{ label: 'a' }], 'a'), null);
});

test('every open text is compared, and none is put back first', async () => {
  const want = new Map([['a.puck', ['1:1-1:2 N001 x']], ['b.puck', []]]);
  const mark = { range: { start: { line: 0, character: 0 }, end: { line: 0, character: 1 } }, code: 'N001', message: 'x' };
  const shown = new Map([['a.puck', { version: 2, diagnostics: [mark] }], ['b.puck', { version: 2, diagnostics: [mark] }]]);
  const open = new Map([['a.puck', 2], ['b.puck', 2]]);
  assert.equal(differences(want, shown, open).length, 1);
  shown.set('b.puck', { version: 2, diagnostics: [] });
  assert.deepEqual(differences(want, shown, open), []);
  shown.set('gone.puck', { diagnostics: [mark] });
  assert.equal(differences(want, shown, open).length, 1);
  shown.delete('gone.puck');
  const changes = [];
  const one = session({
    shown, open, texts: new Map([['a.puck', 'now'], ['b.puck', 'now']]), base: new Map([['a.puck', 'then'], ['b.puck', 'then']]),
    checked: async () => want, set_text: name => changes.push(name), write: name => changes.push(name),
  });
  await one.settle('here');
  assert.deepEqual(changes, []);
});

test('the drawn sessions have a world with a mistake that the check of worlds finds', async () => {
  assert.notEqual(wrong_ferry, programs['ferry.puck']);
  const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'puck judge '));
  try {
    const texts = new Map([['ferry.puck', wrong_ferry]]);
    const one = session({ folder, puckc: require('./puckc.js'), kept: path.join(folder, 'kept'), texts, disk: new Map(texts) });
    assert.match((await one.checked()).get('ferry.puck').join('\n'), / W\d{3} /);
    texts.set('ferry.puck', programs['ferry.puck']);
    one.disk.set('ferry.puck', programs['ferry.puck']);
    assert.deepEqual((await one.checked()).get('ferry.puck'), []);
  } finally { fs.rmSync(folder, { recursive: true, force: true }); }
});

test('the tests do not begin without a compiler that is named by its whole path', () => {
  for (const named of [undefined, 'puckc', path.join(os.tmpdir(), 'no such puckc')]) {
    const env = { ...process.env, PUCKC: named };
    if (named === undefined) delete env.PUCKC;
    for (const file of ['editor.js', 'drawn.js']) {
      const out = spawnSync(process.execPath, ['-e', `require(${JSON.stringify(path.join(__dirname, file))})`], { env, encoding: 'utf8' });
      assert.match(out.stderr, /PUCKC has to be the absolute path/, `${file} with ${named}`);
    }
  }
});

test('no test is skipped', () => {
  const skips = /\bskip\s*[:,}]|\.skip\(|\btodo\s*:/;
  for (const name of fs.readdirSync(__dirname).filter(name => name.endsWith('.test.js') && name !== 'judge.test.js')) {
    assert.doesNotMatch(fs.readFileSync(path.join(__dirname, name), 'utf8'), skips, name);
  }
});

test('the extension takes what the seed writes, and the library', () => {
  const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'puck bundle '));
  try {
    const seed = path.join(folder, 'seed');
    const to = path.join(folder, 'server');
    fs.mkdirSync(seed);
    // All that `puckc seed` writes.
    for (const name of ['puckc', 'puckc.exe']) fs.writeFileSync(path.join(seed, name), name);
    const out = spawnSync(process.execPath, [path.join(__dirname, '../server.mjs'), seed, to], { encoding: 'utf8' });
    assert.equal(out.status, 0, out.stderr);
    for (const one of ['linux-x64/puckc', 'win32-x64/puckc.exe', 'src/std/memory/memory.puck']) assert.ok(fs.existsSync(path.join(to, one)), one);
  } finally { fs.rmSync(folder, { recursive: true, force: true }); }
});

test('the servers of a test are 2 at once', async () => {
  assert.equal(servers_at_once, 2);
  let now = 0, most = 0;
  const done = [];
  await pooled([1, 2, 3, 4, 5], servers_at_once, async item => {
    most = Math.max(most, ++now);
    await new Promise(next => setImmediate(next));
    done.push(item);
    now--;
  });
  assert.equal(most, 2);
  assert.equal(done.length, 5);
});

test('a pool in which one fails ends once all that had begun have ended, and begins no other', async () => {
  const begun = [], done = [];
  await assert.rejects(pooled([1, 2, 3, 4, 5], servers_at_once, async item => {
    begun.push(item);
    if (item === 1) throw new Error('the first fails');
    await new Promise(next => setTimeout(next, 30));
    done.push(item);
  }), /the first fails/);
  assert.deepEqual([begun, done], [[1, 2], [2]]);
});
