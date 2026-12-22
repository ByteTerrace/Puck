"""Turns the words for which the checker in Puck stops into the variants of `Reasons.Reason`.

    python .claude/lead/scripts/reasons.py [--add] [--tree <checkout>]

On a branch that does not have src/compiler/reasons.puck yet, it reads that file from origin/next or origin/tables, so
fetch first. Run it, commit, merge next, and run it with --add: what the branch says for the first time gets a variant
and a row. Texts without a variant stay as they are and are named; the exit code is 1 then. It can be run again at any
time. A conflict in reasons.puck needs no hands: run it with --add, and the file has the rows of both sides.
"""
import argparse, os, re, subprocess, sys

FILE = 'src/compiler/reasons.puck'
# What said the same as another reason, and which one stands for both.
JOINED = {
    'not proved: a divisor that is not 0': 'not proved: a divisor other than zero',
    'not proved: an enum': 'not proved: an enum to match',
    'not proved: a type for one that is left open': 'not proved: a type for each that is left open',
    'not proved: something that can fail': 'not proved: something before `else` that can fail',
    'not proved: two numbers of one type': 'not proved: operands of one type',
}
CALL = re.compile(r'\b(?:stop|never|unproved|later|Known|Later)\(|\bwhy = ')
ENUM = re.compile(r'(export enum Reason: u16 \{\n)(.*?)(^\}\n)', re.S | re.M)
ROWS = re.compile(r'(const rows: \[Row\] = \[\n)(.*?)(^\]\n)', re.S | re.M)
ROW = re.compile(r'^\s*\(\.(\w+), ("(?:[^"\\]|\\.)*"), (true|false)\)', re.M)


def read(path):
    with open(path, encoding='utf-8', newline='') as f:
        return f.read()


def write(path, text):
    with open(path + '.new', 'w', encoding='utf-8', newline='') as f:
        f.write(text)
    os.replace(path + '.new', path)


def variant(words):
    """The variant for words that have none."""
    name = re.sub(r'^not proved: ', '', words).replace(',', '')
    name = re.sub(r'[^A-Za-z0-9]+', '_', name).strip('_').lower()
    return re.sub(r'^(a|an|the)_', '', name)


def literals(text):
    """The texts in the code as (from, to), and the code with its texts and comments blank."""
    found, bare, i = [], list(text), 0
    for m in re.finditer(r'//[^\n]*|"(?:[^"\\\n]|\\.)*"|\'(?:[^\'\\\n]|\\.)\'', text):
        if m[0][0] == '"':
            found.append(m.span())
        bare[m.start():m.end()] = ' ' * len(m[0])
    return found, ''.join(bare)


def places(text):
    """The texts that are reasons."""
    found, bare = literals(text)
    chosen = set()
    for m in CALL.finditer(bare):
        depth, end = 0, m.end()
        # A call ends with its bracket, and what is assigned with its line or the bracket around it.
        while end < len(bare) and not (m[0] == 'why = ' and bare[end] == '\n'):
            if bare[end] in ')]}' and depth == 0:
                break
            depth += (bare[end] in '([{') - (bare[end] in ')]}')
            end += 1
        for a, b in found:
            if m.end() <= a < end:
                inner = bare[m.end():a]
                level = sum(inner.count(x) for x in '([{') - sum(inner.count(x) for x in ')]}')
                if level == 0 and not re.search(r'[=!]=\s*$', bare[:a][-20:]) and not re.match(r'\s*[=!]=', bare[b:b + 20]):
                    chosen.add((a, b))
    return sorted(chosen)


class Reasons:
    def __init__(self, text):
        self.text = text
        self.names, self.proves, self.numbers = {}, {}, {}
        for m in ROW.finditer(ROWS.search(text)[2]):
            self.names[m[2][1:-1]] = m[1]
        for m in re.finditer(r'^\s*(\w+) = (\d+)', ENUM.search(text)[2], re.M):
            # Of two branches that each took the same number, the second one gets another.
            if m[1] not in self.numbers and int(m[2]) not in self.numbers.values():
                self.numbers[m[1]] = int(m[2])

    def add(self, words):
        name = variant(words)
        if name in self.names.values() or not name or not name[0].isalpha():
            raise SystemExit(f'reasons.py: give "{words}" a variant by hand: `{name}` is taken or no name')
        self.names[words] = name

    def made(self):
        names = sorted(self.names.items(), key=lambda x: (x[1] != 'none', x[1]))
        for _, name in names:
            if name not in self.numbers:
                self.numbers[name] = 0 if name == 'none' else max(self.numbers.values(), default=0) + 1
        enum = ''.join(f'  {name} = {self.numbers[name]}\n' for _, name in names)
        rows = ',\n'.join(f'  (.{name}, "{words}", {str(words.startswith("not proved")).lower()})' for words, name in names)
        text = ENUM.sub(lambda m: m[1] + enum + m[3], self.text)
        return ROWS.sub(lambda m: m[1] + rows + '\n' + m[3], text)


