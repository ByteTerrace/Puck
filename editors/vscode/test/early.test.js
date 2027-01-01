// Keep every publication between edits. Checking just the last one would miss a false alarm taken back a moment later.
const assert = require('node:assert/strict');
const { test } = require('node:test');
const { isDeepStrictEqual } = require('node:util');
const { setTimeout: wait } = require('node:timers/promises');
const { Session, programs, wrong_ferry } = require('./drawn.js');
const { differences } = require('./judge.js');

class Reader extends Session {
  heard = [];
  take(message) {
    this.heard.push(message);
    super.take(message);
  }
  async compare(change, expected) {
    this.heard = [];
    change();
    const want = await this.checked();
    // N002 names both files in the copy that the command checked.
    for (const lines of want.values()) {
      for (const [i, line] of lines.entries()) {
        if (line.includes(' N002 ')) lines[i] = line.replaceAll('copy/', this.here.replaceAll('\\', '/') + '/');
      }
    }
    const begun = Date.now();
    while (!this.heard.some(x => x.method === '$/logTrace' && x.params.message === 'check of all: done')) {
      assert.equal(this.fault, undefined);
      assert.equal(this.code, undefined, this.words);
      assert.ok(Date.now() - begun < 25000, JSON.stringify(this.heard));
      await wait(10);
    }
    assert.deepEqual(differences(want, this.shown, this.open), []);
    const pending = new Set(), codes = [];
    for (const { method, params } of this.heard) {
      if (method === 'puck/judging') {
        const name = this.name(params.uri);
        assert.equal(params.version, this.open.get(name));
        if (params.pending) {
          assert.ok(params.reason);
          pending.add(name);
        } else {
          assert.ok(pending.delete(name), name);
        }
      }
      if (method !== 'textDocument/publishDiagnostics') continue;
      const name = this.name(params.uri);
      if (!pending.has(name)) continue;
      assert.equal(params.version, this.open.get(name));
      assert.ok(params.diagnostics.length, 'a partial check cleared the file');
      const final = [...this.shown.get(name).diagnostics];
      for (const mark of params.diagnostics) {
        const at = final.findIndex(one => isDeepStrictEqual(one, mark));
        assert.ok(at >= 0, JSON.stringify({ name, mark, final }));
        final.splice(at, 1);
        codes.push(mark.code);
      }
    }
    assert.equal(pending.size, 0);
    if (expected) assert.ok(codes.includes(expected), JSON.stringify({ expected, codes }));
  }
}

test('each early mark survives the whole check of the same texts', async () => {
  const s = new Reader(20);
  try {
    const id = s.next++;
    s.waits.set(id, { method: 'initialize', texts: new Map(), name: '' });
    s.send({ id, method: 'initialize', params: { rootUri: s.uri(''), capabilities: {}, trace: 'messages' } });
    s.send({ method: 'initialized', params: {} });
    const file = 'counts.puck', text = programs[file];
    s.write(file, text.replace('Sums.next', 'Sums.nxet'));
    await s.compare(() => s.start_at(file), 'N010');
    const edit = (now, expected) => s.compare(() => s.set_text(file, now), expected);
    await edit(text);
    await edit(text.replace('return more', 'return mroe'), 'N001');
    await edit(text.replace('== 4', '==').replace('Sums.next', 'Sums.nxet'), 'N010');
    await edit(text.replace('module Counts', 'module Alone'));
    await edit(text);
    await s.compare(() => s.start_at('ferry.puck'));
    await s.compare(() => s.set_text('ferry.puck', wrong_ferry));
    await s.compare(() => s.start_at('sums.puck'));
    await s.compare(() => s.set_text('sums.puck', programs['sums.puck'].replace('fn next', 'fn after')));
    await edit(text.replace('Sums.next', 'Sums.after'));
  } finally { s.close(); }
});
