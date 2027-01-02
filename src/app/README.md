# The app

Puck as an app: the [website](../site/README.md) without a browser. Like it, it opens in the workshop, with the editor,
the compiler and the worlds, and has the language reference, all drawn by Puck. The same pages run on Android, and in a
window on Linux and Windows.

The views, their texts and what they decide are those of the website (`src/site`, [`src/editor`](../editor)). What a
browser does for them there is done here: [`Gestures`](../std/interfaces/gestures.puck) hears fingers and keys,
[`Drawings`](../std/interfaces/drawings.puck) draws, and the sources lie on the disk.

| Folder | What |
|---|---|
| [`pages`](pages/app.puck) | the app itself, the same everywhere |
| [`android`](android/activities.puck) | the window, the touches, the keyboard and the dialogs of Android |
| [`desktop`](desktop/desktop.puck) | the window of a desktop |
| [`unix`](unix/panehosts.puck) | the programs of worlds on Linux and Android, and the wire to them |
| [`fonts`](fonts/LICENSE.txt) | the letters, baked with `tools/letters` |

The pages know two interfaces. [`Stage`](pages/stage.puck) is the window with what the user does in it, and
[`Panes`](pages/panes.puck) is a world that plays in a part of it. A world is a program of its own. It gets its keys and
touches from the app and gives its pictures back, so one that faults takes nothing with it. The app stops and slows it
with a clock that both share ([`PlayClocks`](../std/contracts/playclocks.puck)).

## Files

[`Shelves`](pages/shelves.puck) says what lies where. What the user wrote is under `mine` and is never touched by a new
version. Everything else can be made anew.

## Making it

```
puckc link tools/android tools/site/runtimesources.puck src/site/site_home.puck src/site/site_zips.puck src/site/site_looks.puck src/net/native/curves.puck src/host/linux src/host/gates.puck src/host/faults.puck --platform linux --out-file out/androidmaker
out/androidmaker --site out/site --key <file> --version <number>
```

[`androidmaker`](../../tools/android/androidmaker.puck) builds the compiler, the host and the app for ARM64, packs the
worlds with them and signs `puck.apk`. What a game for the web needs comes from the [website](../site/README.md),
which is made first. No tool of Android takes part. The file of the key is made if it is not there. A
phone takes the next version only with the same key, so keep it, and keep it out of the repository.

One thing needs a class of Java's machine: Android gives what a user chose in a dialog only to a method of a class. The
maker writes that class itself ([`AndroidClasses`](../../tools/android/androidclasses.puck)), and its method is native.

The app of a desktop is the program of `programs/app-linux.sources`. It looks for the files that a page has
(`puckc page`) in the folder `assets` beside it.

## What is not there

- The pages for the account and GitHub, and links that share a world.
- A world under a menu. The system has the world over the page, so the app leaves out the part of it beside a menu that
  lies over it.
- Gamepads on Android. Fingers have buttons for the worlds that `SitePads` in `src/site` knows.
- A screen reader.
- Windows: the pages are the same, and nobody has built or tried it.
