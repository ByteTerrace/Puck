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
