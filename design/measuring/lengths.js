// node lengths.js <old puckc> <new puckc> [--lengths 1-8,1-32] [--runs 2] [Module.function ...]: ticks a call of functions
// that go over many elements, by both compilers, with a length drawn anew for each call. `7-7` gives all calls one
// length, which lets the processor guess every jump: that flatters code with more of them. A row says `first` where the
// first element decides. The workloads stand in a copy of src/std in out/measuring/lengths.
const fs = require('fs'), path = require('path'), { spawnSync } = require('child_process');
const root = spawnSync('git', ['rev-parse', '--show-toplevel'], { encoding: 'utf8' }).stdout.trim();
const words = process.argv.slice(2), take = (name, or) => { const k = words.indexOf(name); return k < 0 ? or : words.splice(k, 2)[1]; };
const lengths = take('--lengths', '1-8,1-32').split(',').map(x => x.split('-').map(Number)), runs = +take('--runs', '2');
const compilers = words.splice(0, 2).map(x => path.resolve(x)), only = words;
if (compilers.length < 2) { console.log(fs.readFileSync(__filename, 'utf8').split('\n').slice(0, 4).join('\n')); process.exit(1); }

const most = 128; // The longest that a buffer below holds.
const filled = '  let a = stack([u64; 128])\n  draw_words(to = a, seed = seed)\n';
const list = (type, call) => `  let list = stack(List(memory = stack([${type}; 160]), count = n))\n  ${call}(${call == 'insert' ? 'to' : 'from'} = &list, index = 0${call == 'insert' ? ', item = 7' : ''})`;
const letters = b => `  let a = stack([u8; 128])\n  let b = stack([u8; 128])\n  for i in 0..128 {\n    a[i] = 'a'\n    b[i] = 'A'\n  }\n${b}  is_same_word(a = a[0..n], b = b[0..n])`;
// The file and the function, and by the name of each kind of call the block that makes it for [n] elements.
const kinds = [
  ['collections/bitsets.puck', 'BitSets.is_empty', { all: '  is_empty(of = stack([u64; 128])[0..n])', first: '  let a = stack([u64; 128])\n  a[0] = seed | 1\n  is_empty(of = a[0..n])' }],
  ['collections/bitsets.puck', 'BitSets.count', { all: filled + '  count(of = a[0..n])' }],
  ['collections/bitsets.puck', 'BitSets.meets', { all: filled + '  meets(a = a[0..n], b = stack([u64; 128])[0..n])', first: filled + '  a[0] = 1\n  meets(a = a[0..n], b = a[0..n])' }],
  ['collections/bitsets.puck', 'BitSets.holds', { all: filled + '  holds(all = a[0..n], of = a[0..n])' }],
  ['collections/bitsets.puck', 'BitSets.shared', { all: filled + '  let b = stack([u64; 128])\n  draw_words(to = b, seed = ~seed)\n  shared(a = a[0..n], b = b[0..n])' }],
  ['collections/populations.puck', 'Populations.count', { all: filled + '  count(occupancy = a[0..n])' }],
  ['collections/lists.puck', 'Lists.insert', { u32: list('u32', 'insert'), u64: list('u64', 'insert') }],
  ['collections/lists.puck', 'Lists.remove', { u32: list('u32', 'remove'), u64: list('u64', 'remove') }],
  ['memory/views.puck', 'Views.copy_within', { down: '  copy_within(items = stack([u32; 160]), to = 0, from = 1, count = n)', up: '  copy_within(items = stack([u32; 160]), to = 1, from = 0, count = n)' }],
  ['text/texts.puck', 'Texts.is_same_word', { all: letters(''), first: letters("  a[0] = 'x'\n") }],
  ['text/texts.puck', 'Texts.shared_prefix_length', { all: '  shared_prefix_length(a = stack([u8; 128])[0..n], b = stack([u8; 128])[0..n])' }],
  ['text/texts.puck', 'Texts.end_of_part', { all: "  end_of_part(stack([u8; 128])[0..n], '\\n')" }],
  ['text/texts.puck', 'Texts.read_part', { all: "  let r = stack(Cursor(rest = stack([u8; 128])[0..n]))\n  read_part(r = &r, delimiter = '\\n')" }],
  ['text/texts.puck', 'Texts.find', { all: '  find(text = stack([u8; 128])[0..n], part = " t")' }],
  ['maths/bigintegers.puck', 'BigIntegers.divide_word', { all: filled + '  divide_word(a = a[0..n], by = (seed >> 3) | 1, quotient = stack([u64; 128])[0..n])' }],
].filter(k => !only.length || only.includes(k[1]));

