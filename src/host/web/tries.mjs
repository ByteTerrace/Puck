// Holds what `WasmHelps` and `WasmLanes` say against the engine of node, which is that of Chrome:
//
//     node src/host/web/tries.mjs [inputs for each]
//
// Each helper is run beside exact arithmetic, and each twin beside the instruction whose place it takes, at the ends of
// the types and at random. `puckc` runs its own WebAssembly by the twins, so only this finds one that is wrong in the
// same way as what was written with it. Nothing needs it to build or to check: it is for whoever changes those lines.

import { readFileSync } from 'node:fs';
import { cause_of } from './system.js';

const source = name => readFileSync(new URL(`../../compiler/${name}.puck`, import.meta.url), 'utf8');
const quoted = text => text.slice(text.indexOf('= """') + 5, text.indexOf('\n"""'));

// ---- The instructions, from the lines of the specification

const codes = new Map();
for (const line of quoted(source('wasm_index')).split(';')) {
  const [, name, bytes, takes, gives] = /^\s*(\S+) ((?:[0-9A-F]{2} )+)(\S+) (\S+)$/.exec(line) ?? [];
  if (name) codes.set(name, { bytes: bytes.trim().split(' ').map(one => parseInt(one, 16)), takes, gives });
}

const number = n => {
  const out = [];
  for (n = BigInt(n); n > 127n; n >>= 7n) out.push(Number(n & 127n) | 128);
  return [...out, Number(n)];
};
const signed = n => {
  const out = [];
  for (n = BigInt.asIntN(64, BigInt(n)); ; n >>= 7n) {
    const low = Number(n & 127n);
    if ((n >> 7n === 0n && !(low & 64)) || (n >> 7n === -1n && low & 64)) return [...out, low];
    out.push(low | 128);
  }
};
const op = name => {
  const one = codes.get(name);
  if (!one) throw new Error(`the index has no ${name}`);
  return one.bytes.length === 1 ? one.bytes : [one.bytes[0], ...number(one.bytes[1])];
};

// ---- The helpers

const helpers = lines => {
  const all = [], plain = letters => (letters === '_' ? '' : letters);
  for (const line of lines.split('\n').map(one => one.trim())) {
    if (line.startsWith('fn ')) {
      const [, name, takes, gives, locals] = line.split(' ');
      all.push({ name, takes: plain(takes), gives: plain(gives), locals: plain(locals), words: [] });
    } else if (line && !line.startsWith('//')) all.at(-1).words.push(...line.split(/\s+/));
  }
  return all;
};

// The words for an instruction, as `WasmHelps.words` has them.
const pairs = source('wasm_helps').matchAll(/\("([^"]+)", \.(\w+)\)/g);
const words = new Map([...pairs].map(([, word, name]) => [word, name]));
const spoken = new Map([...codes.keys()].map(name => [name.replaceAll('.', '_'), name]));
spoken.set('branch', 'if').set('otherwise', 'else').set('leave', 'return');
const named = name => op(spoken.get(name));

const block = { block: 'block', loop: 'loop', if: 'if' };
const wide = new Set(['add_128', 'sub_128', 'mul_wide_s', 'mul_wide']);
function code_of(word, all) {
  if (words.has(word) && !wide.has(word) && !/^(load|long|\?b|b|g|s|t)$/.test(word)) return named(words.get(word));
  if (block[word]) return [...op(word), 0x40];
  if (word === 'root') return ['f64_convert_i64_u', 'f64_sqrt', 'i64_trunc_sat_f64_u'].flatMap(named);
  if (word === 'base') return [...op('i64.const'), 0];
  if (word === 'store') return [...op('i64.store'), 0, 0];
  if (word === 'store8') return [...op('i32.store8'), 0, 0];
  if (word[0] === '@') return [...op('call'), ...number(all.findIndex(one => one.name === word.slice(1)))];
  const [, front, nth] = /^(load|long|\?b|b|g|s|t)(\d+)$/.exec(word) ?? [];
  if (front) return [...named(words.get(front)), ...(front.startsWith('lo') ? [0] : []), ...number(nth)];
  if (/^0x[0-9a-f]{8}f$/.test(word)) {
    return [...op('f32.const'), ...new Uint8Array(Uint32Array.of(Number(word.slice(0, 10))).buffer)];
  }
  const is_half = word.endsWith('w'), text = is_half ? word.slice(0, -1) : word;
  const value = text[0] === '-' ? -BigInt(text.slice(1)) : BigInt(text);
  return is_half ? [...op('i32.const'), ...signed(BigInt.asIntN(32, value))] : [...op('i64.const'), ...signed(value)];
}

