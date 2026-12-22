"""led.py <puckc.dll> <files to change> -- <paths to check> [-- <paths to check>]...
Writes `x.f(b)` for `Module.f(a = &x, b = b)` wherever `f` takes first a struct or an enum of the module that declares `f`,
asks `puckc check`, and puts back what it refuses, until nothing is refused. The files must check before. Run `puckc format` afterwards.
Functions are looked up in the files to change and in the paths to check."""
import bisect, concurrent.futures as cf, glob, io, os, re, subprocess, sys
puckc, *rest = sys.argv[1:]
groups = [[]]
for a in rest:
    if a == '--': groups.append([])
    else: groups[-1].append(a)
files, checks = groups[0], groups[1:]

def read(f): return io.open(f, encoding='utf-8', newline='').read()
def blank(s):
    """The text with strings, characters and comments as spaces, each where it was."""
    return re.sub(r'//[^\n]*|"(?:\\.|[^"\\\n])*"|\'(?:\\.|[^\'\\\n])*\'', lambda m: ' ' * len(m[0]) if m[0][0] == '/' else m[0][0] + '_' * (len(m[0]) - 2) + m[0][-1], s)
def close(s, at):
    d = 0
    for i in range(at, len(s)):
        if s[i] in '([{': d += 1
        elif s[i] in ')]}':
            d -= 1
            if d == 0: return i
    return -1
def parts(s, a, b):
    """The arguments between two parentheses, each without the spaces around it."""
    d, at, out = 0, a, []
    for i in range(a, b + 1):
        if i == b or (s[i] == ',' and d == 0):
            p, q = at, i
            while p < q and s[p].isspace(): p += 1
            while q > p and s[q - 1].isspace(): q -= 1
            if p < q: out.append((p, q))
            at = i + 1
        elif s[i] in '([{': d += 1
        elif s[i] in ')]}': d -= 1
    return out
def modules(s):
    at = [(m.start(), m[1]) for m in re.finditer(r'(?m)^(?:raw )?module (\w+)', s)]
    return [(name, a, at[i + 1][0] if i + 1 < len(at) else len(s)) for i, (a, name) in enumerate(at)]

takes = {}  # (module, function): (name of the first parameter, whether its arguments have no names)
every = set(files) | {g for p in (p for c in checks for p in c) for g in (glob.glob(p + '/**/*.puck', recursive=True) if os.path.isdir(p) else [p])}
for f in every:
    s = blank(read(f))
    for name, a, b in modules(s):
        body = s[a:b]
        own = set(re.findall(r'(?m)^(?:export |positional |raw )*(?:struct|enum|flags) (\w+)', body)) | {'State'}
        for m in re.finditer(r'(?m)^((?:export |positional |raw )*)fn (\w+)\(\s*(\w+): &?(\w+)(?=[\s,)(])', body):
            if m[4] in own: takes[name, m[2]] = m[3], 'positional' in m[1]

def path(s, a, b):
    """Whether a name with its members, elements and calls is all that stands here."""
    m = re.compile(r'[A-Za-z_]\w*').match(s, a, b)
    if not m or m[0] in ('if', 'not', 'match', 'stack', 'none', 'true', 'false'): return False
    i = m.end()
    while i < b:
        if s[i] in '([':
            i = close(s, i) + 1
            if i == 0: return False
        elif m := re.compile(r'\.[a-z_]\w*').match(s, i, b): i = m.end()
        else: return False
    return i == b