// The line behind the block that begins in the line [i] of [lines].
function end(lines, i) {
  for (let depth = 0, seen = false; i < lines.length; i++) {
    for (const c of lines[i].replace(/"(\\.|[^"])*"/g, '').replace(/'(\\.|[^'])'/g, '').replace(/\/\/.*/, '')) { if (c == '{') { depth++; seen = true; } if (c == '}') depth--; }
    if (seen && depth <= 0) return i + 1;
  }
}

const work = path.join(root, 'out/measuring/lengths'), tree = path.join(work, 'tree');
fs.rmSync(work, { recursive: true, force: true }); fs.mkdirSync(tree, { recursive: true });
fs.cpSync(path.join(root, 'src'), path.join(tree, 'src'), { recursive: true });
for (const [file, name, calls] of kinds) {
  const at = path.join(tree, 'src/std', file), lines = fs.readFileSync(at, 'utf8').split('\n'), own = name.split('.')[1];
  let i = end(lines, lines.findIndex(l => new RegExp(`^export (positional )?fn ${own}\\(`).test(l)));
  // Its workloads go: a row is one length and one kind.
  for (;;) { let j = i; while (/^\s*$|^\/\/ /.test(lines[j])) j++; if (!/^(property|example|workload)\b/.test(lines[j])) break; const past = end(lines, j); if (/^workload/.test(lines[j])) lines.splice(j, past - j); else i = past; }
  const blocks = []; for (const kind in calls) for (const [least, last] of lengths) {
    // One length comes out of a table, so that the compiler does not know it.
    const drawn = least < last, n = drawn ? '' : `  let n = min(stack([${least}u32, ${least}])[which], ${most})\n`;
    blocks.push(`workload ${kind}_${least}_${last}(seed: u64, ${drawn ? `n: u32 in ${least}..=${last}` : 'which: u32 in 0..2'}) {`, ...(n + calls[kind]).split('\n'), '}');
  }
  lines.splice(i, 0, '', ...blocks);
  if (!lines.some(l => l.startsWith('fn draw_words('))) lines.push('', 'fn draw_words(to: &[u64], seed: u64) {', '  for i in 0..length(to) { to[i] = wrap(wrap(seed + i) * 0x9E3779B97F4A7C15) }', '}');
  fs.writeFileSync(at, lines.join('\n').replace(/\n+$/, '\n') + '\n');
}
const rows = {};
for (let run = 0; run < runs; run++) for (const [, name] of kinds) for (const k of run % 2 ? [1, 0] : [0, 1]) {
  const made = spawnSync(compilers[k], ['measure', '--json', '--budget', '1', name, 'src/std'], { cwd: tree, encoding: 'utf8', maxBuffer: 1 << 28 });
  if (made.status) { console.log(name, 'by', words[k] ?? compilers[k], made.stderr.slice(0, 600)); process.exit(1); }
  for (const l of made.stdout.split('\n').filter(l => l[0] == '{')) { const j = JSON.parse(l), row = rows[j.name] ??= [{}, {}];
    for (const way of ['alone', 'waiting']) { const s = j.sides[0][way]; if (s?.middle != null) row[k][way] = Math.min(row[k][way] ?? Infinity, s.middle - s.empty); } }
}
const told = x => (x == null ? '-' : x.toFixed(1)).padStart(8);
console.log('ticks a call, the empty loop taken off, least of', runs, 'runs'.padEnd(12), 'alone: old     new   waiting: old     new');
for (const name in rows) { const [module, kind] = [name.split(' ')[0], name.split(' ').pop()]; const [, what, least, last] = /^(.*)_(\d+)_(\d+)$/.exec(kind);
  console.log(`${module} ${what}`.padEnd(38), (least == last ? least : `${least} to ${last}`).padEnd(10), told(rows[name][0].alone), told(rows[name][1].alone), '     ', told(rows[name][0].waiting), told(rows[name][1].waiting)); }
