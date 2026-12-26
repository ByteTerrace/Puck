// Trials of a helper of a page that catches up with images while the program places them and takes them away
// (`catch_up` of src/stub/web/system.js, `enter` and `unmap` of src/stub/web/launcher/map.puck):
//
//     node tests/imagetrials/imagetrials.mjs [milliseconds [another system.js]]
//
// It ends with 0 if all held. The first ones have the program do its part at one moment of the helper's, so they show
// the same each time. The last one runs both on threads of their own, for a second or as long as it is told. Nothing
// needs it to build or to check: it is for whoever changes one of the three.

import { pathToFileURL } from 'node:url';
import { Worker, isMainThread, parentPort, workerData } from 'node:worker_threads';

const url = isMainThread
  ? (process.argv[3] ? pathToFileURL(process.argv[3]).href : new URL('../../src/stub/web/system.js', import.meta.url).href)
  : workerData.url;
const { Files, Program } = await import(url);

// ---- Two images: one gives 40, and one what that gives and 2 more. Each has 64 bytes of constants, all 7.

const number = n => { const out = []; for (; n > 127; n = Math.floor(n / 128)) out.push((n % 128) | 128); return [...out, n]; };
const text = name => [name.length, ...new TextEncoder().encode(name)];
const section = (id, ...all) => { const bytes = all.flat(); return [id, ...number(bytes.length), ...bytes]; };
const constants = 64;

function image(calls) {
  const memory = [...text('env'), ...text('memory'), 2];
  const imports = [calls ? 3 : 2, ...memory, 5, 1, ...number(65536), ...text('env'), ...text('base'), 3, 0x7e, 0,
    ...(calls ? [...text('m'), ...text('0'), 0, 0] : [])];
  const body = calls ? [0, 0x10, 0, 0x42, 2, 0x7c, 0x0b] : [0, 0x42, 40, 0x0b];
  const types = section(1, 1, 0x60, 0, 1, 0x7e);
  // The numbers of the first section: the bytes of the constants, places, stack, exports, the place of the flags, and none.
  const before = 8 + 2 + 5 + 24 + types.length;
  const flags = before + 1 + number(imports.length).length + 1 + memory.length;
  const head = new Uint8Array(Uint32Array.of(constants, 0, 0, 1, flags, 0).buffer);
  return Uint8Array.from([
    0, 0x61, 0x73, 0x6d, 1, 0, 0, 0, ...section(0, text('puck'), [...head]), ...types, ...section(2, imports),
    ...section(3, 1, 0), ...section(7, 1, ...text('e0'), 0, calls ? 1 : 0), ...section(10, 1, body.length, body),
    ...section(11, 1, 0, 0x23, 0, 0x0b, constants, Array(constants).fill(7)),
  ]);
}
const callee = image(false), caller = image(true);

// ---- The program's part, step by step as `Map` does it

const unit = 65536, rows = 2 * unit, count = 64, last = unit, given = 238;
const names = { stamp: 0, bytes: 8, count: 16, base: 24, first: 32, places: 40, exports: 44, slots: 48, slot_count: 56 };

