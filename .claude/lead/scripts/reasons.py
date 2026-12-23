"""Turns the words for which the checker in Puck stops into the variants of `Reasons.Reason`.

    python .claude/lead/scripts/reasons.py [--add] [--tree <checkout>]

On a branch from before the enum: commit, `git merge origin/next`, and with the conflicts still there run it with
--add. It merges each file with conflicts again from its three sides, all with variants, so that only conflicts about
other things are left, which it names. Then `git add` and commit. A text without a variant gets one and a row in
src/compiler/checker/reasons.puck, and a conflict in that file needs no hands either: it gets the rows of both sides.

Without --add it changes only the texts that it knows, names the others, and exits with 1. If the branch does not have
reasons.puck yet, it reads that file from origin/next or origin/tables. It can be run again at any time.
"""
import argparse, os, re, subprocess, sys, tempfile

FILE = 'src/compiler/checker/reasons.puck'
# What said the same as another reason, and which one stands for both.
JOINED = {
    'not proved: a divisor that is not 0': 'not proved: a divisor other than zero',
    'not proved: an enum': 'not proved: an enum to match',
    'not proved: a type for one that is left open': 'not proved: a type for each that is left open',
    'not proved: something that can fail': 'not proved: something before `else` that can fail',
    'not proved: two numbers of one type': 'not proved: operands of one type',
}
# What else the change took, by file, so that a branch from before it comes out as the branches after it.
MOVED = {
    'checking.puck': [
        ('  later = 6      /// Something of another module that the checker cannot do yet, for what [Checking.names] has there.\n',
         '  later = 6      /// What the checker cannot do yet, for [Meaning.why]. It would be a [Meaning.hides].\n'),
        ('export struct Meaning { name: u32 = 0 was: u32 = 0 means: Means = .nothing at: u32 = 0 }\n',
         'export struct Meaning {\n  name: u32 = 0\n  was: u32 = 0\n  means: Means = .nothing\n  at: u32 = 0\n'
         '  hides: Means = .nothing        /// What it is, if it is only there `later`.\n'
         '  why: Reasons.Reason = .none    /// Why it is not there yet.\n}\n'),
        ('  why: [u8]                      /// What stopped the checker, or nothing.\n',
         '  why: Reasons.Reason            /// What stopped the checker, or `none`.\n'),
        ('c.mean(name, .later, c.name(stop.why))', 'c.miss(name, c.meaning(name).means, stop.why)'),
        ('  let why = c.why[0..10] else ""\n  return why == "not proved"\n', '  return Reasons.proves(c.why)\n'),
        ('if what.means == .later then (c.meanings.get(what.was) else what).means else what.means',
         'if what.means == .later then what.hides else what.means'),
        ('export positional fn mean(c: &Checking, name: u32, means: Means, at: u32) {\n  while',
         'export positional fn mean(c: &Checking, name: u32, means: Means, at: u32) {\n'
         '  put(&c, Meaning(name = name, means = means, at = at))\n}\n\n'
         '/// Has [name] stand from here on for a [hides] that the checker cannot do yet, for [why].\n'
         'export positional fn miss(c: &Checking, name: u32, hides: Means, why: Reasons.Reason) {\n'
         '  put(&c, Meaning(name = name, means = .later, hides = hides, why = why))\n}\n\n'
         'positional fn put(c: &Checking, one: Meaning) {\n  let name = one.name\n  while'),
        ('  let new = Meaning(name = name, was = c.now.get(name) else 0, means = means, at = at)\n',
         '  var new = one\n  new.was = c.now.get(name) else 0\n'),
    ],
    'checker.puck': [('  of.why = c.why\n', '  of.why = Reasons.words(c.why)\n')],
    'front.puck': [('lines.write(one.why)', 'lines.write(Reasons.words(one.why))')],
    'expressions.puck': [
        ('fn not_yet(kind: Grammar.SyntaxKind) -> [u8] {', 'fn not_yet(kind: Grammar.SyntaxKind) -> Reasons.Reason {'),
        ('  return "what no part of the checker knows yet"\n', '  return .nothing_known\n'),
    ],
    'imports.puck': [
        ('later(&c, name, own.why)', 'later(&c, name, .type, own.why)'),
        ('later(&c, under(&c, one.module, it.name), "', 'later(&c, under(&c, one.module, it.name), .function, "'),
        ('fn later(c: &Checking.Checking, name: u32, why: [u8]) {', 'fn later(c: &Checking.Checking, name: u32, hides: Checking.Means, why: [u8]) {'),
        ('c.mean(name, .later, c.name(why))', 'c.miss(name, hides, why)'),
        ('later(&c, name, why)', 'later(&c, name, .function, why)'),
        ('later(&c, name, type.why)', 'later(&c, name, .constant, type.why)'),
        ('later(&c, name, "', 'later(&c, name, .constant, "'),
    ],
}
MARK = re.compile(r'^(<<<<<<<|>>>>>>>) ', re.M)
CALL = re.compile(r'\b(?:stop|never|unproved|later|Known|Later)\(|\bwhy = ')
ENUM = re.compile(r'(export enum Reason: u16 \{\n)(.*?)(^\}\n)', re.S | re.M)
ROWS = re.compile(r'(const rows: \[Row\] = \[\n)(.*?)(^\]\n)', re.S | re.M)
# The formatter breaks a row that is too long over several lines.
ROW = re.compile(r'\(\s*\.(\w+),\s*("[^"]*"),\s*(?:true|false)\s*\)')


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
        self.names, self.numbers, self.new = {}, {}, []
        for m in ROW.finditer(ROWS.search(text)[2]):
            self.names[m[2][1:-1]] = m[1]
        for m in re.finditer(r'^\s*(\w+) = (\d+)', ENUM.search(text)[2], re.M):
            # Of two branches that each took the same number, the second one gets another.
            if m[1] not in self.numbers and int(m[2]) not in self.numbers.values():
                self.numbers[m[1]] = int(m[2])
        # A variant without a row would be lost without a word.
        lost = set(re.findall(r'^\s*(\w+) = \d+', ENUM.search(text)[2], re.M)) - set(self.names.values())
        if lost:
            raise SystemExit(f'reasons.py: no row was found for {", ".join(sorted(lost))}')

    def add(self, words):
        name = variant(words)
        if name in self.names.values() or not name or not name[0].isalpha():
            raise SystemExit(f'reasons.py: give "{words}" a variant by hand: `{name}` is taken or no name')
        self.names[words] = name
        self.new.append(words)

    def drop(self, text):
        """Forgets what is new and stands nowhere in [text], as what only the base of a merge says."""
        for words in self.new:
            if not re.search(rf'\.{self.names[words]}\b', text):
                del self.names[words]
            else:
                print(f'new: .{self.names[words]}  "{words}"')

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


