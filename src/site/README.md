# The website

The website of Puck: a first page, the workshop, in which the compiler, the [editor](../editor/README.md) and the worlds
run in the browser, and the sign-in with the setup of an account. All pages are
[interfaces](../../spec/interfaces.md) in Puck, and the sign-in is a Puck program. Three short scripts connect them.

| File | Content |
|---|---|
| [`SiteHome`](site_home.puck) | the first page, which has no program of its own, and its [pictures](pictures) |
| [`SiteWorkshop`](site_workshop.puck) | the view of the workshop, over the model of the [panel](../host/web/panel/panel.puck) of `puckc page` |
| [`SiteAccount`](site_account.puck) | the element `<puck-account>` in the bar of each page |
| [`SiteSession`](site_session.puck) | the program that signs in and out and sets up the account |
| [`SiteOnboarding`](site_onboarding.puck) [`SiteLines`](site_lines.puck) | what to ask `/api/self-onboard` next, and the lines that the program tells the page |
| [`SiteLooks`](site_looks.puck) | the looks that the pages share |
| [`account.js`](account.js) [`workshop.js`](workshop.js) [`panel.js`](panel.js) | start the program, load the workshop, and give [`page.js`](../host/web/page.js) its view |

## Building it

```
puckc link tools/site src/site/site_home.puck src/site/site_looks.puck --platform linux --out-file out/sitemaker
out/sitemaker --out out/site
puckc page --serve-existing --out out/site --port 8080
```

On Windows the platform is `windows` and the program `out/sitemaker.exe`. `--puckc` names another compiler than that of
the seed. Everything in `out/site` but the folder `made` is the website.

Each world has two addresses: `workshop.html?world=cells` opens its source beside it, and `workshop.html?play=cells`
plays it alone. Without a name the workshop begins with the first world.

A sign-in works only at an address that the application has registered as a redirect, which is the address of the website
without a path. For trials the page can set `globalThis.puck_account` to variables of the program before `account.js`
runs. `AZURE_AUTHORITY_HOST` sends the sign-in to a stand-in.

## What a server has to send

- **Headers for threads.** With `Cross-Origin-Opener-Policy: same-origin` and `Cross-Origin-Embedder-Policy:
  require-corp` on each file, a world plays on several threads. Without them it plays on one.
- **The files as they are.** `sources`, `worlds`, `plays`, `version` and the files of `play` have names without an
  ending. A server that answers such a name with the first page breaks the workshop. `tree` is the one that may be
  missing, and the answer then has to be 404.
- **Types.** `.wasm` as `application/wasm`, and the scripts as JavaScript.
- **A content security policy**, if there is one, has to allow `script-src 'self' 'wasm-unsafe-eval' blob:`,
  `worker-src 'self'`, `style-src 'self'`, `img-src 'self' data:` and
  `connect-src 'self' https://login.microsoftonline.com`.
- **`/api/self-onboard`** at the same address. Without it a visitor can do everything but set up an account.

`puckc page --serve-existing` sends these headers and types. It has no `/api`, so the setup fails there.

`puckc.wasm` has 13 MB, `sources` 12 MB. They come when somebody opens the workshop, and not for a page that only plays,
so a server should compress them and let browsers keep them.
