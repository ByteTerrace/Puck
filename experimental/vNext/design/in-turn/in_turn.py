"""Times functions of std/maths/bigintegers.puck against trial versions of them, in turn in one program. Windows only.

    python design/in-turn/in_turn.py <folder> <functions> <trial.puck>... [--run]

A trial is a copy of bigintegers.puck with a module name and a file name of its own, such as `module BigTrial` in
bigtrial.puck. Every `BigIntegers.` in it has to become `BigTrial.` too. To time an older version, take it from git the
same way; an old module may lack a function or give it other parameters. <functions> are names from CALLS, with commas
between them. The program goes into <folder>, which has to be new or a folder that this script made before.

Without --run the program is only linked. With it, the program runs twice, and each line shows a size, then for each
version the median, the least time in ns and the median's ratio to BigIntegers. DIFFERS marks a version that gave
another answer than BigIntegers did. Believe a ratio only if the PC is idle and both runs agree on it.

Build puckc first: dotnet build bootstrap/Compiler -c Release
"""
import pathlib, re, shutil, statistics, subprocess, sys

ROOT = pathlib.Path(__file__).resolve().parents[2]
PUCKC = ROOT / "bootstrap/Compiler/bin/Release/net11.0/puckc.dll"
MARK = "made by in_turn.py"
ROUNDS = 25
# Words of the operands and words of `out`. 97 of 100 calls in the compiler have operands of one or two words.
SIZES = [(1, 2), (1, 10), (2, 4), (2, 10), (3, 6), (4, 8), (5, 10), (8, 16), (11, 22), (16, 32), (32, 64), (64, 128), (100, 200), (128, 256)]
# What a turn calls, as a condition. `n` and `m` are the two sizes.
CALLS = {
    "add": "{M}.add(a = a[0..n], b = b[0..n], out = &out[0..m])",
    "subtract": "{M}.subtract(a = a[0..n], b = b[0..n], out = &out[0..m])",
    "multiply": "{M}.multiply(a = a[0..n], b = b[0..n], out = &out[0..m])",
    "multiply_add": "{M}.multiply_add(a = a[0..n], by = 1000003, plus = 7, out = &out[0..m])",
    "compare": "({M}.compare(a = a[0..n], b = a[0..n]) else 1) == 0",
    "divide_word": "({M}.divide_word(a = a[0..n], by = 10000000000000000019, quotient = &out[0..n]) else 0) != 1",
    "shift_left": "{M}.shift_left(a = a[0..n], by = 65, out = &out[0..m])",
    "shift_right": "{M}.shift_right(a = a[0..n], by = 65, out = &out[0..n])",
}


def program(modules, functions):
    runs, choice = [], []
    for f, function in enumerate(functions):
        for i, module in enumerate(modules):
            runs.append(f"""fn {function}_{i}(r: &Operands, n: u64 in 1..=256, m: u64 in 1..=256, times: u32) -> u64 {{
  let a = &r.a
  let b = &r.b
  let out = &r.out
  var sum: u64 = 0
  for i in 0..times {{
    a[0] = u64(i) | 1
    if {CALLS[function].replace("{M}", module)} {{ wrap(sum += out[0]) }}
    wrap(sum += out[n - 1])
  }}
  return sum
}}
""")
            choice.append(f"  if which == {f * len(modules) + i} {{ return {function}_{i}(r = &r, n = n, m = m, times = times) }}\n")
    imports = "".join(f"import {m}\n" for m in modules)
    return f"""// {MARK}
raw module InTurn takes Bytes, Faults, Gates, Os
import Os
{imports}import Trials

const sizes: [u64; {len(SIZES)}] = {[n * 1000 + m for n, m in SIZES]}

struct Operands {{ a: [u64; 256] b: [u64; 256] out: [u64; 256] }}

fn say(n: u64) {{
  let text = stack([u8; 21])
  var at: u64 in 0..=20 = 20
  text[20] = 32
  var left = n
  for _ in 0..20 {{
    if at == 0 {{ break }}
    at -= 1
    text[at] = u8(48 + left % 10)
    left /= 10
    if left == 0 {{ break }}
  }}
  let _ = Os.out(text = text[at..21])
}}

{"".join(runs)}fn any(which: u32, r: &Operands, n: u64 in 1..=256, m: u64 in 1..=256, times: u32) -> u64 {{
{"".join(choice)}  return 0
}}

entry(start: ptr) -> u32 {{
  let held = stack([Operands; 1])
  let r = &held[0]
  for i in 0..256 {{
    r.a[i] = Trials.splitmix64(seed = 1, index = i) | (1 << 63)
    r.b[i] = Trials.splitmix64(seed = 2, index = i) | (1 << 63)
  }}
  for function in 0..{len(functions)}u32 {{
    for size in sizes {{
      let n = size / 1000
      let m = size % 1000
      if n == 0 or n > 256 or m == 0 or m > 256 {{ continue }}
      let first = function * {len(modules)}
      let t = Os.now_ns()
      let sum = any(which = first, r = &r, n = n, m = m, times = 40)
      let spent = max(wrap(Os.now_ns() - t), 1)
      let times = u32(clamp(40 * 400000 / spent, 3, 1 << 20))
      for round in 0..{ROUNDS} {{
        for k in 0..{len(modules)}u32 {{
          let version = (k + round) % {len(modules)}
          let a = Os.now_ns()
          let _ = any(which = first + version, r = &r, n = n, m = m, times = times)
          let b = Os.now_ns()
          let same = any(which = first + version, r = &r, n = n, m = m, times = 40) == sum
          say(n = function)
          say(n = size)
          say(n = version)
          say(n = if same then 0 else 1)
          say(n = wrap(wrap(b - a) * 1000) / times)
          let _ = Os.out(text = "\\n")
        }}
      }}
    }}
  }}
  return 0
}}
"""


