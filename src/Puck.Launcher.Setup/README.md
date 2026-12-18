# Puck.Launcher.Setup

Puck.Launcher.Setup is the installer. A player downloads one file, opens it and
plays. It installs the newest release of a channel, makes the icons, puts Puck into
the Steam library where the system offers a way, and opens the game. The same
program updates an install, collects its logs and removes it.

It carries no installation logic of its own: it runs the launcher's ordinary update
chain (`UpdateService` with the attestation verifier, the content-addressed stager
and the applier) against an install root, then lays the stub beside the install's
release record.

## What a player does

| On | Steps |
|---|---|
| Windows | Download `Install-Puck.exe` from the channel's page and open it. |
| Steam Deck and other Linux desktops | In Desktop Mode, download `Install-Puck` and open it from the Downloads folder. The desktop asks once whether to start it: press Continue. On SteamOS, Puck is then in the Steam library with its artwork. |

A window shows the progress (`SetupWindow`: the system's own task dialog on
Windows, Zenity on Linux), and no console appears. After that Puck updates itself:
a running release looks for the next one every few hours and installs it beside
itself, and the next start opens it.

| Where | What |
|---|---|
| `<Puck folder>/player` | The official install; another channel's is `player-<channel>`. |
| `<Puck folder>/saves/<channel>` | Characters, worlds and settings. A local build keeps its own in `world`. |
| `<Puck folder>/logs/<channel>` | The log of each run, the installer's included. |
| `<Puck folder>/caches/<channel>` | What the game makes on this machine, such as the shapes it bakes; uninstalling removes it. |

The Puck folder is `%LOCALAPPDATA%\Puck` on Windows and `~/.local/share/Puck` on
Linux. Each run's log is one file there, named for when it started and what ran
(`play` for the game and its launcher, `setup` for this program); a log opens with
the version, its commit, the system, the GPU and the saves it opened. Nothing is written elsewhere but the icons and, on SteamOS, the library
entry's artwork.

## Usage

```text
Puck.Launcher.Setup                       install Puck, or update the install it is run from
Puck.Launcher.Setup --check [<file.json>] exercise a private copy and write the findings
Puck.Launcher.Setup --report [<file>]     collect the logs into one file to send
Puck.Launcher.Setup --uninstall           remove Puck; your saves stay
Puck.Launcher.Setup <address> --channel <name> --trust <root key fingerprint> [--test]
```

`--help` lists the rest: `--to` for another install folder and `--data` for another
folder for all it writes (saves, logs and caches), `--no-shortcuts`,
`--window`, and what hosting machines pass. Exit 0 means it is done, 1 that nothing
could be installed, removed or collected, and 2 a usage error.

`--report` writes `puck-report-<date>-<time>.zip` in your home folder: the last
runs' logs and what the install says about itself, never saves, keys or passwords.
Send that file. The installer that does this is in the install itself, beside the
game (`Puck.Launcher.Setup.exe` in `%LOCALAPPDATA%\Puck\player` on Windows,
`~/.local/share/Puck/player/Puck.Launcher.Setup` on Linux).

## Checking the installed release

Run the Setup beside the installed stub. On a Deck in Desktop Mode, for a channel called `test`, run

```sh
~/.local/share/Puck/player-test/Puck.Launcher.Setup --check
```

In PowerShell, run

```powershell
& "$env:LOCALAPPDATA\Puck\player-test\Puck.Launcher.Setup.exe" --check
```

Allow about a quarter of an hour, space for a private copy of the current release and room for an
offered update. The default report is `puck-check-<date>-<time>.json` in the home folder. An explicit
path must be unused. Keep the two presented Gallery PNGs beside it. Exit 1 means a failure, 2 means
invalid arguments and 3 means a prerequisite was missing with no measured failure. A missing update or
permission to wake is reported as blocked. Exit 0 means the automated checks completed.
The update row needs a release newer than the installed one. Run the check after the channel
publishes it and before the game installs it on its own while it runs. After that, nothing newer
is offered.
The report includes device names, paths, log excerpts and game images. Review it before sharing.

Setup reads the installed subscription, release state, stub and selected version. It copies only the
files whose bytes the version's install record pins. Runs write shade-set hints, pipeline caches and
compiled worlds into the version folder, and a first start must not inherit them. The install row lists
every file left out, including any shipped file that has changed. It runs the copy in temporary storage
with private state, caches, logs and bundle extraction. The private
channel points at an empty directory while playing. Only the explicit update probe uses the
pinned source and ordinary verifier, rollout, staging and activation. It asks the stub to start
the copy again and compares the running player's version with the verified offer. No icons or
Steam entries are created. Interrupt with Ctrl+C to request teardown.

