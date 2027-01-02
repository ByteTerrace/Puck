// node tests/pagevisits/diff.mjs
import assert from 'node:assert/strict';
import { compare } from '../../src/site/diff.js';

const bytes = text => text == null ? undefined : new TextEncoder().encode(text);
// Replay each edit against the original. Equal line counts alone cannot detect
// misplaced insertions or repeated lines paired with the wrong occurrence.
function check(before, after, removed, added, blocks, coarse = false) {
  const diff = compare(bytes(before), bytes(after));
  assert.deepEqual([diff.removed, diff.added, diff.groups.length, diff.coarse], [removed, added, blocks, coarse]);
  const result = [...diff.a];
  for (const { x, y, left, right } of diff.groups.toReversed()) {
    result.splice(x, left, ...diff.b.slice(y, y + right));
  }
  assert.equal(result.join(''), after ?? '');
}

check('a\n', 'a\n', 0, 0, 0);
check(undefined, 'a\nb', 0, 2, 1);
check('a\nb', undefined, 2, 0, 1);
check('one\ntwo\nthree\n', 'ONE\ntwo\nTHREE\n', 2, 2, 2);
check('a\nb\na\nc\n', 'b\na\nd\nc\n', 1, 1, 2);
check('a\r\nb\n', 'a\nb', 2, 2, 1);
check('α\n🙂\n', 'α\n🙂\n\n', 0, 1, 1);
check('header\nold\nend', 'header\n' + 'new\n'.repeat(600) + 'end', 1, 600, 1, true);
console.log('8 file comparisons reconstructed the current source.');