class Rows {
  constructor(memory) { this.memory = memory; }
  data() { return new DataView(this.memory.buffer); }
  longs() { return new BigUint64Array(this.memory.buffer); }
  // Each row has 1,024 bytes for its module, its constants and its slots.
  room(row) { return 3 * unit + 1024 * row; }
  base(row) { return this.room(row) + 512; }
  first(row) { return 100 + 4 * row; }
  // Fills a row that is free.
  fill(row, bytes, calls) {
    const data = this.data(), at = rows + 64 * row, long = (name, n) => data.setBigUint64(at + names[name], BigInt(n), true);
    new Uint8Array(this.memory.buffer, this.room(row), bytes.length).set(bytes);
    new Uint8Array(this.memory.buffer, this.base(row), constants).fill(7);
    long('bytes', this.room(row));
    long('count', bytes.length);
    long('base', this.base(row));
    long('first', this.first(row));
    long('slots', this.room(row) + 768);
    data.setUint32(at + names.places, 0, true);
    data.setUint32(at + names.exports, 1, true);
    data.setUint32(at + names.slot_count, calls === undefined ? 0 : 1, true);
    if (calls !== undefined) {
      data.setUint32(this.room(row) + 768, calls, true);
      data.setUint32(this.room(row) + 772, 0, true);
    }
  }
  bump() { return Atomics.add(this.longs(), last / 8, 1n) + 1n; }
  enter(row) {
    const stamp = Atomics.load(this.longs(), last / 8) + 1n;
    Atomics.exchange(this.longs(), (rows + 64 * row) / 8, stamp);
    this.bump();
  }
  take(row) {
    Atomics.exchange(this.longs(), (rows + 64 * row) / 8, 0n);
    this.bump();
  }
  // What had the module and the constants of a row belongs to somebody else now.
  give_back(row) { new Uint8Array(this.memory.buffer, this.room(row), 1024).fill(given); }
  is_given(row) { return new Uint8Array(this.memory.buffer, this.room(row), 1024).every(one => one === given); }
}

const memory_of = () => new WebAssembly.Memory({ address: 'i64', initial: 8n, maximum: 65536n, shared: true });

// A helper whose steps [on] hears of: `copy` before it copies a module, and `place` before it places one.
function helper(memory, on = () => {}) {
  const own = new (class extends Program {
    view(at, size) { if (this.rows) on('copy', Number(at)); return super.view(at, size); }
    place(...all) { on('place', Number(all[1])); return super.place(...all); }
  })(new Files(), [], { memory, shared: true, say: () => {} });
  own.rows = { at: BigInt(rows), count, last: BigInt(last) };
  return own;
}
const answer = (own, row, all) => own.table.length > BigInt(all.first(row)) && own.table.get(BigInt(all.first(row)))?.();

// ---- The trials

let held = 0, not = 0;
function hold(what, trial) {
  let why = '';
  try { if (!trial()) why = 'it is not so'; } catch (error) { why = String(error).split('\n')[0]; }
  if (why) not++; else held++;
  console.log(why ? `FAIL ${what}: ${why}` : `ok   ${what}`);
}

// Runs [act] once, at the first [step] of a helper at [where].
function once(step, where, act) {
  let done = false;
  return (kind, at) => { if (!done && kind === step && at === where()) { done = true; act(); } };
}

function trials() {
  hold('an image and one that calls it stand, and go again', () => {
    const memory = memory_of(), all = new Rows(memory), own = helper(memory);
    all.fill(5, callee);
    all.fill(2, caller, 5);
    all.enter(5);
    all.enter(2);
    own.catch_up();
    const good = answer(own, 5, all) === 40n && answer(own, 2, all) === 42n;
    all.take(5);
    all.take(2);
    own.catch_up();
    return good && !answer(own, 5, all) && !answer(own, 2, all);
  });
  hold('an image is taken away before its module is copied', () => {
    const memory = memory_of(), all = new Rows(memory);
    const own = helper(memory, once('copy', () => all.room(1), () => { all.take(1); all.give_back(1); }));
    all.fill(1, callee);
    all.enter(1);
    own.catch_up();
    return !answer(own, 1, all) && all.is_given(1);
  });
  hold('one is taken away before it is placed, and nothing is written where its constants were', () => {
    const memory = memory_of(), all = new Rows(memory);
    const own = helper(memory, once('place', () => all.base(1), () => { all.take(1); all.give_back(1); }));
    all.fill(1, callee);
    all.enter(1);
    own.catch_up();
    if (!all.is_given(1)) return false;
    own.catch_up();
    return !answer(own, 1, all);
  });
  hold('only the image that another one calls is gone yet', () => {
    const memory = memory_of(), all = new Rows(memory), own = helper(memory);
    all.fill(1, callee);
    all.fill(2, caller, 1);
    all.enter(1);
    all.enter(2);
    all.take(1);
    own.catch_up();
    all.take(2);
    own.catch_up();
    return !answer(own, 2, all);
  });
  hold('two come while the rows are read, the called one in a row that was looked at', () => {
    const memory = memory_of(), all = new Rows(memory);
    const own = helper(memory, once('copy', () => all.room(1), () => { all.enter(0); all.enter(2); }));
    all.fill(0, callee);
    all.fill(1, callee);
    all.fill(2, caller, 0);
    all.enter(1);
    own.catch_up();
    own.catch_up();
    return answer(own, 0, all) === 40n && answer(own, 1, all) === 40n && answer(own, 2, all) === 42n;
  });
  hold('a row has another image while it is read', () => {
    const memory = memory_of(), all = new Rows(memory);
    const own = helper(memory, once('copy', () => all.room(1), () => {
      all.take(1);
      all.give_back(1);
      all.fill(1, caller, 0);
      all.enter(1);
    }));
    all.fill(0, callee);
    all.enter(0);
    all.fill(1, callee);
    all.enter(1);
    own.catch_up();
    own.catch_up();
    return answer(own, 1, all) === 42n;
  });
}