// ---- Modules

const types = { i: 0x7f, l: 0x7e, f: 0x7d, v: 0x7b }, list = all => [...number(all.length), ...all.flat()];
const section = (id, content) => [id, ...number(content.length), ...content];
function instance(functions) {
  const sized = bytes => [...number(bytes.length), ...bytes], text = name => list([...Buffer.from(name)].map(c => [c]));
  const letters = all => list([...all].map(one => [types[one]]));
  const bytes = [
    0, 97, 115, 109, 1, 0, 0, 0,
    ...section(1, list(functions.map(one => [0x60, ...letters(one.takes), ...letters(one.gives)]))),
    ...section(3, list(functions.map((_, k) => number(k)))),
    // A memory with addresses of 64 bits.
    ...section(5, [1, 4, 1]),
    ...section(7, list(functions.map((one, k) => [...text(one.name), 0, ...number(k)]))),
    ...section(10, list(functions.map(one => {
      const locals = list([...one.locals].map(type => [1, types[type]]));
      return sized([...locals, ...one.code, ...op('end')]);
    }))),
  ];
  return new WebAssembly.Instance(new WebAssembly.Module(new Uint8Array(bytes))).exports;
}

// ---- Exact arithmetic

const bits = (n, x) => BigInt.asUintN(n, x), sign = (n, x) => BigInt.asIntN(n, x);
const most = bits(64, -1n), most_128 = bits(128, -1n), top = 1n << 63n, top_128 = 1n << 127n;
const min = (a, b) => (a < b ? a : b), max = (a, b) => (a > b ? a : b), size = x => (x < 0n ? -x : x);
const held = (x, n) => bits(n, min(max(x, -(1n << BigInt(n - 1))), (1n << BigInt(n - 1)) - 1n));
const pair = (low, high) => low | high << 64n, two = x => [bits(64, x), bits(64, x >> 64n)], truth = x => (x ? 1n : 0n);
const near = (x, by) => {
  const floor = x >> by, rest = x - (floor << by), half = 1n << (by - 1n);
  return by > 0n && (rest > half || (rest === half && floor & 1n)) ? floor + 1n : floor;
};
const divided = (n, d) => {
  const [a, b] = [size(n), size(d)], quotient = a / b, rest = a % b;
  const made = 2n * rest > b || (2n * rest === b && quotient & 1n) ? quotient + 1n : quotient;
  return (n < 0n) !== (d < 0n) ? -made : made;
};
const root = n => {
  if (n < 2n) return n;
  for (let x = 1n << BigInt((n.toString(2).length + 1) >> 1); ;) {
    const y = (x + n / x) >> 1n;
    if (y >= x) return x;
    x = y;
  }
};
const real = n => {
  if (n === 0n) return 0n;
  let power = BigInt(n.toString(2).length - 1), part = power <= 23n ? n << (23n - power) : near(n, power - 23n);
  if (part >> 24n) { part >>= 1n; power++; }
  return ((power + 127n) << 23n) | (part & 0x7fffffn);
};