def show(text, modules, functions):
    cells, differs = {}, set()
    for line in text.splitlines():
        function, size, version, other, ps = map(int, line.split())
        cells.setdefault((function, size), {}).setdefault(version, []).append(ps / 1000)
        if other:
            differs.add((function, size, version))
    print(f"{'':26}" + "".join(f"{m:>32}" for m in modules))
    for (function, size), row in cells.items():
        line = f"{functions[function]:14}{size // 1000:4} -> {size % 1000:3} "
        for version in sorted(row):
            middle = statistics.median(row[version])
            mark = " DIFFERS" if (function, size, version) in differs else ""
            line += f"{f'{middle:.1f} (least {min(row[version]):.1f}) {middle / statistics.median(row[0]):.2f}{mark}':>32}"
        print(line)


def main():
    given = [a for a in sys.argv[1:] if a != "--run"]
    if len(given) < 3:
        sys.exit(__doc__)
    folder, functions, trials = pathlib.Path(given[0]).resolve(), given[1].split(","), [pathlib.Path(t) for t in given[2:]]
    unknown = [f for f in functions if f not in CALLS]
    if unknown:
        sys.exit(f"No call for {', '.join(unknown)}; CALLS has {', '.join(CALLS)}.")
    source = folder / "inturn.puck"
    if folder.exists() and any(folder.iterdir()) and not (source.exists() and MARK in source.read_text(encoding="utf-8")):
        sys.exit(f"{folder} holds something else; name a new folder.")
    folder.mkdir(parents=True, exist_ok=True)
    modules = ["BigIntegers"]
    for trial in trials:
        name = re.search(r"^module (\w+)", trial.read_text(encoding="utf-8"), re.M)
        if not name or name[1].lower() != trial.stem or name[1] in modules:
            sys.exit(f"{trial} needs a module name of its own that matches its file name.")
        modules.append(name[1])
        if trial.resolve().parent != folder:
            shutil.copy(trial, folder / trial.name)
    source.write_text(program(modules, functions), encoding="utf-8", newline="\n")
    out = folder / "inturn.exe"
    stubs = [str(ROOT / "src/stub" / s) for s in ("win/os.puck", "faults.puck", "gates.puck")]
    linked = subprocess.run(["dotnet", str(PUCKC), "link", str(folder), *stubs, "--platform", "windows", "--out", str(out)], cwd=ROOT, capture_output=True, text=True, encoding="utf-8")
    if linked.returncode:
        sys.exit(linked.stdout + linked.stderr)
    print(f"linked {out}")
    if "--run" in sys.argv:
        for _ in range(2):
            show(subprocess.run([str(out)], capture_output=True, text=True, check=True).stdout, modules, functions)


if __name__ == "__main__":
    main()
