#!/usr/bin/env python3
"""How full the context of each subagent is now, from the usage in Claude Code's transcripts.

Finds the agents by itself: all subagent transcripts of this project (and of its main checkout)
that were written in the last hours. No text of a transcript is shown.
"""
import argparse, glob, json, os, re, subprocess, sys, time


def projects(start):
    """The folders in which Claude Code keeps the sessions of a folder and of its main checkout."""
    roots = [os.path.abspath(start)]
    for what in (["--show-toplevel"], ["--git-common-dir"]):
        try:
            said = subprocess.run(["git", "-C", start, "rev-parse", "--path-format=absolute", *what],
                                  capture_output=True, text=True, timeout=20)
        except (OSError, subprocess.TimeoutExpired):
            continue
        if said.returncode == 0:
            path = os.path.normpath(said.stdout.strip())
            roots.append(os.path.dirname(path) if os.path.basename(path) == ".git" else path)
    home = os.environ.get("CLAUDE_CONFIG_DIR") or os.path.join(os.path.expanduser("~"), ".claude")
    found = []
    for root in roots:
        # A drive letter may be written in either case.
        slug = re.sub(r"[^A-Za-z0-9]", "-", root)
        for name in (slug, slug[:1].upper() + slug[1:]):
            path = os.path.join(home, "projects", name)
            if os.path.isdir(path) and not any(os.path.samefile(path, f) for f in found):
                found.append(path)
    return found


def read(path):
    full = peak = compacted = 0
    model = ""
    with open(path, encoding="utf-8", errors="replace") as lines:
        for line in lines:
            try:
                entry = json.loads(line)
            except ValueError:
                continue  # the last line may be half written
            if "compact" in str(entry.get("subtype", "")) or entry.get("isCompactSummary"):
                compacted += 1
            message = entry.get("message")
            usage = message.get("usage") if isinstance(message, dict) else None
            if usage:
                full = sum(usage.get(k) or 0 for k in (
                    "input_tokens", "cache_read_input_tokens", "cache_creation_input_tokens", "output_tokens"))
                peak = max(peak, full)
                model = message.get("model", model)
    return full, peak, compacted, model


def main():
    ask = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ask.add_argument("folders", nargs="*", help="folders with agent-*.jsonl files, in place of finding them")
    ask.add_argument("--project", default=".", help="folder the lead was started in (default: here)")
    ask.add_argument("--hours", type=float, default=2, help="leave out agents that wrote nothing for longer (2)")
    ask.add_argument("--window", type=int, default=1_000_000, help="context window in tokens (1000000)")
    args = ask.parse_args()

    folders = args.folders or [d for p in projects(args.project) for d in glob.glob(os.path.join(p, "*", "subagents"))]
    if not folders:
        sys.exit(f"fullness.py: no transcripts found for {os.path.abspath(args.project)}. "
                 "Give --project, or the subagents folders themselves.")
    files = {}
    for folder in folders:
        if not os.path.isdir(folder):
            sys.exit(f"fullness.py: no folder {folder}")
        for path in glob.glob(os.path.join(folder, "**", "agent-*.jsonl"), recursive=True):
            name = os.path.basename(path)
            if name not in files or os.path.getmtime(path) > os.path.getmtime(files[name]):
                files[name] = path

    now, rows, unread = time.time(), [], 0
    for name, path in files.items():
        idle = (now - os.path.getmtime(path)) / 60
        if idle > args.hours * 60:
            continue
        try:
            with open(path[:-len(".jsonl")] + ".meta.json", encoding="utf-8") as f:
                meta = json.load(f)
        except (OSError, ValueError):
            meta = {}
        full, peak, compacted, model = read(path)
        if not peak:
            unread += 1
            continue
        share = full / args.window
        note = "HAND OVER" if share >= 0.6 else "no new job" if share >= 0.5 else ""
        if compacted:
            note = (note + " compacted").strip()
        if meta.get("finished"):
            note = (note + " finished").strip()
        who = meta.get("name") or meta.get("description") or "?"
        rows.append((full, who[:28], name[len("agent-"):-len(".jsonl")], model, peak, share, idle, note))

    if unread:
        print(f"fullness.py: {unread} transcripts have no usage that can be read; the format may have changed",
              file=sys.stderr)
    if not rows:
        sys.exit(f"fullness.py: no agent wrote in the last {args.hours:g} hours (see --hours)")
    print(f"{'agent':28} {'id':17} {'model':22} {'full':>9} {'peak':>9} {'%':>4} {'idle min':>8}")
    for full, who, ident, model, peak, share, idle, note in sorted(rows, reverse=True):
        print(f"{who:28} {ident:17} {model:22} {full:>9,} {peak:>9,} {share:>4.0%} {idle:>8.0f}  {note}")


if __name__ == "__main__":
    main()
