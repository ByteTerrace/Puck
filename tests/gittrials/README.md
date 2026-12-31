# Trials of the client of Git

A program that makes repositories in a folder of its own and works in them: once with references as files and once
with tables, and with both kinds of names. It needs no Git and no network. Most trials are of what could lose the work
of the user: a checkout with changes, a commit in a merge, a word that is empty, a lock that somebody else holds, an
object that is missing in the middle.

```
puckc link src/git tests/gittrials src/net/native src/host/gates.puck src/host/faults.puck src/host/linux --platform linux --out-file out/gittrials
out/gittrials out/trial
```

It ends with 0 if all held, and says what did not. The folder must not be there yet. On Windows take `src/host/win` and
`--platform windows`.