// What each helper gives for `a`, or nothing for what nobody asks it.
const s = x => sign(64, x), d = x => sign(128, x);
const exact = {
  min_u: a => [min(...a)], max_u: a => [max(...a)],
  min_s: a => [bits(64, min(...a.map(s)))], max_s: a => [bits(64, max(...a.map(s)))],
  clamp_s: a => s(a[1]) <= s(a[2]) && [bits(64, min(max(s(a[0]), s(a[1])), s(a[2])))],
  mul_wide: a => two(a[0] * a[1]), mul_wide_s: a => two(s(a[0]) * s(a[1])),
  div_wide: a => a[0] < a[2] && [pair(a[1], a[0]) / a[2], pair(a[1], a[0]) % a[2]],
  end_of: a => [s(a[0]) < 0n ? top : top - 1n],
  add_s: a => [held(s(a[0]) + s(a[1]), 64)], sub_s: a => [held(s(a[0]) - s(a[1]), 64)],
  mul_s: a => [held(s(a[0]) * s(a[1]), 64)],
  add_u: a => [min(a[0] + a[1], most)], sub_u: a => [max(a[0] - a[1], 0n)], mul_u: a => [min(a[0] * a[1], most)],
  fit_ss: a => [held(d(pair(...a)), 64)], fit_uu: a => [min(pair(...a), most)],
  fit_us: a => [min(pair(...a), top - 1n)],
  fit_su: a => [min(max(d(pair(...a)), 0n), most)],
  add_carry_u: a => { const x = a[0] + a[1] + a[2]; return [bits(64, x), truth(x > most)]; },
  sub_borrow_u: a => { const x = a[0] - a[1] - a[2]; return [bits(64, x), truth(x < 0n)]; },
  mul_carry_u: a => [bits(64, a[0] * a[1]), truth(a[0] * a[1] > most)],
  add_carry_s: a => { const x = s(a[0]) + s(a[1]) + a[2]; return [bits(64, x), truth(x !== s(x))]; },
  sub_borrow_s: a => { const x = s(a[0]) - s(a[1]) - a[2]; return [bits(64, x), truth(x !== s(x))]; },
  mul_carry_s: a => { const x = s(a[0]) * s(a[1]); return [bits(64, x), truth(x !== s(x))]; },
  add_128: a => two(pair(a[0], a[1]) + pair(a[2], a[3])), sub_128: a => two(pair(a[0], a[1]) - pair(a[2], a[3])),
  mul_128: a => two(pair(a[0], a[1]) * pair(a[2], a[3])),
  less_u128: a => [truth(pair(a[0], a[1]) < pair(a[2], a[3]))],
  less_s128: a => [truth(d(pair(a[0], a[1])) < d(pair(a[2], a[3])))],
  neg_128: a => two(-pair(...a)), abs_128: a => two(size(d(pair(...a)))),
  shl_128: a => two(pair(a[0], a[1]) << a[2]), shr_u128: a => two(pair(a[0], a[1]) >> a[2]),
  shr_s128: a => two(d(pair(a[0], a[1])) >> a[2]),
  div_u128: a => {
    const [n, by] = [pair(a[0], a[1]), pair(a[2], a[3])];
    return by && [...two(n / by), ...two(n % by)];
  },
  div_s128: a => {
    const [n, by] = [d(pair(a[0], a[1])), d(pair(a[2], a[3]))];
    return by && !(n === -top_128 && by === -1n) && [...two(n / by), ...two(n % by)];
  },
  add_stop_u128: a => two(min(pair(a[0], a[1]) + pair(a[2], a[3]), most_128)),
  sub_stop_u128: a => two(max(pair(a[0], a[1]) - pair(a[2], a[3]), 0n)),
  mul_stop_u128: a => two(min(pair(a[0], a[1]) * pair(a[2], a[3]), most_128)),
  add_stop_s128: a => two(held(d(pair(a[0], a[1])) + d(pair(a[2], a[3])), 128)),
  sub_stop_s128: a => two(held(d(pair(a[0], a[1])) - d(pair(a[2], a[3])), 128)),
  mul_stop_s128: a => two(held(d(pair(a[0], a[1])) * d(pair(a[2], a[3])), 128)),
  stop_us128: a => two(min(pair(...a), top_128 - 1n)), stop_su128: a => two(max(d(pair(...a)), 0n)),
  mul_round: a => a[2] > 0n && a[2] < 64n && [held(near(s(a[0]) * s(a[1]), a[2]), 64)],
  div_round: a => a[1] && a[2] > 0n && a[2] < 64n && [held(divided(s(a[0]) << a[2], s(a[1])), 64)],
  near: a => a[1] > 0n && a[1] < 64n && [bits(64, near(s(a[0]), a[1]))],
  raise_s: a => a[1] < 64n && [held(s(a[0]) << a[1], 64)], raise_u: a => a[1] < 63n && [min(a[0] << a[1], top - 1n)],
  unfold: a => {
    const x = sign(16, a[0]);
    a[0] = bits(64, x);
    return [bits(64, divided(max(x, -32767n) * 65536n, 32767n))];
  },
  root_64: a => [root(a[0])], isqrt: a => [root(pair(...a))],
  near_root: a => {
    const n = pair(...a), low = root(n);
    return [min(n - low * low > low ? low + 1n : low, top - 1n)];
  },
  turn_bytes: a => [Buffer.from(a[0].toString(16).padStart(16, '0'), 'hex').readBigUInt64LE()],
  clmul: a => {
    let made = 0n;
    for (let k = 0n; k < 64n; k++) if (a[1] >> k & 1n) made ^= a[0] << k;
    return two(made);
  },
  pack_bytes: a => {
    let made = 0n, at = 0n;
    for (let k = 0n; k < 8n; k++) if (a[1] >> k & 1n) made |= (a[0] >> 8n * k & 255n) << 8n * at++;
    return [made];
  },
  // One side of a vector and the sum of the squares of all.
  way: a => {
    const sides = a.map(one => max(s(one), 1n - top)), sum = sides.reduce((all, one) => all + one * one, 0n);
    [, a[1], a[2]] = [a[0] = bits(64, sides[0]), ...two(sum)];
    if (sides[0] === 0n) return [0n];
    const n = sides[0] * sides[0] << 124n, low = root(n / sum), past = (2n * low + 1n) ** 2n * sum - 4n * n;
    const made = past < 0n || (past === 0n && low & 1n) ? low + 1n : low;
    return [bits(64, sides[0] < 0n ? -made : made)];
  },
  float_u128: a => [real(pair(...a))],
  float_s128: a => { const n = d(pair(...a)); return [n < 0n ? real(-n) | 0x80000000n : real(n)]; },
};
// SHA-1 by RFC 3174 and AES by FIPS 197, with four words of 32 bits for a vector. The first word of a state of SHA-1 and
// of its schedule is the top lane, and a state of AES has its columns from the lowest lane on.
const w = x => bits(32, x), rol = (x, n) => w(x << n | w(x) >> 32n - n);
const four_rounds = (f, k) => x => {
  let [d, c, b, a] = x, e = 0n;
  for (const t of [7, 6, 5, 4]) [a, b, c, d, e] = [w(rol(a, 5n) + f(b, c, d) + e + x[t] + k), a, rol(b, 30n), c, d];
  return [d, c, b, a];
};
const parity = (b, c, d) => b ^ c ^ d;
const times_in = (a, b) => {
  let made = 0n;
  for (let k = 7n; k >= 0n; k--) made = made << 1n ^ (made >> 7n ? 0x11bn : 0n) ^ (b >> k & 1n ? a : 0n);
  return made;
};
const box = Array.from({ length: 256 }, (_, k) => {
  const x = BigInt(k), y = BigInt(Array.from({ length: 256 }, (_, n) => n).find(n => times_in(x, BigInt(n)) === 1n) ?? 0);
  return [0n, 1n, 2n, 3n, 4n].reduce((all, n) => all ^ (y << n | y >> 8n - n) & 255n, 0x63n);
});
const unbox = box.map((_, k) => BigInt(box.indexOf(BigInt(k))));
const byte = (words, column, row) => Number(words[column & 3] >> 8n * BigInt(row) & 255n);
const columns = of => [0, 1, 2, 3].map(c => [0, 1, 2, 3].reduce((all, r) => all | of(c, r) << 8n * BigInt(r), 0n));
const mixed = (words, by) => columns((c, r) => (
  [0, 1, 2, 3].reduce((all, k) => all ^ times_in(BigInt(byte(words, c, k)), by[k - r & 3]), 0n)));
