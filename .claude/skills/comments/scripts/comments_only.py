#!/usr/bin/env python3
"""Whether an edit of Puck sources changed comments alone.

    python comments_only.py <folder> --against <revision>
    python comments_only.py <folder> --against-dir <folder of the files as they were>

Ends with 0 only if every `.puck` file of the folder has the same text outside its comments as before, the same
files are there, and no line ends in a carriage return. It prints how many comment lines changed, which is the
size of a stage. A run that compared no file ends with 1: a check that compared nothing has failed.
"""
import argparse
import os
import subprocess
import sys


def split(text):
    """The lines of a source in two lists: what is code, and what is comment."""
    code, comments = [], []
    for line in text.split("\n"):
        cut = None
        quoted = False
        i = 0
        while i < len(line):
            c = line[i]
            if quoted:
                if c == "\\":
                    i += 2
                    continue
                if c == '"':
                    quoted = False
            elif c == '"':
                quoted = True
            elif line.startswith("//", i):
                cut = i
                break
            i += 1
        kept = (line if cut is None else line[:cut]).rstrip()
        if kept.strip():
            code.append(kept)
        if cut is not None:
            comments.append(line[cut:].rstrip())
    return code, comments


def before(args, name):
    if args.against_dir:
        path = os.path.join(args.against_dir, os.path.basename(name))
        if not os.path.exists(path):
            return None
        with open(path, encoding="utf-8", newline="") as f:
            return f.read()
    shown = subprocess.run(["git", "show", args.against + ":" + name], capture_output=True)
    return shown.stdout.decode("utf-8") if shown.returncode == 0 else None


def names_before(args, folder):
    if args.against_dir:
        return {folder + "/" + n for n in os.listdir(args.against_dir) if n.endswith(".puck")}
    listed = subprocess.run(["git", "ls-tree", "--name-only", args.against, folder + "/"], capture_output=True, check=True)
    return {n for n in listed.stdout.decode("utf-8").split("\n") if n.endswith(".puck")}


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("folder")
    where = parser.add_mutually_exclusive_group(required=True)
    where.add_argument("--against")
    where.add_argument("--against-dir")
    args = parser.parse_args()
    folder = args.folder.replace("\\", "/").rstrip("/")
    now = {folder + "/" + n for n in os.listdir(folder) if n.endswith(".puck")}
    then = names_before(args, folder)
    faults = ["only now: " + n for n in sorted(now - then)] + ["gone: " + n for n in sorted(then - now)]
    compared = changed = 0
    for name in sorted(now & then):
        with open(name, encoding="utf-8", newline="") as f:
            new = f.read()
        old = before(args, name)
        if old is None:
            faults.append("cannot read as it was: " + name)
            continue
        compared += 1
        if "\r" in new:
            faults.append("carriage returns: " + name)
        new_code, new_comments = split(new)
        old_code, old_comments = split(old.replace("\r", ""))
        if new_code != old_code:
            at = next((i for i, (a, b) in enumerate(zip(old_code, new_code)) if a != b), min(len(old_code), len(new_code)))
            was = old_code[at] if at < len(old_code) else "(the end)"
            faults.append("code differs: %s, first at: %s" % (name, was.strip()[:90]))
        gone = set(old_comments)
        changed += sum(1 for c in new_comments if c not in gone)
    if compared == 0:
        faults.append("no file was compared")
    for fault in faults:
        print(fault)
    print("%d files compared, %d comment lines are new, %d faults" % (compared, changed, len(faults)))
    sys.exit(1 if faults else 0)


main()
