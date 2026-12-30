// What is shown of the blocks of a file for an answer.
const assert = require('node:assert/strict');
const { test } = require('node:test');
const { outcomesOf } = require('../blocks.js');

const block = line => ({ range: { start: { line }, contains: range => range.line === line } });
const items = [block(1), block(5)];
const how = (failures, answer, version) => outcomesOf(items, failures, answer, version).map(one => one.how);

test('a block is right only where the answer has its result for this text', () => {
  const both = { version: 2, passed: true, blocks: [{ line: 1, passed: true }, { line: 5, passed: true }] };
  assert.deepEqual(how([], both, 2), ['passed', 'passed']);
  assert.deepEqual(how([], both, 3), ['stale', 'stale']);
  assert.deepEqual(how([], { version: 2, passed: true, blocks: [{ line: 1, passed: true }] }, 2), ['passed', 'untried']);
  assert.deepEqual(how([], { version: 2, passed: true }, 2), ['untried', 'untried']);
});

test('a failure in one block does not pass another', () => {
  const answer = { version: 2, passed: false, blocks: [{ line: 1, passed: false }] };
  assert.deepEqual(how([{ range: { line: 1 } }], answer, 2), ['failed', 'untried']);
});