const there = x => columns((c, r) => box[byte(x, c + r, r)]), back = x => columns((c, r) => unbox[byte(x, c - r, r)]);
const on = [2n, 3n, 1n, 1n], off = [14n, 11n, 13n, 9n];
const keyed = (made, x) => made.map((one, k) => one ^ x[k + 4]);
const steps = {
  sha1_choose: four_rounds((b, c, d) => b & c | w(~b) & d, 0x5a827999n),
  sha1_parity: four_rounds(parity, 0x6ed9eba1n),
  sha1_majority: four_rounds((b, c, d) => b & c | b & d | c & d, 0x8f1bbcdcn),
  sha1_parity_late: four_rounds(parity, 0xca62c1d6n),
  sha1_next_e: x => [x[4], x[5], x[6], w(x[7] + rol(x[3], 30n))],
  // The words t - 16 and t - 14 of the schedule, and then t - 3, of which the last is the first one made.
  sha1_msg1: x => [x[0] ^ x[6], x[1] ^ x[7], x[2] ^ x[0], x[3] ^ x[1]],
  sha1_msg2: x => {
    const [c, b, a] = [rol(x[1] ^ x[4], 1n), rol(x[2] ^ x[5], 1n), rol(x[3] ^ x[6], 1n)];
    return [rol(x[0] ^ a, 1n), c, b, a];
  },
  aes_round: x => keyed(mixed(there(x), on), x), aes_last_round: x => keyed(there(x), x),
  aes_inverse_round: x => keyed(mixed(back(x), off), x), aes_inverse_last_round: x => keyed(back(x), x),
  aes_key_words: x => [x[1], x[3]].flatMap(one => {
    const made = [0, 1, 2, 3].reduce((all, r) => all | box[byte([one], 0, r)] << 8n * BigInt(r), 0n);
    return [made, rol(made, 24n)];
  }),
  aes_inverse_mix: x => mixed(x, off),
};
Object.assign(exact, steps);
// What only stands in a helper that is held here, what needs the memory of a program, and the steps of SHA-256, which
// the library has examples for.
const unheld = new Set([
  'next_word', 'guard', 'crc32', 'sha_round', 'sha_rounds', 'sha_early', 'sha_late', 'sha_first', 'sha_second',
  'sha1_mix', 'sha1_turn', 'sha1_four', 'aes_double', 'aes_times', 'aes_square', 'aes_invert', 'aes_turn', 'aes_box',
  'aes_unbox', 'aes_boxes', 'aes_unboxes', 'aes_pick', 'aes_mix', 'aes_unmix', 'aes_rows', 'aes_unrows',
]);

