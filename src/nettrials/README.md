# Trials of the sign-ins and the storage clients

A program with stand-ins for the services, which check what they get with [arithmetic of their own](judges.puck). All keys
and tokens in it are made up.

```
puckc link src/azure src/aws src/nettrials src/net/native src/stub/gates.puck src/stub/faults.puck src/stub/win --platform windows --out out/nettrials.exe
out/nettrials.exe out/trial              everything against the stand-ins; the folder has to be there
out/nettrials.exe serve out/site 18500   the stand-ins for the page of the trials, which is then at port 18506
out/nettrials.exe live out/trial         real accounts, by the variables that live_trials.puck lists
```

`loud` behind the folder shows what a stand-in found wrong. `openssl` has to be on the path, for certificates. On Linux
take `src/stub/linux` and `--platform linux`.

For the [page](../pagetrials/page_trials.puck) the folder `site` in the folder of `serve` needs `page_trials.wasm`,
`index.html` of `src/pagetrials`, `system.js` of `src/stub/web`, and `net.js` and `back.html` of `src/net/web`.

[`SigningSuite`](signing_suite.puck) is the published suite of Signature Version 4, under the Apache License 2.0.
