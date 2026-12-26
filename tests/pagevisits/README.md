# Visits to a page

[`visits.mjs`](visits.mjs) opens a page of `puckc page` as a player does and looks at what the [page](../../spec/web.md)
asks, plays and keeps. It drives a Chrome that nobody sees, with an empty profile that is gone at the end, and needs
nothing but node.

```
puckc page tests/pagevisits/caller --out out/visits
node tests/pagevisits/visits.mjs <path of puckc> out/visits
```

A third word is the path of Chrome. It says what held, and ends with 1 if something did not. The [world](caller/caller.puck)
is there for these visits alone.