* The first Gallery launch uses the player window. The repeat requests the selected profile's
  frame bar. Both request Vulkan. The first starts with empty private Mesa and Puck pipeline
  caches. The report records the file counts before each start. Other driver caches may be warm.
  A responsive world answers a camera query at a tick after the engine is ready. A drawn world
  whose simulation has not yet stepped does not count, and the two times can differ by seconds.
* Startup measures the wait image from window open (2 seconds) and a drawn world that answers
  a tick-fenced camera query from stub launch (30 seconds first, 15 repeat). The player reports
  first-frame and draw times on its process clock. Setup adds the elapsed time to the stub's
  launch announcement. A wait-screen log is evidence of presentation within Puck only.
* Each start retains the wait stages and two minute summaries. The repeat samples 600 consecutive
  host iterations at rest, compares their intervals with the profile period, and reports missed
  slots, stalls and tails. A frames pass means the sample was collected at the bar. Delivery
  remains unknown and qualification is withheld until presentation feedback is validated.
  The full frame summary preserves outstanding work, including lighting debt. Render grid readings
  are snapshots. Memory checks compare peak and settled pool charges with the selected profile.
  A partial sample retains the current and peak values and fails the settled-memory check.
  Tick response, an active first seat and a drawn world are a playability proxy. Background
  refinement may still be visible in both images.
* The embedded `input.json` world has its own identity, movement and look bindings. It opens
  physical input to enumerate controllers. Linux adds a named virtual pad through `/dev/uinput`.
  Windows drives the sticks with `player.signal`. Both measure horizontal movement and camera yaw.
  Synthetic touch and mouse probes read the resulting contacts and pointer state. A mouse signal
  joins the next tick, so the probe reads the pointer 24 ticks later. These probes start at the
  world's own touch and mouse doors, not at the operating system's devices. Physical hardware,
  Gaming Mode, haptics, tilt and feel need hands-on testing.
* **Sleep can suspend the whole machine.** Linux only requests it when it can arm a 30-second wake
  alarm and ask systemd without prompting. The check compares clocks including and excluding time
  asleep and drives the same running player's sticks again. A suspend that systemd accepts but the
  machine does not perform within 12 seconds is blocked, since it tests nothing about the game. The
  wake alarm needs `CAP_WAKE_ALARM`, which an ordinary desktop user such as the Deck's lacks, so
  there the row is blocked.
  Windows has no automatic wake probe.

### Steam Deck review

The report separates the [compatibility review](https://partner.steamgames.com/doc/steamhardware/compat)
from [Valve's recommendations](https://partner.steamgames.com/doc/steamhardware/recommendations).
The review requires default controller access throughout, matching glyphs, controller text entry
and launcher navigation, and no device incompatibility warnings. A non-Steam build can provide
its own controller-only text entry in the user's language. Check mixed input for flickering prompts.
At 1280×800 the smallest characters must reach 9 pixels and be legible at 30 cm. Aim for 12 pixels
and adjustable size and contrast. Valve prefers 1280×800 or 1280×720 and requires 30 fps at
800p by default. Puck's Deck profile specifies 45 Hz. Vulkan and offline single-player access are
recommendations. A disconnected update source tests only part of offline operation.

[Valve's FAQ](https://partner.steamgames.com/doc/steamhardware/steamdeck/faq) recommends an FPS limit for
battery life and warns that Wi-Fi disconnects during suspend. Protect saves before sleep.
[SteamOS 3.2](https://store.steampowered.com/news/app/1675180?emclan=103582791470732252&emgid=3113681800616502472)
describes adjustable refresh and the 40 Hz trade-off. These are user settings. The check leaves
the panel and power policy alone.

## Whom it trusts

The official release's address, channel and root key are built in
([`official-release.json`](../Puck.Launcher/Release/official-release.json), read by
`OfficialRelease`). An install that names nothing asks no server whom to trust, and
reads the official channel over `https` alone. While nobody has confirmed that key,
the installer installs no official release and none is published.

Any other channel is trusted only for the root key fingerprint the person names
with `--trust`. Plain `http` needs `--test` as well, which marks the install a test
wherever it names itself: its icon, its library entry and its log. No other key can
carry the official channel's name.

A file handed out for a channel carries that channel at its own end
(`SetupChannel`), so opening it needs no arguments. `puck channel serve` hands out
such files.

Every later run verifies against the key the install root pinned
(`ChannelSubscription`). A test install follows its channel to another address when
the key is the same; any other change of address or channel is refused.

`puck channel release` publishes this project self-contained, one file for each
platform, into a release's `launcher/`.

## Documentation

📚 [Launcher](../Puck.Launcher/README.md) · 🛠️ [Stub](../Puck.Launcher.Stub/README.md) · 💾 [The person's saves](../../docs/reference/install-record.md#the-persons-saves) · 📦 [Release commands](../../docs/reference/cli.md#puck-channelrelease-channel-trees)
