// What makes a comparison count: a check that came to its end, and every text compared as it is.

// What says beside the messages of a check that it did not do all of its work.
const cut = /puckc bug|out of memory|not tried as machine code| end, for want of |not held as ARM64 code|not run both ways| ran both ways for some of |not judged whole for memory/;

// What `check` says of functions that it did not judge only since they call into a module with mistakes, which is what a
// wrong program gets and no check that stopped. It has two forms: the count with its one reason, and the line that
// names the modules with the mistakes (`Sourcing.unjudged_words` and `Sourcing.tell_unjudged`).
const left_for_mistakes = /^\d+ functions? (was|were) not judged whole for memory: .*\(\d+ called into a module with mistakes\)\.|^puckc: \d+ functions? (was|were) not judged whole for memory: .*, since there are mistakes in /;

/// Why the run `{ error, stdout, stderr }` of `check --json`, as `execFile` gives it, did not come to its end, or `null`
/// where it did. To find mistakes is an end.
function unended({ error, stdout, stderr }) {
  if (error && (error.killed || error.signal || typeof error.code !== 'number')) return `the check was cut: ${error.signal ?? error.code ?? error.message}`;
  const code = error ? error.code : 0;
  const said = `${stdout}\n${stderr}`;
  const lines = said.split(/\r?\n/);
  const beside = lines.filter(line => !line.startsWith('{"code"')).join('\n').trim();
  if (code !== 0 && code !== 1) return `the check ended with ${code}: ${beside}`;
  if (cut.test(beside.split('\n').filter(line => !left_for_mistakes.test(line)).join('\n'))) return `the check did not do all of its work: ${beside}`;
  let mistakes = 0;
  for (const line of lines) {
    if (!line.startsWith('{"code"')) continue;
    try { if (JSON.parse(line).severity === 'error') mistakes++; } catch { return `a message of the check is cut: ${line}`; }
  }
  if (code === 1 && !mistakes) return `the check failed and names no mistake: ${beside || 'it said nothing'}`;
  if (code === 0 && mistakes) return `the check names ${mistakes} mistakes and ended as if there were none`;
  return null;
}

// What the editor and the command say of a file, a line for each message.
const lined = diagnostics => diagnostics.filter(x => x.code !== 'X004' && x.code !== 'X011').map(x => `${x.range.start.line + 1}:${x.range.start.character + 1}-${x.range.end.line + 1}:${x.range.end.character + 1} ${x.code} ${x.message.split('\n')[0]}`);

/// The files of which the editor shows something else than the check, or has not yet shown the newest text. `want` has
/// the lines of the check by file, `shown` what was published last by file, `open` the version of each open file.
function differences(want, shown, open) {
  const wrong = [];
  for (const name of new Set([...want.keys(), ...shown.keys()])) {
    const lines = want.get(name) ?? [];
    const one = shown.get(name);
    const have = lined(one?.diagnostics ?? []);
    const is_old = open.has(name) && one?.version !== open.get(name);
    if (!is_old && [...have].sort().join('\n') === [...lines].sort().join('\n')) continue;
    wrong.push(`${name}${is_old ? ' (an old text)' : ''}\n    shown: ${have.join('\n           ') || 'nothing'}\n    check: ${lines.join('\n           ') || 'nothing'}`);
  }
  return wrong;
}

// What an editor or `check --json` says of one place in a file, as one line.
const keyed = (file, line, character, code, problem) => `${file}:${line}:${character} ${code} ${problem}`;

/// The remarks in what `check --json` printed, as [keyed] has them. `read` gives the bytes of the file that a message
/// names, by that name, and `named` the name that the file has in the key.
function remarks_of_check(printed, read, named = name => name) {
  const all = [];
  for (const line of printed.split(/\r?\n/)) {
    if (!line.startsWith('{"code"')) continue;
    let one;
    try { one = JSON.parse(line); } catch { continue; }  // a cut line confirms nothing
    if (one.severity !== 'info') continue;
    const front = read(one.path).subarray(0, one.start).toString().split('\n');
    all.push(keyed(named(one.path), front.length, front.at(-1).length + 1, one.code, one.problem));
  }
  return all;
}

/// Of what an editor `shown` of right sources (`{ file, severity, line, character, code, problem }`), all that is wrong:
/// whatever is not a remark, and each remark that no check in `said` (a set of [keyed] lines) says too.
const unsaid = (shown, said) => shown.filter(x => x.severity !== 3 || !said.has(keyed(x.file, x.line, x.character, x.code, x.problem)));

/// What is wrong with the answer to a completion where `name` stands, or `null`. The protocol allows no answer at all,
/// a list and a plain array.
function not_offered(answer, name) {
  const items = Array.isArray(answer) ? answer : answer?.items;
  if (!items) return 'no completion at all';
  return items.some(one => one.label === name || one.label === `${name} = `) ? null : 'is not offered';
}

// The most servers that a test has side by side.
const servers_at_once = 2;

/// Does `work(item, place)` for each of `items`, no more than `at_once` of them side by side. After one fails no other
/// begins, and the failure is told once all that had begun have ended: what they run holds their folder till then.
async function pooled(items, at_once, work) {
  let next = 0;
  let failed = null;
  const some = async () => {
    while (!failed && next < items.length) {
      const nth = next++;
      try { await work(items[nth], nth); } catch (error) { failed ??= { error }; }
    }
  };
  await Promise.all(Array.from({ length: at_once }, some));
  if (failed) throw failed.error;
}

module.exports = { unended, differences, remarks_of_check, unsaid, not_offered, servers_at_once, pooled };