class Turned:
    """Turns the texts of files into variants, and notes what it did."""
    def __init__(self, reasons, adds):
        self.reasons, self.adds, self.count, self.unknown = reasons, adds, 0, []

    def turn(self, file, text):
        if not re.search(r'^(import|module) Checking$', text, re.M):
            return text
        for a, b in MOVED.get(file, []):
            text = text.replace(a, b)
        names, parts, at = self.reasons.names, [], 0
        for a, b in places(text):
            words = JOINED.get(text[a + 1:b - 1], text[a + 1:b - 1])
            if words and words not in names:
                if not self.adds:
                    self.unknown.append((file, text.count('\n', 0, a) + 1, words))
                    continue
                self.reasons.add(words)
            parts += [text[at:a], '.' + (names[words] if words else 'none')]
            at = b
            self.count += 1
        text = ''.join(parts) + text[at:]
        text = re.sub(r'\bwhy (==|!=) ""', r'why \1 .none', text)
        text = re.sub(r'length\(c\.why\) == 0', 'c.why == .none', text)
        text = re.sub(r'length\(c\.why\) > 0', 'c.why != .none', text)
        text = re.sub(r'c\.names\.text\(what\.at\)', 'what.why', text)
        if file not in ('checker.puck', 'front.puck'):
            text = re.sub(r'\bwhy: \[u8\]( = "")?', lambda m: 'why: Reasons.Reason' + (' = .none' if m[1] else ''), text)
        text = re.sub(r'(struct Later \{[^}\n]*what: )\[u8\]', r'\1Reasons.Reason', text)
        if 'Reasons.' in text and not re.search(r'^import Reasons$', text, re.M):
            after = next((m for m in re.finditer(r'^import (\w+)\n', text, re.M) if m[1] > 'Reasons'), None)
            at = after.start() if after else re.search(r'^module \w+\n', text, re.M).end()
            text = text[:at] + 'import Reasons\n' + text[at:]
        return text


