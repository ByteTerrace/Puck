# Trials of the sign-ins and the storage clients

A program with stand-ins for the services, which check what they get with [arithmetic of their own](judges.puck). All keys
and tokens in it are made up. A stand-in takes only [requests of its own run](stands.puck), since other programs of the
machine knock at ports too.

```
puckc link src/azure src/git src/github tools/git/gitcommands.puck src/site/site_git.puck src/site/site_git_lines.puck src/site/site_repositories.puck src/site/site_looks.puck tests/nettrials src/net/native src/host/gates.puck src/host/faults.puck src/host/win --platform windows --out-file out/nettrials.exe
out/nettrials.exe out/trial
```

runs everything against the stand-ins, all of them on 127.0.0.1, and ends with 0 if all held. It makes the folder if there
is none. `loud` behind it shows what a stand-in found wrong. One of them is a server of Git that nobody should trust: it
sends one commit with something wrong in it, and a copy or a fetch has to refuse that and leave nothing. It also says of
a history that it ends or goes on where it does not, has names that cannot be beside each other, and does not say what
became of a push. What [the tool of Git](../../tools/git/gitcommands.puck) does with its user's sign-in from one start to
the next is in [`git_tool_trials.puck`](git_tool_trials.puck). On Linux take `src/host/linux` and `--platform linux`.

For the REST API of GitHub the [stand-in](github_rest_stand.puck) keeps bare repositories of Git in `out/trial/github`,
and the copies of them lie in `out/trial/rest`. Behind a run Git itself can judge both, with
`git -C out/trial/github/somebody/garden.git fsck --strict`. [`SiteGitTrials`](site_git_trials.puck) goes through all that
the [workshop](../../src/site/README.md#worlds-on-github) does there, with two browsers in `out/trial/site`.

`out/nettrials.exe live out/trial` goes to real accounts, by the variables that [`LiveTrials`](live_trials.puck) lists.

## In a page

```
mkdir -p out/page/site
puckc link src/azure src/net/web tests/pagetrials tests/nettrials/azure_trials.puck tests/nettrials/storage_trials.puck tests/nettrials/trial_runs.puck tests/nettrials/judges.puck tests/nettrials/stands.puck tests/nettrials/thing_stand.puck tests/nettrials/entra_stand.puck tests/nettrials/blob_stand.puck src/host/gates.puck src/host/faults.puck src/host/web/os.puck --platform web --out-file out/page/site/page_trials.wasm
cp tests/pagetrials/index.html src/host/web/system.js src/net/web/net.js src/net/web/back.html out/page/site
out/nettrials.exe serve out/page 18502 once
```

Then open `http://127.0.0.1:18506/` in a browser that lets the page open windows, such as
`chrome --headless=new --disable-popup-blocking --user-data-dir=<an empty folder> <the address>`. The last command ends
with the page, with 0 if all held, 1 if something did not, and 3 after 5 minutes without an end. `puckc check` takes the
paths of the link too, and `src/system/*.puck` with `src/system/web` besides.

[PageGitTrials](../pagegittrials/page_git_trials.puck) does the trials of `src/git` and `src/github` in the same way. It is
linked with `src/git` and `src/github` besides, with all of these trials but `NetTrials`,
`LiveTrials`, `WireTrials`, `JobTrials` and `GitToolTrials`, and takes the six addresses as its words. GitHub signs nobody
in from a page, so the trials of that are refused there.
