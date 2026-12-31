# Trials of the client of Git on a disk that fails

A repository on [a disk of memory](../../src/system/memory/disk.puck), in which a branch is made, moved with a commit,
switched to and dropped, and a new repository is made. Each of these runs once for every call that it makes to the disk,
and each time another call fails: it is refused, it is done and reported as refused, or nothing is done any more from
there on. Each of those runs a second time, with a loss of power at its end. Afterwards:

- the repository can be read, and each reference leads to a commit that is all there
- what said that it failed has changed nothing, unless the disk takes nothing any more
- what said that it succeeded is all there, also after the loss of power, or a note says what may not last

```
puckc check tests/gitfaults src/git src/system/*.puck src/system/memory src/net/native src/host/gates.puck src/host/faults.puck src/host/linux
```

takes about a minute on one core. `first_wrong` in [the trials](git_fault_trials.puck) returns the number of the call at
which something was wrong. What only a real disk shows is in [gittrials](../gittrials/README.md).
