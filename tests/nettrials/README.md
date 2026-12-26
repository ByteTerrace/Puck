# Trials of the sign-ins and the storage clients

A program with stand-ins for the services, which check what they get with [arithmetic of their own](judges.puck). All keys
and tokens in it are made up.

```
puckc link src/azure src/aws tests/nettrials src/net/native src/stub/gates.puck src/stub/faults.puck src/stub/win --platform windows --out out/nettrials.exe
out/nettrials.exe out/trial
```

runs everything against the stand-ins, all of them on 127.0.0.1, and ends with 0 if all held. It makes the folder if there
is none. `loud` behind it shows what a stand-in found wrong. On Linux take `src/stub/linux` and `--platform linux`.

For the trials with a certificate or a private key `openssl` has to be on the path. Without it they are left out, and the
run says so. Git for Windows has one in `mingw64/bin`, which only its own shell finds by itself. Nothing else is needed:
the tools of a developer are played by files that the run writes.

`out/nettrials.exe live out/trial` goes to real accounts, by the variables that [`LiveTrials`](live_trials.puck) lists.

## In a page

```
mkdir -p out/page/site
puckc link src/azure src/aws src/net/web tests/pagetrials tests/nettrials/aws_trials.puck tests/nettrials/azure_trials.puck tests/nettrials/storage_trials.puck tests/nettrials/vector_trials.puck tests/nettrials/trial_runs.puck tests/nettrials/signing_suite.puck tests/nettrials/judges.puck tests/nettrials/stands.puck tests/nettrials/thing_stand.puck tests/nettrials/entra_stand.puck tests/nettrials/blob_stand.puck tests/nettrials/cloud_stand.puck src/stub/gates.puck src/stub/faults.puck src/stub/web/os.puck --platform web --out out/page/site/page_trials.wasm
cp tests/pagetrials/index.html src/stub/web/system.js src/net/web/net.js src/net/web/back.html out/page/site
out/nettrials.exe serve out/page 18500 once
```

Then open `http://127.0.0.1:18506/` in a browser that lets the page open windows, such as
`chrome --headless=new --disable-popup-blocking --user-data-dir=<an empty folder> <the address>`. The last command ends
with the page, with 0 if all held, 1 if something did not, and 3 after 5 minutes without an end. `puckc check` takes the
paths of the link too.

[`SigningSuite`](signing_suite.puck) is the published suite of Signature Version 4, under the Apache License 2.0.