// ---- Inputs

const ends = [
  0n, 1n, 2n, 3n, 7n, 255n, (1n << 31n) - 1n, 1n << 31n, (1n << 32n) - 1n, 1n << 32n, (1n << 32n) + 1n, 1n << 46n,
  (1n << 62n) - 1n, 1n << 62n, top - 1n, top, top + 1n, most - (1n << 32n), most - 2n, most - 1n, most,
  0xb504f333f9de6484n, // the root of a half
];
let seed = 1n;
const chance = () => {
  seed = bits(64, seed * 6364136223846793005n + 1442695040888963407n);
  return bits(64, (seed >> 17n) ^ (seed << 13n));
};
const pick = below => Number(chance() % BigInt(below));
const word = () => {
  const how = pick(10);
  if (how < 4) return ends[pick(ends.length)];
  const some = chance() >> BigInt(pick(64));
  return how < 6 ? bits(64, -some) : some;
};
// A vector is two words. Lanes that are alike are where a comparison goes wrong.
const lanes = before => {
  const all = before.filter((_, k) => k % 2 === 0);
  return all.length && pick(4) === 0 ? all[0] ^ 1n << BigInt(pick(64)) : pick(3) ? word() : chance();
};
// The parameters that say how far something is shifted.
const shifts = new Set([
  'mul_round 2', 'div_round 2', 'near 1', 'raise_s 1', 'raise_u 1', 'shl_128 2', 'shr_u128 2', 'shr_s128 2',
]);

// ---- The trials

const times = Number(process.argv[2] ?? 20000), view = new DataView(new ArrayBuffer(4));
let wrong = 0;
const plain = (gives, made) => (Array.isArray(made) ? made : [made]).map((one, k) => {
  if (gives[k] === 'f') { view.setFloat32(0, one); return BigInt(view.getUint32(0)); }
  return gives[k] === 'i' ? BigInt(one >>> 0) : bits(64, one);
});
const compare = (name, given, got, expected) => {
  if (got.every((one, k) => one === expected[k])) return true;
  const text = all => all.map(one => '0x' + one.toString(16)).join(' ');
  console.log(`${name}(${text(given)}) gives ${text(got)}, not ${text(expected)}`);
  wrong++;
  return false;
};

