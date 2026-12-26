"""Clocks modules of two trees with one compiler, in turns: three processes a side.

python3 design/measuring/sides.py COMPILER OLD_TREE NEW_TREE Aes Sha1 ...

Each side runs in a tree of its own, because `puckc` takes the sources and the stub from the folder that it is started
in. COMPILER is none of the seeds of these trees, or both have the same: one without `bootstrap/seed/lines` proves the
lines again. A row has moved only if no process of one side comes into the range of the other.
"""
import json, os, subprocess, sys

compiler, old, new, *modules = [os.path.abspath(a) for a in sys.argv[1:4]] + sys.argv[4:]
rows = {}
for seed in "123":
    for side, tree in (("old", old), ("new", new)):
        run = subprocess.run([compiler, "measure", *modules, "--near", "--seed", seed, "--json"],
                             cwd=tree, capture_output=True, text=True)
        if run.returncode:
            sys.exit(run.stderr)
        for line in run.stdout.splitlines():
            if line.startswith("{"):
                row = json.loads(line)
                alone = row["sides"][0].get("alone")
                if alone:
                    rows.setdefault(row["name"], {}).setdefault(side, []).append(alone["middle"] - alone["empty"])
for name, sides in rows.items():
    a, b = sorted(sides.get("old", [])), sorted(sides.get("new", []))
    if a and b:
        moved = "moved" if b[-1] < a[0] or a[-1] < b[0] else "     "
        print("%s %.3f %-44s %s -> %s" % (moved, sum(b) / len(b) / (sum(a) / len(a)), name,
              " ".join("%.1f" % x for x in a), " ".join("%.1f" % x for x in b)))
