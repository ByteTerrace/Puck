// Sessions of drawn.js that went wrong once, by their seeds. In each the editor shows what `puckc check` says, but where
// the syntax of a test is wrong: the rule for that stands at `checked` in drawn.js.
const { execFile } = require('node:child_process');
const path = require('node:path');
const { test } = require('node:test');

const seeds = [20, 20003, 22039, 30001, 30026, 32018, 32035, 33030, 50043, 50048, 67024, 67040, 83035, 86014, 102012];

for (const seed of seeds) {
  test(`session ${seed}`, () => new Promise((done, fail) => {
    execFile(process.execPath, [path.join(__dirname, 'drawn.js'), seed, 1, 40], (error, said) => (error ? fail(new Error(said)) : done()));
  }));
}
