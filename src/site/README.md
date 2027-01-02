# The website

The site opens in the Workshop. The compiler, the [editor](../editor/README.md) and the worlds
run in the browser. The site also handles sign-in and account setup. All pages are
[interfaces](../../spec/interfaces.md) in Puck, and the sign-in is a Puck program. A few scripts connect them.

| File | Content |
|---|---|
| [`SiteHome`](site_home.puck) | the world catalog and the stylesheet used by the reference page |
| [Language reference](../../tools/site/reference.puck) | builds `reference.html` from [the language rules](../../spec/lang.md) with a section index. The text and links work without JavaScript. |
| [`SiteWorkshop`](site_workshop.puck) | the view of the workshop, over the model of the [panel](../host/web/panel/panel.puck) of `puckc page` |
| [`SiteDocks`](site_docks.puck) | where the panes of the workshop stand, and how dragging moves them |
| [`SiteDiffs`](site_diffs.puck) | the comparison of a file with what it was |
| [`SiteBook`](site_book.puck) | the language reference as pages of the app, a section at a time |
| [`SitePads`](site_pads.puck) | the buttons of a world on a screen for fingers, which the app shows |
| [`SiteData`](site_data.puck) | what a world takes beside its sources: the rows of the dialog for it, and what changed in them |
| [`SiteDataSheet`](site_data_sheet.puck) | that dialog, for the workshop, `play.html`, a world that somebody took out, and the app |
| [`names.js`](names.js) | how the scripts write the name of a world, as `SiteNames` does |
| [`SiteNames`](site_names.puck) [`SiteProblems`](site_problems.puck) | which names worlds and files can have, and how to read what the compiler tells |
| [`SiteFiles`](site_files.puck) [`SiteSources`](site_sources.puck) [`SiteZips`](site_zips.puck) | the program that makes, copies, packs and unpacks worlds, and what the app does of that on the disk |
| [`starter.puck`](starter/starter.puck) | the world that a new one begins as |
| [`SiteGame`](site_game.puck) | the view of `play.html` and of a world that somebody took out |
| [`SiteAccount`](site_account.puck) | the element `<puck-account>` in the bar of each page |
| [`SiteSession`](site_session.puck) | the program that signs in and out and sets up the account |
| [`SiteOnboarding`](site_onboarding.puck) [`SiteLines`](site_lines.puck) | what to ask `/api/self-onboard` next, and the lines that the program tells the page |
| [`SiteHub`](site_hub.puck) | the element `<puck-github>`, which publishes a world to GitHub and opens one from there |
| [`SiteGit`](site_git.puck) [`SiteGitProgram`](site_git_program.puck) | what the element asks for, as a program of its own |
| [`SiteRepositories`](site_repositories.puck) [`SiteGitLines`](site_git_lines.puck) | a world and its repository of Git, and the lines that the program tells the page |
| [`github.js`](github.js) [`git_worker.js`](git_worker.js) | put the element into the workshop, and run its program in a worker that alone has the key |
| [`SiteLooks`](site_looks.puck) | the looks that the pages share |
| [`account.js`](account.js) [`workshop.js`](workshop.js) [`panel.js`](panel.js) | start the program, load the workshop, and give [`page.js`](../host/web/page.js) its view |
| [`studio.js`](studio.js) | does what the workshop asks for beside that ([a studio](../../spec/web.md#14-a-panel-of-ones-own)). It draws nothing. |
| [`toolchain.js`](toolchain.js) | builds the workshop, the compiler and the library from the edits of a visitor, with [`site_maker`](../../tools/site/site_maker.puck) |
| [`keeper.js`](own/keeper.js) [`guard.js`](own/guard.js) [`index.html`](own/index.html) | give out the workshop that a visitor built, and lead back from it |
| [`base.css`](base.css) [fonts](fonts/LICENSE.txt) | the web fonts, which an interface can name and not bring |

## Building it

```
puckc link tools/site src/site/site_home.puck src/site/site_looks.puck src/site/site_exports.puck src/site/site_zips.puck --platform linux --out-file out/sitemaker
out/sitemaker --out out/site
puckc page --serve-existing --out out/site --port 8080
```

On Windows the platform is `windows` and the program `out/sitemaker.exe`. `--puckc` names another compiler than that of
the seed. Everything in `out/site` but the folder `made` is the website.

The website includes the worlds listed in `SiteHome.cards`. The first is the default. The Workshop lists them alphabetically.
Open `./?world=doom` to edit Doom or `play.html?play=doom` to play. Choose your own Doom or Freedoom WAD
when prompted. The browser stores the file locally. The site build includes no game data.

Both `index.html` and `workshop.html` serve the Workshop. Open `./?world=pinball` for the source and preview, or
`play.html?play=pinball` for the game alone. The Workshop remembers the last world you opened. `?new` asks for the name of a new world, and
`?worlds` shows all of them.

On a touchscreen, tap or scroll through code to read it. Tap **Edit** beside the file name to type.
Tap **Done** to hide the keyboard. Opening another file returns you to reading.

`workshop.html#world=<name>.<data>` carries a world: the data is a ZIP file of its sources in base64url. No server gets
what stands behind `#`. The workshop asks first, and makes a world of the visitor's own of it.

The world name switches worlds. **Manage worlds** opens the full list with descriptions and options
to rename, reset or delete a world. The file name switches files. Right-click a file or the world
folder, or tap **⋯**, and choose **Rename**. Renaming a built-in world saves a personal copy.
For a file in a built-in world, name the copy first, then rename the file in it.
**Copy world** copies all source files, including your edits. Your saved game stays with the original.
Use the world menu or the world folder’s actions to make a copy.

Use **Files** and **Changes** at the bottom of the sidebar to switch between the whole tree and
changed files in the selected source list. The count includes added (A), modified (M) and deleted (D)
paths, even when filtered. A rename removes one path and adds another. Built-in worlds, the compiler,
the standard library and the workshop are compared with their bundled sources. Personal worlds are compared with
their contents when this tab opened or when you created or imported them. Autosave keeps the comparison
intact. Reloading starts a new comparison for personal worlds.

Select a file in **Changes** to compare it in the code pane. Narrow panes show a single column.
Use **F7** and **Shift+F7** to move between changes, then **Open file** to edit at that line.
**Revert** asks before replacing a file, restoring a deletion or removing a newly added file.
Escape closes the comparison and returns to the editor.

Right-click a name in the code or a linked name in a comment to go to its definition, find references
or **Rename symbol** (F2). Type the new name and press Enter. Escape or a click outside cancels the rename.
Shift + right-click opens the browser menu. **Settings** can make that the default for code and files.

Use **Commands** or press **F1** in the editor to search the command palette. The arrow keys
move the selection, Enter runs it and Escape closes the palette. **Toggle minimap** and **Show minimap**
in **Settings** share one preference. The minimap appears only when there is room beside the code.
Click a line on the minimap to move the caret there, or drag to move through the file.

**Settings** in the top right controls how worlds and hover cards open in this browser. By default
the workshop shows the first frame and waits for **Resume**, and hover cards open expanded.
**Show less** and **Show more** affect just the current card. Standalone games start playing immediately.
The **1×** control beside Restart changes preview speed for this tab. Choose a preset or enter
0.1–4×. **Step** always advances one preview frame while paused. Speed does not change exports.

On wide screens, click a pane grip or the empty part of its header for docking options. Drag to the
edge of another pane to dock beside it or to its center to swap. Escape cancels a drag.

Use **Format** under the code or press **Shift+Alt+F** to format the current file with Puck.
The command list calls it **Format Document**. One undo restores the previous formatting.

World edits build as you type. **Build** beside the filename rebuilds the world on demand.
The button shows **Building…** until the compiler starts the game. A check mark confirms success.
If the build fails, see **Problems** or **Console** for details.
The workshop also edits what it is made of. See [below](#a-workshop-that-edits-itself).

## A workshop that edits itself

Beside **World files** the source list has **Compiler**, **Standard library** and **Workshop**. The last has the
[editor](../editor/README.md), the pages, programs, scripts and style sheets of this website and the program that makes
the website of them. Open **Changes** to review the edits of a list. From any of these lists, or with edits of theirs at
hand, **Build** makes what the edits reach. The button becomes **Cancel** while it runs, and the **Console** has its output.

- **One maker.** [`site_maker`](../../tools/site/site_maker.puck) makes the whole website on an author's machine, and the same
  program makes the edited parts in the page. It starts `puckc` and the [interface tool](../../tools/interfaces/README.md) there
  as it does elsewhere. If it was edited itself, the new one is built first and does the rest.
- **The edited compiler goes first.** It is built by the compiler of this page and then builds the workshop. In a workshop
  that somebody built, the compiler of the page is the one that was built with it, so the next build is its work.
- **What was built takes over.** It opens below `own/` in place of this workshop, at the same file and line. Worlds, saves and
  edits are the same there, since they lie in the same store of the browser. Files with the same bytes as those of the
  website are left out. The undo history begins anew. Where the next build has only another compiler or library, the
  workshop stays as it is, uses them and rebuilds the world.
- **The way back.** `/` always is the website as it was published. `own/` is given out by
  [`keeper.js`](own/keeper.js), a service worker for these addresses alone, from a store of the browser. It puts
  [`guard.js`](own/guard.js) before everything else on each page. That says what a workshop that does not start complains
  of, and leads to the one before or to the website, with the edits since then or without them. Nobody can edit these files in
  the workshop. Once every edit is reverted, **Build** ends the workshop of one's own.
- **A newer website.** The edits stay when the website changes. If it changed a file that somebody had edited, the source list
  says so, and **Changes** compares the edit with the new file. A workshop that was built from an older website says that too.
  The next build begins with the compiler of the website then.

**Settings** → **Website** saves the built compiler and the log and leads from one workshop to the other. So a compiler that
no longer builds anything is no end: the original workshop builds with the bundled one.

A workshop that somebody built runs at the address of the website and can do what its scripts do, with the worlds, the sign-in
and a key for GitHub that is typed into it. Only the edits of the same browser can make one: a shared link, an import and a
repository bring sources of worlds and nothing else. The headers of each file are those of the website, and so is the
[policy](#what-a-server-has-to-send).

Not in there: the runtime of the worlds (`host.wasm`), the catalog and its pictures, the fonts, and the three files of `own/`.

## What a world that is taken out needs

Under **Export target**, choose **Source**, **Linux**, **UEFI**, **Web** or **Windows**.
**Source** is selected by default. Choose **Download source ZIP** to save editable files, even if the world has errors.
Use **Import** in the world menu to open them again. **Copy link** shares an editable copy.

For a playable game, choose a platform and use its build button.
You can edit or switch worlds while the browser builds the files you started with. Keep the tab open.
Reopen **Export** to check progress, cancel or download the ZIP. **Back** clears the result for a new build.

**Windows** and **Linux** build an x86-64 game from the current world files with the active compiler and library.
The workshop loads the extra runtime sources from `desktop` on demand. It compiles the game, node, host and launcher
and packs them in the browser. Use **Download ZIP**, then extract the whole folder somewhere writable. Keep the game
files beside the launcher. Start `launcher.exe` on Windows or `./launcher` on Linux. If an extractor dropped the
execute bits on Linux, run `chmod +x launcher hosts/*/puck` in the extracted folder first.

**UEFI** builds the same kind of game for an x86-64 PC that starts it without an operating system
([spec/uefi.md](../../spec/uefi.md)). Format a USB stick as FAT32, which erases it, and extract the ZIP onto it, so that
the folders `EFI` and `puck` lie at the top. Turn Secure Boot off in the firmware's settings, as the game is not signed,
and choose the stick in the boot menu. The PC needs UEFI firmware and a processor with AVX2, as every game here does. The
processor draws the picture and there is no sound. Saves go onto the stick once a minute. Nothing in the game ends it, so
turning the PC off does, and at a bad moment [that loses the save](../../spec/uefi.md#38-storage). Firmware without
`EFI_RNG_PROTOCOL` saves nothing.

Each of these ZIPs contains a fresh local store. It excludes the preview's saves, build cache and source files. These are
development builds using the test channel. They carry no publisher signature or update service.

**Build web ZIP** packs the built world with the page that only plays. It runs from a web host. It cannot run from a
folder on a disk, where browsers load no modules. A save goes over to another build of a world by its sources, which such a
page does not have. So whoever played begins anew when the author puts up another version.

## Worlds on GitHub

Choose **Export** → **GitHub** → **Publish…** to put this world's source in a repository.
Once connected, **Sync…** offers **Get changes** and **Publish changes**. The world menu also has
**Publish or sync with GitHub…**. Use **Open from GitHub…** to open a folder as a world.
Your browser exchanges files and credentials directly with GitHub.

1. Create a repository or choose one you can write to. The Workshop adds a README to an empty repository.
2. To publish, create a fine-grained personal access token with **Contents: Read and write** for that repository.
   You can open a public repository without a token.
3. Publish directly to the default branch, create a branch for review or choose another existing branch.
   For someone else's repository, the Workshop suggests a new branch.

[Git](../git/README.md) runs in the page: it keeps the history, compares and merges. Only what it has to send or to get goes
over the [REST API](../github/README.md#without-a-connection-of-git), since GitHub's addresses for Git turn web pages away.
The ids are the same on both sides, so a checkout with any other client goes on with the same history.

- Nothing is ever forced. If others changed the branch, their work comes in first. If it changes the world, the visitor
  plays that before it goes up. If both sides changed the same lines, they choose for each source.
- The repository of a world stays in this browser at `/repos/<world>`, with the sources of this world and not with what
  else the repository has. **Disconnect** takes it away, and changes nothing on GitHub.
- A folder that has something already is never published over. It can be opened.

### The layout of a repository

```
README.md
worlds/
  ice_hockey/
    ice_hockey.puck
    rink.puck
  pond/
    pond.puck
```

- Each world is a folder of `worlds`, with its name in small letters, digits and `_`.
- Its sources lie right in that folder. One of them declares the `world`, and with a checkout `puckc run worlds/pond` plays it.
- Anything else, such as a license, pictures, tests or a README of the world, can lie beside them and above. The workshop
  neither shows nor changes it.

That is the layout of this repository too, and what publishing makes. Opening also takes others: where no folder of `worlds`
has sources, it offers each folder that has some right in it, the top too, and a change goes back to where it came from.
A name that does not do for a world gets one here that does, and keeps its own there.

The workshop holds sources of up to 512 KiB each and 16 MiB together. A longer one stays on GitHub as it is, and the
dialog says so.

### Where the key is

The field for the key is empty again once `git_worker.js` has it. From then on it is in a variable of that worker and in the
memory of a program while it asks GitHub. It is in no file, log, address, link or ZIP, and goes to `api.github.com` alone.
Select **Forget token**, reload the page or close the tab to clear the token from memory.
Your password manager can save a separate copy if you ask it to.

Worlds and compilers are WebAssembly without `fetch`, in memories of their own, so they do not reach it. What does not
protect it: a script that somebody gets onto this website or puts into a workshop of their own, an extension of the browser that may read its pages, and a
visitor who types it into a world that draws such a dialog. On GitHub, **Settings** → **Developer settings** → **Personal
access tokens** shows the key with its last use, and **Delete** there ends it at once.

For trials on this machine, `globalThis.puck_github = { HOST: 'http://127.0.0.1:18507' }` before the workshop loads sends all of
it to the [stand-in](../../tests/nettrials/README.md) in place of GitHub. At any other address the worker ignores that.

## Signing in

A sign-in works only at an address that the application has registered as a redirect, which is the address of the website
without a path. For trials the page can set `globalThis.puck_account` to variables of the program before `account.js`
runs. `AZURE_AUTHORITY_HOST` sends the sign-in to a stand-in.

## What a server has to send

- **Headers for threads.** With `Cross-Origin-Opener-Policy: same-origin` and `Cross-Origin-Embedder-Policy:
  require-corp` on each file, a world plays on several threads. Without them it plays on one.
- **The files as they are.** `sources`, `desktop`, `workshop`, `plays`, `code/files`, `version` and `own/of` have names without
  an ending.
  Serve `code/<folder>.zlib` and `play/<folder>.zlib` as binary files. The page decompresses them, so leave
  their HTTP `Content-Encoding` unset. A server that answers a file request with the first page breaks
  the workshop. `tree` is the one that may be missing, and the answer then has to be 404.
- **Types.** `.wasm` as `application/wasm`, and the scripts as JavaScript.
- **A content security policy**, if there is one, has to allow `script-src 'self' 'wasm-unsafe-eval' blob:`,
  `worker-src 'self'`, `style-src 'self'`, `img-src 'self' data:` and
  `connect-src 'self' https://login.microsoftonline.com`. `git_worker.js` is the only file whose programs ask GitHub, and a
  worker goes by the policy that comes with its own file: `default-src 'none'; script-src 'self' 'wasm-unsafe-eval';
  connect-src 'self' https://api.github.com`. So no other part of the page can send a key anywhere but to this website.
- **`/api/self-onboard`** at the same address. Without it a visitor can do everything but set up an account.

`puckc page --serve-existing` sends these headers and types. It has no `/api`, so the setup fails there.

The Workshop restores its layout before first paint and loads the selected folder alongside the editor.
The file picker uses the path list. The language server and compiler load all folders on demand and reuse
those already fetched. `workshop` (2.4 MB) and `site_maker.wasm` come only for who edits the workshop or builds. A server should compress `puckc.wasm` (13 MB) and `sources` (12 MB) and let browsers keep them.
