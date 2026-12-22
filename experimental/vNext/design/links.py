"""links.py <puckc.dll>, run in the folder with `src`, `worlds` and `cases`.
Writes `[name]` for each `name` in backticks in their comments, and `[Module]` for the path of a module's file, asks `puckc check` of every
program, and puts back what it refuses, until nothing is refused. The files must check before. Run `puckc format src worlds cases` afterwards."""
import collections, concurrent.futures as cf, glob, io, json, os, re, subprocess, sys
puckc = sys.argv[1]
node = 'src/stub/gates.puck src/stub/faults.puck src/stub/cas.puck src/stub/http.puck src/stub/records.puck src/stub/terminal.puck'
checks = [c.split() for c in ('src/node src/std src/os src/gpu', 'src/compiler src/std', f'src/selector src/std {node} src/stub/win', '--each cases')]
checks += [[*sorted(glob.glob('src/stub/*.puck')), f'src/stub/{os_}', 'src/stub/test-root', 'src/std'] for os_ in ('win', 'linux')]
checks += [[w, 'src/std'] for w in sorted(glob.glob('worlds/*')) if os.path.isdir(w)]
files = sorted(f.replace('\\', '/') for d in ('src', 'worlds', 'cases') for f in glob.glob(d + '/**/*.puck', recursive=True))
old = {f: io.open(f, encoding='utf-8', newline='').read() for f in files}

declared = collections.defaultdict(list)  # the files that declare a module
for f in files:
    if not f.startswith('cases/'):
        for name in re.findall(r'(?m)^(?:raw )?(?:module|interface) (\w+)', old[f]): declared[name].append(f)
def module(path):
    """The module that a file declares alone, if no other declares one of that name."""
    of = [m for m, fs in declared.items() if any(f == path or f.endswith('/' + path) for f in fs)]
    return of[0] if len(of) == 1 and len(declared[of[0]]) == 1 else None

comments = re.compile(r'"(?:\\.|[^"\\\n])*"|\'(?:\\.|[^\'\\\n])*\'|(//[^\n]*(?:\n[ \t]*//[^\n]*)*)')
code = re.compile(r'///    .*|// says [A-Z][0-9]{3}\b.*|(?P<md>\[`[^`\n]*`\]\()|(?P<file>(?P<tick>`?)(?<![\w/.-])(?P<path>(?:[\w-]+/)*[\w-]+\.puck)(?P<line>(?::\d+)?)(?P=tick)(?![\w/:]))|`(?P<name>(?:[^`\n]|\n[ \t]*//)*)`(?P<call>\(?)')
one = re.compile(r'[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*')
never = re.compile(r'true|false|none|if|else|for|in|while|match|return|let|var|fn|struct|enum|const|import|export|wrap|sat|bool|ptr|(?:[iu](?:8|16|32|64|128|256)|(?:float|fixed|unit)(?:32|64))(?:x[234N])?')
kept, names, paths, wrong = {}, 0, 0, collections.Counter()
for f in files:
    kept[f] = []
    for run in comments.finditer(old[f]):
        for m in code.finditer(run[1] or ''):
            at = run.start(1) + m.start()
            if m['file']:
                paths += 1
                if (to := module(m['path'])) and not m['line'] and f not in declared[to]: kept[f].append((at, at + len(m[0]), f'[{to}]'))
                else: wrong['a file that is no module of its own here'] += 1
            elif m['name'] and one.fullmatch(m['name']):
                names += 1
                if m['call'] or never.fullmatch(m['name']): wrong['a word of the language'] += 1
                else: kept[f].append((at, at + len(m[0]), f'[{m["name"]}]'))
tried = sum(map(len, kept.values()))

def write(f):
    """The file with the changes that are kept, and where the name in each stands then, as a line and a column."""
    s, new, at, stand = old[f], '', 0, {}
    for i, (a, b, text) in enumerate(kept[f]):
        new += s[at:a]
        stand[new.count('\n') + 1, len(new) - new.rfind('\n') + 1] = i
        new += text; at = b
    io.open(f, 'w', encoding='utf-8', newline='').write(new + s[at:])
    return stand
def ask(paths):
    r = subprocess.run(['dotnet', puckc, 'check', *([] if '--each' in paths else ['--json']), *paths], capture_output=True, text=True, encoding='utf-8', errors='replace')
    said = r.stdout + r.stderr
    found = [(e.get('path', d['path']), e['line'], e['column'], d['code'], d['problem']) for d in map(json.loads, re.findall(r'(?m)^\{.*\}$', said)) for e in [d, *d.get('also', [])]]
    found += [(p, int(l), int(c), e, t) for p, l, c, e, t in re.findall(r'(?m)^ *(\S+\.puck):(\d+):(\d+): error (\w+): (.*)', said)]
    return r.returncode, found, said
for c, (failed, _, said) in zip(checks, map(ask, checks)):
    if failed: sys.exit(f'Nothing is changed, since these do not check as they are: {" ".join(c)}\n{said[:600]}')
stand = {f: write(f) for f in files if kept[f]}
back = collections.defaultdict(list)
for round in range(200):
    with cf.ThreadPoolExecutor(3) as pool: answers = list(pool.map(ask, checks))
    if not any(failed for failed, _, _ in answers): break
    off, strange = collections.defaultdict(set), []
    for paths_, (failed, found, said) in zip(checks, answers):
        for path, line, column, error, problem in found:
            # Paths are told from the folder that the files of the program have in common.
            places = [(f, stand[f][line, column]) for f in stand if (f == path or f.endswith('/' + path)) and (line, column) in stand[f]]
            if error != 'D002' or not places: strange.append(f'{path}:{line}:{column}: {error}: {problem}')
            for f, i in places: off[f].add(i)
        if failed and not found: strange.append(said[-600:])
    if not off:
        print('stuck:', *strange[:8], sep='\n'); break
    for f, gone in off.items():
        for i in gone: back[kept[f][i][2]].append(f)
        kept[f] = [k for i, k in enumerate(kept[f]) if i not in gone]
        stand[f] = write(f)
    print(f'round {round + 1}: {sum(map(len, off.values()))} put back', flush=True)
left = [k for f in files for k in kept[f]]
print(f'{len(left)} links in {sum(1 for f in files if kept[f])} files, of {names} names in backticks and {paths} paths of files; {sum(1 for f in files for a, b, _ in kept[f] if ".puck" in old[f][a:b])} of them were paths')
for what, n in wrong.most_common(): print(f'{n:5} not tried, {what}')
print(f'{sum(map(len, back.values())):5} put back, since they lead nowhere:')
for name, fs in sorted(back.items(), key=lambda b: -len(b[1])): print(f'  {len(fs):4} {name}  {", ".join(sorted(set(fs))[:3])}{" ..." if len(set(fs)) > 3 else ""}')