const helps = helpers(quoted(source('wasm_helps')));
const own = instance(helps.map(one => ({ ...one, code: one.words.flatMap(word => code_of(word, helps)) })));
let count = 0;
for (const { name, takes, gives } of helps) {
  if (unheld.has(name)) continue;
  if (!exact[name]) { console.log(`nothing holds the helper ${name}`); wrong++; continue; }
  count++;
  for (let k = 0; k < times; k++) {
    const given = [...takes].map((type, at) => {
      if (type === 'i') return steps[name] ? bits(32, chance()) : BigInt(pick(2));
      return shifts.has(`${name} ${at}`) ? BigInt(pick(128)) : word();
    });
    const expected = exact[name](given);
    if (!expected) continue;
    const made = own[name](...given.map((one, at) => (takes[at] === 'i' ? Number(one) : one)));
    if (!compare(name, given, plain(gives, made), expected)) break;
  }
}
console.log(`${count} helpers beside exact arithmetic, ${helps.length - count} not held here`);

// A twin has the words of its vectors, and the instruction gets them by lanes of 64 bits.
const twins = helpers(quoted(source('wasm_lanes')));
const in_words = letters => letters.replaceAll('v', 'll');
// The lanes of a shuffle stand in the instruction, so its twin is not held here.
const is_plain = ({ name }) => codes.get(name)?.bytes[0] === 0xfd && name !== 'i8x16.shuffle';
const direct = twins.filter(is_plain).map(({ name }) => {
  const { takes, gives } = codes.get(name), code = [];
  let at = 0;
  for (const letter of takes) {
    if (letter !== 'v') { code.push(...op('local.get'), at++); continue; }
    code.push(...op('local.get'), at++, ...op('i64x2.splat'), ...op('local.get'), at++, ...op('i64x2.replace_lane'), 1);
  }
  code.push(...op(name));
  if (gives !== 'v') return { name, takes: in_words(takes), gives, locals: '', code };
  code.push(...op('local.set'), at);
  for (const lane of [0, 1]) code.push(...op('local.get'), at, ...op('i64x2.extract_lane'), lane);
  return { name, takes: in_words(takes), gives: 'll', locals: 'v', code };
});
const said = instance(twins.map(one => ({ ...one, code: one.words.flatMap(word => code_of(word, twins)) })));
const done = instance(direct);
for (const { name, takes, gives } of direct) {
  for (let k = 0; k < times; k++) {
    const given = [];
    for (const type of takes) given.push(type === 'i' ? bits(32, chance()) : lanes(given));
    const real = given.map((one, at) => (takes[at] === 'i' ? Number(one) | 0 : one));
    if (!compare(name, given, plain(gives, said[name](...real)), plain(gives, done[name](...real)))) break;
  }
}
console.log(`${direct.length} twins beside the instructions of this engine`);

// What the page makes of the words for a trap: a division, the memory, or another instruction.
const traps = [
  [3, 'i64.div_u', [1n, 0n]], [3, 'i64.rem_u', [1n, 0n]], [3, 'i64.div_s', [bits(64, -top), most]],
  [2, 'i64.load', [1n << 40n]], [4, 'unreachable', []],
];
for (const [cause, name, given] of traps) {
  const code = given.flatMap((_, k) => [...op('local.get'), k]);
  code.push(...op(name), ...(name === 'i64.load' ? [0, 0] : []));
  const { run } = instance([{ name: 'run', takes: 'l'.repeat(given.length), gives: 'l', locals: '', code }]);
  try { run(...given); console.log(`${name} does not stop`); wrong++; } catch (error) {
    if (cause_of(error.message) === cause) continue;
    console.log(`\`${error.message}\` of ${name} counts as ${cause_of(error.message)}, not ${cause}`);
    wrong++;
  }
}
process.exit(wrong ? 1 : 0);
