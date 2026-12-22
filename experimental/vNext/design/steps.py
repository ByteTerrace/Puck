"""steps.py <puckc.dll>, run in the folder with `src` and `worlds`. Writes in their files
  `wrap(x += e)` for `x = wrap(x + e)`, and so for `sat` and for `-`, `*` and `/`;
  `let x = stack(T(...))` for `let x = stack(T)` and `x = T(...)` in the next line, and `stack([a, b])` for each element in a line of its own;
  `f(x = a else b)` for `f(x = (a else b))`,
asks `puckc check` of every program, and puts back what it refuses, until nothing is refused. The files must check before.
Run `puckc format src worlds` and `puckc seed` afterwards."""
import bisect, collections, concurrent.futures as cf, glob, io, json, os, re, subprocess, sys
puckc = sys.argv[1]
node = 'src/stub/gates.puck src/stub/faults.puck src/stub/cas.puck src/stub/http.puck src/stub/records.puck src/stub/terminal.puck'
checks = [c.split() for c in ('src/node src/std src/os src/gpu', 'src/compiler src/std', f'src/selector src/std {node} src/stub/win')]
checks += [[*sorted(glob.glob('src/stub/*.puck')), f'src/stub/{os_}', 'src/stub/test-root', 'src/std'] for os_ in ('win', 'linux')]
checks += [[w, 'src/std'] for w in sorted(glob.glob('worlds/*')) if os.path.isdir(w)]
files = sorted(f.replace('\\', '/') for d in ('src', 'worlds') for f in glob.glob(d + '/**/*.puck', recursive=True))
old = {f: io.open(f, encoding='utf-8', newline='').read() for f in files}

def blank(s):
    """The text with strings and characters as lines below, and comments as `#`, each where it was."""
    return re.sub(r'//[^\n]*|"(?:\\.|[^"\\\n])*"|\'(?:\\.|[^\'\\\n])*\'', lambda m: ('#' if m[0][0] == '/' else '_') * len(m[0]), s)
def brackets(b):
    """By where a bracket opens, where it closes, and by each place the bracket around it."""
    shut, around, open_ = {}, [], [-1]
    for i, c in enumerate(b):
        if c in ')]}' and len(open_) > 1: shut[open_.pop()] = i
        around.append(open_[-1])
        if c in '([{': open_.append(i)
    return shut, around

loose = re.compile(r'<<|>>|[-+&|^<>=!,]|\b(?:and|or|not|if|then|else)\b')
place = re.compile(r'[A-Za-z_]\w*(?:\.\w+|\[[^\n]*?\]|\([^\n]*?\))*')
def turned(s):
    """The changes of a file: what each does, and its edits: where from, where to, and what stands there then."""
    b, out = blank(s), []
    shut, around = brackets(b)
    def flat(p, q):
        """What stands between two places in no brackets of its own."""
        return ''.join(c if around[i] == around[p] and c not in ')]}' else ' ' for i, c in enumerate(b[p:q], p))
    def ends(p):
        """Where the value ends that begins at a place, if it is the last thing of its statement."""
        for i in range(p, len(b)):
            if around[i] == around[p] and b[i] == '\n' or i == shut.get(around[p]) or around[i] == around[p] and re.compile(r'\s+else \{').match(b, i): break
        return None if re.compile(r'\s*(?:(?:and|or|then|else(?! \{))\b|[-+*/.<>=&|^%#])').match(b, i) else i if b[i] != '}' else len(b[:i].rstrip())

    for m in re.compile(r'(?<![=!<>+*/-])= (wrap|sat)\(').finditer(b):
        line, end = b.rfind('\n', 0, m.start()) + 1, shut[m.end() - 1]
        p = max(line, around[m.start()] + 1)
        while b[p] == ' ': p += 1
        x = s[p:m.start()].rstrip()
        if b[around[m.start()]] != '{' or not place.fullmatch(b, p, p + len(x)) or not re.compile(r' *(?:\n|\}|else \{)').match(b, end + 1): continue
        first = re.compile(r'\s*').match(b, m.end()).end()
        sign = re.compile(r'\s*([-+*/])\s+').match(b, first + len(x))
        if not s.startswith(x, first) or not sign or '#' in b[p:end]: continue
        e, last = sign.end(), len(b[:end].rstrip())
        if loose.search(flat(e, last)) or sign[1] in '*/' and re.search(r'[*/%]', flat(e, last)): continue
        edits = [(p, e, f'{m[1]}({x} {sign[1]}= ')]
        if b[e] == '(' and shut[e] == last - 1 and ',' not in (within := flat(e + 1, last - 1)) and ('else' not in within or within.lstrip().startswith('if ')):
            edits += [(e, e + 1, ''), (last - 1, last, '')]
        out.append((m[1], edits))

    for m in re.compile(r'let (\w+)(?:: [^=\n]*)? = stack\(').finditer(b):
        x, a, end = m[1], m.end(), shut[m.end() - 1]
        type_ = s[a:end]
        if table := re.fullmatch(r'\[([^;\[\]]+); (\d+)\]', type_):
            edits, at = [], end + 1
            for n in range(int(table[2])):
                write = re.compile(rf'\n *{x}\[{n}\] = ').match(b, at)
                if not write or not (stop := ends(write.end())) or b[stop] != '\n' or re.search(rf'\b{x}\b|#', b[write.end():stop]) or re.search(r'\belse\b', flat(write.end(), stop)): break
                edits.append((at if n else a, write.end(), ', ' if n else '['))
                at = stop
            else:
                if not edits: continue
                # A bare number is an `i32` or a `fixed64` where the list alone says the type.
                if re.fullmatch(r'-?\d[\w.]*', first := s[edits[0][1]:].split('\n', 1)[0]) and table[1] != 'i32': edits.append((edits[0][1] + len(first),) * 2 + (table[1],))
                # While it is tried the name says the type, so that a list of another type is refused also where only its address is taken.
                if ':' not in m[0]: edits.append((m.end(1), m.end(1), f': &[{table[1]}]', 'tried'))
                out.append(('list', edits + [(at, at, '])')]))
        elif type_ != 'State' and (write := re.compile(rf'\n *{x} = ').match(b, end + 1)):
            v = write.end()
            stop = ends(v)
            if not stop or not (b.startswith(type_ + '(', v) or place.fullmatch(b, v, stop)) or re.search(rf'\b{x}\b|#', b[v:stop]): continue
            out.append(('struct', [(end + 1, stop, '')] if b[v:stop] == type_ + '()' else [(a, v, ''), (stop, stop, ')')]))

    for i, end in shut.items():
        if b[i] != '(' or around[i] < 0 or b[around[i]] != '(' or not re.match(r'[\w)\]]', b[around[i] - 1]): continue
        within = flat(i + 1, end)
        if not re.search(r'[(,]\s*(?:\w+ = )?$', b[:i][-80:]) or not re.compile(r'\s*[,)]').match(b, end + 1): continue
        if re.search(r'\belse\b', within) and ',' not in within and not within.lstrip().startswith('if '): out.append(('else', [(i, i + 1, ''), (end, end + 1, '')]))
    return out