def turned(s):
    """The changes of a file, each with its edits: where from, where to, and what stands there then."""
    b, out = blank(s), []
    for module, start, end in modules(b):
        for m in re.compile(r'(?<![\w.`])(?:([A-Z]\w*)\.)?([a-z_]\w*)\(').finditer(b, start, end):
            known = takes.get((m[1] or module, m[2]))
            if not known or re.search(r'\b(fn|script|workload|extern)\s+$', b[:m.start()][-40:]): continue
            shut = close(b, m.end() - 1)
            given = parts(b, m.end(), shut)
            if not given: continue
            p, q = given[0]
            if not known[1]:
                n = re.compile(re.escape(known[0]) + r'\s*=\s*').match(b, p, q)
                if not n: continue
                p = n.end()
            if b[p] == '&': p += 1
            if not path(b, p, q) or '//' in s[m.start():p]: continue
            edits = [(m.start(), p, '')]
            if len(given) == 1: edits.append((q, shut, f'.{m[2]}('))
            else:
                r, t = given[1]
                n = re.compile(r'\w+\s*=\s*(?!=)').match(b, r, t) if len(given) == 2 and not known[1] else None
                edits.append((q, n.end() if n else r, f'.{m[2]}('))
            if s[edits[1][0]:edits[1][1]].find('//') < 0: out.append(edits)
    return out

old = {f: read(f) for f in files}
kept = {f: turned(old[f]) for f in files}
kept = {f: k for f, k in kept.items() if k}
tried = sum(len(k) for k in kept.values())
lines = {}
def write(f):
    """The file with the changes that are kept, and for each the lines on which it stands then."""
    s, new, at, stand = old[f], [], 0, [[] for _ in kept[f]]
    size = 0
    for a, b, text, i in sorted((a, b, text, i) for i, k in enumerate(kept[f]) for a, b, text in k):
        new.append(s[at:a]); size += a - at
        stand[i].append(size)
        new.append(text); size += len(text); at = b
    new = ''.join(new) + s[at:]
    ends = [m.start() for m in re.finditer('\n', new)]
    lines[f] = [(bisect.bisect_left(ends, min(p)), bisect.bisect_left(ends, max(p))) for p in stand]
    io.open(f, 'w', encoding='utf-8', newline='').write(new)
    return new.split('\n')
def ask(paths):
    r = subprocess.run(['dotnet', puckc, 'check', *paths], capture_output=True, text=True, encoding='utf-8', errors='replace')
    return r.returncode, r.stdout + r.stderr
for c in checks:
    code, said = ask(c)
    if code: sys.exit(f'Nothing is changed, since these do not check as they are: {" ".join(c)}\n{said[:600]}')
text = {f: write(f) for f in kept}
why = {}
for round in range(60):
    with cf.ThreadPoolExecutor(2) as pool: answers = list(pool.map(ask, checks))
    if all(c == 0 for c, _ in answers): break
    off, strange = {}, []
    for code, said in answers:
        if code == 0: continue
        for m in re.finditer(r'(?m)^(\S+\.puck):(\d+):\d+: error (\w+): (.*)', said):
            f = next((f for f in text if f.replace('\\', '/').endswith(m[1].replace('\\', '/').lstrip('./'))), None); n = int(m[2]) - 1
            if f is None: strange.append(m[0]); continue
            near = [i for i, (a, b) in enumerate(lines[f]) if a <= n <= b]
            if not near:  # a line that only lost what a changed one said: the whole declaration goes back
                a = n
                while a > 0 and not re.match(r'(export |positional |raw )*(fn|tick|begin|property|example|workload|script)\b', text[f][a]): a -= 1
                b = n
                while b < len(text[f]) - 1 and not text[f][b].startswith('}'): b += 1
                near = [i for i, (p, q) in enumerate(lines[f]) if a <= p <= b] or list(range(len(lines[f])))
            for i in near:
                if i not in off.setdefault(f, set()): why.setdefault(m[3], []).append(f'{m[1]}:{m[2]}: {m[4]}')
                off[f].add(i)
    if not any(off.values()):
        print('stuck:', strange[:5], [s[-400:] for c, s in answers if c][:1]); break
    for f, k in off.items():
        kept[f] = [e for i, e in enumerate(kept[f]) if i not in k]
        text[f] = write(f)
print(f'{sum(len(k) for k in kept.values())} of {tried} calls stand after their value, {round + 1} rounds')
for f in sorted(kept, key=lambda f: -len(kept[f])):
    if kept[f]: print(f'  {len(kept[f]):4} {f}')
for code, said in sorted(why.items(), key=lambda w: -len(w[1])): print(f'put back for {code}: {len(said)}', *said[:3], sep='\n    ')
