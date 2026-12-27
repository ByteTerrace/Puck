// Runs the examples of a module of WebAssembly that the new compiler made: `node case.mjs a.wasm`. It ends with the
// number that `entry` gives, 0 if all blocks hold, or says why the module stopped and ends with 3.
import fs from 'node:fs';
const pages = 4096n;        // 256 MiB of memory, as the module is linked for.
const stack = 64n << 20n;   // Where the data begins. The stack goes down from there.
const wide = (value, mutable) => new WebAssembly.Global({ value: 'i64', mutable }, value);
try {
  const env = {
    memory: new WebAssembly.Memory({ address: 'i64', initial: pages, maximum: pages }),
    table: new WebAssembly.Table({ element: 'anyfunc', address: 'i64', initial: 1024n }),
    stack: wide(stack, true), base: wide(stack, false), first: wide(1n, false),
    fault: () => { throw new Error('fault'); },
  };
  const module = new WebAssembly.Module(fs.readFileSync(process.argv[2]));
  process.exitCode = Number(new WebAssembly.Instance(module, { env }).exports.entry(4096n));
} catch (e) {
  console.log(`stops: ${String(e).slice(0, 200)}`);
  process.exitCode = 3;
}
