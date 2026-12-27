#!/usr/bin/env bash
# Commits what the writers have by now in the given paths, and pushes it when asked. Never forces.
usage() { echo "usage: snapshot.sh [-d worktree] [-m message] [-p] path...   (-p pushes the current branch to origin)"; }
die() { echo "snapshot.sh: $*" >&2; exit 1; }
dir=. push= message='A snapshot while the work is written

Not all of it was built or run.'
while getopts 'd:m:ph' o; do
  case $o in d) dir=$OPTARG;; m) message=$OPTARG;; p) push=1;; h) usage; exit 0;; *) usage >&2; exit 1;; esac
done
shift $((OPTIND - 1))
[ $# -gt 0 ] || { usage >&2; exit 1; }
cd "$dir" || die "no folder $dir"
branch=$(git symbolic-ref --quiet --short HEAD) || die "not on a branch in $PWD"
case $branch in main|master|vnext) die "on $branch: snapshots go to a work branch";; esac
[ ! -f "$(git rev-parse --git-path MERGE_HEAD)" ] || die "a merge is in progress"
others=() ; for p in "$@"; do others+=(":(exclude)$p"); done
staged=$(git diff --cached --name-only -- ':/' "${others[@]}") || die "git cannot list what is staged"
[ -z "$staged" ] || die "something else is staged, nothing committed:
$staged"
# A file can be written just then, or another process holds the index: try again.
for try in 1 2 3 4 5 6; do
  said=$(git add -A -- "$@" 2>&1) && break
  [ $try -lt 6 ] || die "git add failed: $said"
  sleep 3
done
if git diff --cached --quiet; then
  echo "nothing new"
else
  git commit -q -m "$message" || die "the commit failed"
  git log --oneline -1 | cat
fi
[ -n "$push" ] || exit 0
said=$(git push origin "HEAD:refs/heads/$branch" 2>&1) || die "NOT PUSHED: $said"
echo "pushed $branch"
