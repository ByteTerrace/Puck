# Voice

A place where friends talk, write and show each other things: no account, nobody in between who can listen, and a world
beside it or around it. [`spec/voice.md`](../../spec/voice.md) says how it is kept private and what goes over the
wire, [`spec/presenter.md`](../../spec/presenter.md) how the window works.

## Make the programs

From the root of the checkout, for Windows:

```
bootstrap/seed/puckc link src/voice/app src/voice/engine src/voice/ways/win src/os/soundlinks.puck src/os/soundways.puck src/os/win/winsounds.puck src/std src/net/native src/host/gates.puck src/host/faults.puck src/host/win --platform windows --out-file out/voice/voice.exe
bootstrap/seed/puckc link src/voice/host src/std src/net/native src/host/gates.puck src/host/faults.puck src/host/win --platform windows --out-file out/voice/voicehost.exe
```

For Linux:

```
bootstrap/seed/puckc link src/voice/app src/voice/engine src/voice/ways/linux src/os/linux/linuxgamepads.puck src/os/soundlinks.puck src/os/soundways.puck src/os/linux/linuxsounds.puck src/std src/net/native src/host/gates.puck src/host/faults.puck src/host/linux --platform linux --out-file out/voice/voice
bootstrap/seed/puckc link src/voice/host src/std src/net/native src/host/gates.puck src/host/faults.puck src/host/linux --platform linux --out-file out/voice/voicehost
```

## Five minutes

1. One of you runs the host, best on a machine that is always on:
   `out/voice/voicehost circle --name friends.example`. The name is the address by which the others find that machine.
   It shows an invitation.
2. That one starts `out/voice/voice`, writes a name, puts the invitation below it and comes in.
3. *Invite* at the top of the friends copies an invitation for one friend. It works once, for a day. Send it by
   whatever you have, or read the six words out.
4. The friend starts the program, writes a name and puts in the invitation. A device of anybody who is in has to run then.
5. *Talk* at a room, and you hear each other. Under *Settings*, *Hear yourself* tries the microphone first.

Compare the six words at the end of the settings once, by phone. If everybody has the same, nobody is between you.

*Show* lets the others see your screen or your camera if they press *Watch*, and *Record* writes what is said into a file
with your downloads. Everybody in the room sees both.

### What to allow

- For the host: port 18777, TCP and UDP, in the firewall of that machine. Behind a router the same port has to go on to
  that machine. Windows asks at the first start; allow private networks.
- For the program: the microphone, and the camera if you show it.
- On Linux: `libssl.so.3`, `libX11`, `libpangocairo` and `libasound`, a keyring for the keys (`libsecret`), and `zenity` or
  `kdialog` for choosing files.

`--near` keeps the host on this machine, `--files 20` lets a circle keep 20 GB of files there, and with `--days 30` a
file goes after 30 days. `--circles 50` has the host take 50 circles.

### Try it alone

```
Start-Process out/voice/voicehost 'out/voice/try-host --near'; out/voice/voice out/voice/try-me
```

Come in with what the first window shows, open *Settings* and press *Hear yourself*. For three seconds it listens to the
microphone, and then it plays that back as your friends would get it: without the noise of the room, and at an even level.

## If it does not open

"What is kept here cannot be opened" means that everything is still there and that nothing was changed. The line below it
says why, and *Try again* looks once more.

| It says | Then |
|---|---|
| no permission | give your user the right to read that file again |
| another program has it open, or works with the folder already | close that one: another window of this program, a backup, a sync |
| the system does not open the key | sign in as the user and on the machine where you began, and open the keyring |
| it is missing, or not whole | put back the last copy of the **whole folder**; one file alone does not fit the others |
| nothing can be written there | make room, or give your user the right to write |

Never delete `key`: without it nothing in that folder opens again. If there is no copy, move the folder away, begin anew, and
let a friend invite you as a new device. What was said from then on you see again, and the friends still have the rest.

The folder is `%LOCALAPPDATA%\PuckVoice` on Windows and `~/.local/share/puckvoice` on Linux if you name none. Copy it while
the program is closed. The host has all in the folder that you gave it, and says the same things in its terminal. A new key
for it would make a stranger of it to everybody, so it never makes one there. `voicehost <folder> --once` only looks whether
all opens.

## Keys

| | Keys | Pad |
|---|---|---|
| mute, deafen | Ctrl+Alt+M, Ctrl+Alt+N | X, Y |
| trade the world and the circle | Ctrl+Alt+Enter | the button of the maker, or View |
| move parts | Ctrl+Shift+L | hold View |
| find words | Ctrl+K | |
| open a room, talk there | Ctrl+1 to 9, with Shift | A |
| one side on the whole screen, and back | F11, Escape | |
| bigger, smaller | Ctrl++, Ctrl+- | |
| from part to part, from thing to thing | Tab, arrows | shoulders, cross |

Ctrl+V sends a file or a picture that was copied, and files can be dropped on the window.

## With a world

Start a world, such as `puckc run worlds/clearing --network`, and trade: it comes in. In the
[clearing](../../worlds/clearing/clearing.puck) friends hear each other by where they stand, after you have let it.

While you talk, this program plays the world as well, by the loudspeaker that you chose under *Settings*. So a world that
came from the loudspeakers of the desk goes to your headset with your friends, and back when the talk ends.

## In a page

Link `src/voice/app src/voice/engine src/voice/ways/web src/os/soundlinks.puck src/os/soundways.puck src/os/web/websounds.puck src/host/web/host/sounds.puck src/std src/net/web src/host/gates.puck src/host/faults.puck src/host/web/os.puck`
for `--platform web` as `voice.wasm`, and put `ways/web/index.html` and `voice.js`, `src/net/web/net.js` and
`src/host/web/system.js` beside it. What `puckc page` writes goes into `worlds` there, if worlds are to come in. The
server has to give the page by `https` or on this machine.

## What is where

| | |
|---|---|
| [`app`](app) | the window: what is seen, what a press does, and scripts for trials |
| [`engine`](engine) | the threads, the disk, files on their way, recordings and letters with worlds |
| [`ways`](ways) | what each system has: a window, words and the windows of worlds |
| [`SoundWays`](../os/soundways.puck), [`Mixes`](../std/sounds/mixes.puck) | the microphone, the loudspeaker and what is heard, for all of the engine |
| [`host`](host) | the host of circles |
| [`src/std/voice`](../std/voice) | Opus, circles, and the sound of a room |
| [`src/std/faces`](../std/faces) | painting, the tree of parts and previews |
| [`tests/voicetrials`](../../tests/voicetrials) | trials with published numbers, chance and several programs |
| [`tests/soundtrials`](../../tests/soundtrials) | trials of the devices with a made-up sound card |
