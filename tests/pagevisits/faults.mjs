// What `check` of a page says of tests that go wrong only as code, after more steps than the interpreter takes, by the
// page's own `system.js`, with no browser. README.md says how to run it. It says nothing if all holds, and throws what
// does not.
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';

const [page] = process.argv.slice(2);
const { Program, unpack } = await import(new URL('../../src/host/web/system.js', import.meta.url));
const [compiler, sources] = await Promise.all(['puckc.wasm', 'sources'].map(name => readFile(join(page, name))));
const module = await WebAssembly.compile(compiler);

// Each block takes more steps than the interpreter does before it goes wrong.
const busy = `
positional fn busy(n: u32) -> u32 {
  var s = n
  for _ in 0..6000000u32 { s = wrap(s * 3 + 1) }
  return s
}
`;
const cases = {
  holds: ['example { busy(1) != busy(2) }', 'Ran 1 example. All the others ran in the interpreter and as WebAssembly.'],
  fails: ['example { busy(1) == busy(2) }', 'Example failed'],
  faults: ['example { if busy(1) != busy(2) { fault("late") }\n  true }', 'failed as WebAssembly: Bad.busy faults: late'],
  never_ends: [`example {
  var s = busy(1)
  while s != 0 unbounded { s = wrap(s + 2) | 1 }
  true
}`, 'did not end in time'],
  reaches_past: [`property(x: [u32]) {
  let s = busy(1)
  load(u32, address(x) + u64(length(x)) * 4) != s
}`, 'reached outside of a view here'],
};

for (const [name, [test, expected]] of Object.entries(cases)) {
  const files = unpack(sources), said = [];
  const head = name === 'reaches_past' ? 'raw module Bad\n' : 'module Bad\n';
  files.put('/worlds/bad/bad.puck', new TextEncoder().encode(`${head}${busy}\n${test}\n`));
  const program = new Program(files, ['puckc', 'check', '/worlds/bad'], { say: (kind, text) => said.push(text), shared: false });
  const code = await program.run(module);
  const all = said.join('');
  if ((code === 0) !== (name === 'holds') || !all.includes(expected)) {
    throw Error(`${name}: ${code}, and not \`${expected}\`:\n${all}`);
  }
}
