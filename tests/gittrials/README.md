# Trials of the client of Git

A program that makes repositories in a folder of its own and works in them: once with references as files and once
with tables, and with both kinds of names. It needs no Git and no network. Most trials are of what could lose the work
of the user:

- [git_trials](git_trials.puck): a commit in a merge, a word that is empty, a lock that somebody else holds, an object that
  is missing in the middle, what a pack may bring, also as a long row of changes, and references that cannot be beside
  each other.
- [git_merge_trials](git_merge_trials.puck) checks fast-forwards, two-parent commits, conflict stages and markers,
  resolution, modes, links and line endings. It also blocks the final reference or merge state write to check rollback.
- [git_checkout_trials](git_checkout_trials.puck): a checkout over a change that is not added, over a file that is to go,
  through a link, and to names that differ only in their letters. One that is ended in the middle and done again, one that
  is refused at the end and goes back, and one that cannot go back. Ends of lines, also in a merge that is settled, an
  index with paths that lead out, rules that stand for others, and a worktree that has only some of its files.
- [git_loss_trials](git_loss_trials.puck): somebody else who takes the lock of a file, makes a repository in the same
  place, moves the branch or puts a file into a worktree that is to go, all while the client is at work. Files that lie
  where nothing should lie, and files that cannot be read. What a disk does that fails is in
  [gitfaults](../gitfaults/README.md).
- [git_finding_trials](git_finding_trials.puck): small states in which readers made an earlier client lose something: an
  object that Git is about to clear away, a pack that nothing leads to yet, a reference that stands for another one, the
  modes of a merge, worktrees with parts or without their folder, rules behind links, and paths up from a link.
- [git_partial_trials](git_partial_trials.puck): a repository that lacks files and knows it. What a server promised may be
  missing in a checkout, a commit and a merge, and what nobody promised is found.
- [git_word_trials](git_word_trials.puck): the words of [the tool](../../tools/git/gitcommands.puck), above all the wrong
  ones, and under which name a word of a push goes to the server.

```
puckc link src/git src/github tools/git/gitcommands.puck tests/gittrials src/net/native src/host/gates.puck src/host/faults.puck src/host/linux --platform linux --out-file out/gittrials
out/gittrials out/trial
```

It ends with 0 if all held, and says what did not and what could not be tried: on Windows only some users can make a link.
The folder must not be there yet. The names that differ in their letters ask most of a disk that takes `A` for `a`, as those
of Windows do. On Windows take `src/host/win` and `--platform windows`.

What a server sends is tried by [nettrials](../nettrials/README.md).