def known(tree):
    path = os.path.join(tree, FILE)
    if os.path.exists(path):
        return Reasons(read(path)), True
    for branch in ('origin/next', 'origin/tables'):
        got = subprocess.run(['git', '-C', tree, 'show', f'{branch}:experimental/vNext/{FILE}'], capture_output=True)
        if got.returncode == 0:
            return Reasons(got.stdout.decode('utf-8')), False
    raise SystemExit(f'reasons.py: no {FILE} here, in origin/next or in origin/tables; run `git fetch`')


def main():
    args = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    args.add_argument('--add', action='store_true', help='give each new text a variant and a row')
    args.add_argument('--tree', default='.', help='the checkout, by default this one')
    args = args.parse_args()
    top = subprocess.run(['git', '-C', args.tree, 'rev-parse', '--show-toplevel'], capture_output=True, text=True, check=True)
    tree = os.path.join(top.stdout.strip(), 'experimental', 'vNext')
    reasons, is_here = known(tree)
    if args.add and not is_here:
        raise SystemExit(f'reasons.py: --add needs {FILE}; run it without, merge next, and then with --add')
    unknown, changed = [], 0
    folder = os.path.join(tree, 'src', 'compiler')
    for file in sorted(os.listdir(folder)):
        path = os.path.join(folder, file)
        if not file.endswith('.puck') or file == 'reasons.puck':
            continue
        old = read(path)
        if not re.search(r'^(import|module) Checking$', old, re.M):
            continue
        parts, at = [], 0
        for a, b in places(old):
            words = JOINED.get(old[a + 1:b - 1], old[a + 1:b - 1])
            if words and words not in reasons.names:
                if not args.add:
                    unknown.append((file, old.count('\n', 0, a) + 1, words))
                    continue
                reasons.add(words)
                print(f'new: .{reasons.names[words]}  "{words}"')
            parts += [old[at:a], '.' + (reasons.names[words] if words else 'none')]
            at = b
            changed += 1
        new = ''.join(parts) + old[at:]
        new = re.sub(r'\bwhy (==|!=) ""', r'why \1 .none', new)
        new = re.sub(r'length\(c\.why\) == 0', 'c.why == .none', new)
        new = re.sub(r'length\(c\.why\) > 0', 'c.why != .none', new)
        new = re.sub(r'c\.names\.text\(what\.at\)', 'what.why', new)
        if file not in ('checker.puck', 'front.puck'):
            new = re.sub(r'\bwhy: \[u8\]( = "")?', lambda m: 'why: Reasons.Reason' + (' = .none' if m[1] else ''), new)
        new = re.sub(r'(struct Later \{[^}\n]*what: )\[u8\]', r'\1Reasons.Reason', new)
        if 'Reasons.' in new and not re.search(r'^import Reasons$', new, re.M):
            before = [m for m in re.finditer(r'^import (\w+)\n', new, re.M) if m[1] < 'Reasons']
            at = before[-1].end() if before else re.search(r'^module \w+\n', new, re.M).end()
            new = new[:at] + 'import Reasons\n' + new[at:]
        if new != old:
            write(path, new)
    if is_here:
        made = reasons.made()
        if made != reasons.text:
            write(os.path.join(tree, FILE), made)
    print(f'{changed} places changed, {len(unknown)} texts without a variant')
    for file, line, words in unknown:
        print(f'  src/compiler/{file}:{line}: "{words}"  (--add makes `.{variant(words)}`)')
    compiler = os.path.join('bootstrap', 'Compiler', 'bin', 'Release', 'net11.0', 'puckc.dll')
    if changed and os.path.exists(os.path.join(tree, compiler)):
        subprocess.run(['dotnet', compiler, 'format', 'src/compiler'], cwd=tree)
    elif changed:
        print('now run `puckc format src/compiler`')
    return 1 if unknown else 0


if __name__ == '__main__':
    sys.exit(main())