def shaped(tree, path):
    """Has the formatter write [path], a file or a folder."""
    compiler = os.path.join(tree, 'bootstrap', 'Compiler', 'bin', 'Release', 'net11.0', 'puckc.dll')
    if not os.path.exists(compiler):
        raise SystemExit('reasons.py: build bootstrap/Compiler first, since the formatter is needed')
    subprocess.run(['dotnet', compiler, 'format', path], cwd=tree, check=True, stdout=subprocess.DEVNULL)


def merged(tree, file, turned):
    """Merges a file with conflicts again, from its three sides with variants. Returns whether conflicts are left."""
    def git(*args):
        got = subprocess.run(['git', '-C', tree, *args], capture_output=True)
        return got.stdout.decode('utf-8') if got.returncode == 0 else None

    name = f'experimental/vNext/src/compiler/checker/{file}'
    # Two branches that merged each other have several bases, and git's own one of them can have conflicts itself.
    bases = [f'{one}:{name}' for one in (git('merge-base', '--all', 'HEAD', 'MERGE_HEAD') or '').split()]
    sides = [git('show', one) for one in (f':2:{name}', f':3:{name}', *bases)]
    if len(sides) < 3 or None in sides:
        # Without a base, only what both sides now say in the same words is no conflict.
        path = os.path.join(tree, 'src', 'compiler', 'checker', file)
        text = turned.turn(file, read(path))
        text = re.sub(r'^<<<<<<< [^\n]*\n(.*?)^=======\n\1>>>>>>> [^\n]*\n', r'\1', text, flags=re.S | re.M)
        write(path, text)
        return bool(MARK.search(text))
    best = None
    with tempfile.TemporaryDirectory() as folder:
        paths = [os.path.join(folder, f'{k}.puck') for k in range(len(sides))]
        for path, text in zip(paths, sides):
            write(path, turned.turn(file, text))
            shaped(tree, path)
        for base in paths[2:]:
            got = subprocess.run(['git', 'merge-file', '-p', '-L', 'ours', '-L', 'base', '-L', 'theirs', paths[0], base, paths[1]], capture_output=True)
            if best is None or got.returncode < best.returncode:
                best = got
    write(os.path.join(tree, 'src', 'compiler', 'checker', file), best.stdout.decode('utf-8'))
    return best.returncode != 0


def main():
    args = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    args.add_argument('--add', action='store_true', help='give each new text a variant and a row')
    args.add_argument('--tree', default='.', help='the checkout, by default this one')
    args = args.parse_args()
    top = subprocess.run(['git', '-C', args.tree, 'rev-parse', '--show-toplevel'], capture_output=True, text=True, check=True)
    tree = os.path.join(top.stdout.strip(), 'experimental', 'vNext')
    reasons, is_here = known(tree)
    if args.add and not is_here:
        raise SystemExit(f'reasons.py: --add needs {FILE}, so merge next first')
    turned, files, left = Turned(reasons, args.add), 0, []
    folder = os.path.join(tree, 'src', 'compiler', 'checker')
    for file in sorted(os.listdir(folder)):
        path = os.path.join(folder, file)
        if not file.endswith('.puck') or file == 'reasons.puck':
            continue
        old = read(path)
        if MARK.search(old):
            files += 1
            if merged(tree, file, turned):
                left.append(file)
            continue
        new = turned.turn(file, old)
        if new != old:
            files += 1
            write(path, new)
    if is_here:
        reasons.drop('\n'.join(read(os.path.join(at, x)) for at, _, names in os.walk(os.path.dirname(folder)) for x in names if x.endswith('.puck') and x != 'reasons.puck'))
        made = reasons.made()
        if made != reasons.text:
            write(os.path.join(tree, FILE), made)
    unknown = sorted(set(turned.unknown))
    print(f'{turned.count} texts turned, {files} files written, {len(unknown)} texts without a variant')
    for file, line, words in unknown:
        print(f'  src/compiler/checker/{file}:{line}: "{words}"  (--add makes `.{variant(words)}`)')
    for file in left:
        print(f'  src/compiler/checker/{file}: has conflicts that are not about reasons')
    if files and not left:
        shaped(tree, os.path.join('src', 'compiler'))
    return 1 if unknown or left else 0


if __name__ == '__main__':
    sys.exit(main())