// The helper catches up as fast as it can while the program places two images, and takes them away again.
async function together(milliseconds) {
  const memory = memory_of(), all = new Rows(memory), stop = 7 * unit / 4, words = new Int32Array(memory.buffer);
  const worker = new Worker(new URL(import.meta.url), { workerData: { url, memory, stop } });
  const ended = new Promise(done => { worker.on('message', done); worker.on('error', error => done({ wrong: String(error) })); });
  await new Promise(done => worker.once('online', done));
  while (Atomics.load(words, stop + 1) === 0) await new Promise(done => setTimeout(done, 1));
  const until = performance.now() + milliseconds;
  let turns = 0, written = 0;
  for (; performance.now() < until && Atomics.load(words, stop + 1) === 1; turns++) {
    const from = turns % 7;
    all.fill(from, callee);
    all.fill(from + 8, caller, from);
    all.enter(from);
    all.enter(from + 8);
    for (let k = turns % 300; k > 0; k--) Atomics.load(words, stop);
    all.take(from);
    all.take(from + 8);
    all.give_back(from);
    all.give_back(from + 8);
    for (let k = 40 * (turns % 50); k > 0; k--) Atomics.load(words, stop);
    if (!all.is_given(from) || !all.is_given(from + 8)) written++;
  }
  Atomics.store(words, stop, 1);
  const { wrong, caught, stood } = await ended;
  const what = `${turns} times two images came and went beside a helper that caught up ${caught ?? '?'} times, and `
    + `${stood ?? '?'} of these with one of them`;
  hold(what, () => { if (wrong) throw new Error(wrong); if (written) throw new Error(`${written} times it wrote into what was given back`); return stood > 0; });
}

if (isMainThread) {
  trials();
  await together(Number(process.argv[2] ?? 1000));
  console.log(`\n${held} held, ${not} did not.`);
  process.exitCode = not ? 1 : 0;
} else {
  const { memory, stop } = workerData, own = helper(memory), all = new Rows(memory), words = new Int32Array(memory.buffer);
  let caught = 0, stood = 0, wrong = '';
  Atomics.store(words, stop + 1, 1);
  try {
    for (; Atomics.load(words, stop) === 0; caught++) {
      own.catch_up();
      let any = false;
      for (let row = 0; row < 7; row++) {
        const one = answer(own, row, all), two = answer(own, row + 8, all);
        if ((one && one !== 40n) || (two && two !== 42n)) throw new Error(`an image gives ${one} and ${two}`);
        any ||= !!one;
      }
      if (any) stood++;
    }
  } catch (error) { wrong = String(error).split('\n')[0]; }
  Atomics.store(words, stop + 1, 2);
  parentPort.postMessage({ wrong, caught, stood });
}