kept = {f: turned(old[f]) for f in files}
kept = {f: k for f, k in kept.items() if k}
tried = collections.Counter(what for k in kept.values() for what, _ in k)
stand, text = {}, {}
def write(f, tries=True):
    """Writes the file with the changes that are kept, and notes the lines on which each stands then."""
    s, new, at, size, places = old[f], [], 0, 0, [[] for _ in kept[f]]
    for a, b, i, _, now in sorted((*edit[:2], i, nth, edit[2]) for i, (_, edits) in enumerate(kept[f]) for nth, edit in enumerate(edits) if tries or len(edit) == 3):
        new += [s[at:a], now]
        places[i] += [size + a - at, size + a - at + len(now)]
        size += a - at + len(now); at = b
    text[f] = ''.join(new) + s[at:]
    lines = [m.start() for m in re.finditer('\n', text[f])]
    stand[f] = [(bisect.bisect_left(lines, min(p)) + 1, bisect.bisect_left(lines, max(p)) + 1) for p in places]
    io.open(f, 'w', encoding='utf-8', newline='').write(text[f])
def ask(paths):
    r = subprocess.run(['dotnet', puckc, 'check', '--json', *paths], capture_output=True, text=True, encoding='utf-8', errors='replace')
    said = r.stdout + r.stderr
    return r.returncode, [(e.get('path', d['path']), e['line'], d['code'], d['problem']) for d in map(json.loads, re.findall(r'(?m)^\{.*\}$', said)) for e in [d, *d.get('also', [])]], said
for c, (failed, _, said) in zip(checks, map(ask, checks)):
    if failed: sys.exit(f'Nothing is changed, since these do not check as they are: {" ".join(c)}\n{said[:600]}')
for f in kept: write(f)
back = []
for round in range(100):
    with cf.ThreadPoolExecutor(3) as pool: answers = list(pool.map(ask, checks))
    if not any(failed for failed, _, _ in answers): break
    off, strange = collections.defaultdict(set), []
    for failed, found, said in answers:
        for path, line, code, problem in found:
            # Paths are told from the folder that the files of the program have in common.
            f = next((f for f in kept if f == path or f.endswith('/' + path)), None)
            near = [i for i, (a, b) in enumerate(stand.get(f, [])) if a <= line <= b]
            if f and not near:  # What a changed line said is missing in another: all of the declaration goes back.
                begins = [n for n, l in enumerate(text[f].split('\n'), 1) if re.match(r'[a-z]', l)]
                a = max((n for n in begins if n <= line), default=0)
                b = min((n for n in begins if n > line), default=1 << 30)
                near = [i for i, (p, _) in enumerate(stand[f]) if a <= p < b]
            if not near: strange.append(f'{path}:{line}: {code}: {problem}')
            for i in near:
                if i not in off[f]: back.append(f'{kept[f][i][0]}: {f}:{line}: {code}: {problem}')
                off[f].add(i)
        if failed and not found: strange.append(said[-600:])
    if not any(off.values()):
        print('stuck:', *strange[:8], sep='\n'); break
    for f, gone in off.items():
        if not gone: continue
        kept[f] = [k for i, k in enumerate(kept[f]) if i not in gone]
        write(f)
    print(f'round {round + 1}: {sum(map(len, off.values()))} put back', flush=True)
for f in kept: write(f, False)
for c, (failed, _, said) in zip(checks, map(ask, checks)):
    if failed: print(f'refused at last: {" ".join(c)}\n{said[:600]}')
left = collections.Counter(what for k in kept.values() for what, _ in k)
for what, n in tried.most_common(): print(f'{what:7} {left[what]:4} of {n} written shorter')
print(f'in {sum(1 for k in kept.values() if k)} files; put back:', *back, sep='\n  ')
