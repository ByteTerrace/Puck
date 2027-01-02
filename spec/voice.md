# Voice

A *circle* is a group of friends who talk and write. [`src/voice`](../src/voice/README.md) has the program and the host,
[`src/std/voice`](../src/std/voice) what both are made of. This is what they say to each other and what they rely on.

## 1. Who knows what

There is no account. A person is whoever holds a key that the others have let in. A device makes its key pair on P-256
when it begins, and the key never leaves it.

A *host* carries everything between the devices and keeps it for those that are away. It is a small program that any of
the friends can run, or somebody for many circles. None of them hears of another. It is not trusted:

| The host knows | It never gets |
|---|---|
| addresses, the keys and short names of devices | names, words, files and their names, pictures |
| which groups there are, who is in each, and which room by its number | what a room is called |
| when somebody says something, and its size in steps | a key that opens any of it |
| who is in a room, and when frames come | what is said, how loud, or where somebody stands |

It can be silent, forget, delay or go away. It cannot read, change or add anything unseen: every entry is signed by a
member and sealed for the others, and frames prove themselves.

The settings show six words under "Is nobody between us?". They come from the authenticator of the epoch (RFC 9420
§8.7), so all members see the same ones at the same time. If two friends who compare them on the phone have different
ones, somebody is between them.

## 2. What it is built from

| For | Published design |
|---|---|
| the keys of a group | MLS, [RFC 9420](https://www.rfc-editor.org/rfc/rfc9420), suite 2 (`MLS_128_DHKEMP256_AES128GCM_SHA256_P256`) |
| keys for one device | HPKE, [RFC 9180](https://www.rfc-editor.org/rfc/rfc9180); HKDF, [RFC 5869](https://www.rfc-editor.org/rfc/rfc5869) |
| frames of sound | SFrame, [RFC 9605](https://www.rfc-editor.org/rfc/rfc9605), suite 4, keyed by an export of the group |
| the connection to the host | `Noise_XX_P256_AESGCM_SHA256`, the [Noise protocol](https://noiseprotocol.org/noise.html), revision 34 |
| pictures that move | H.264 (ITU-T), constrained baseline, by the encoder and decoder of the system |
| the sound | Opus, [RFC 6716](https://www.rfc-editor.org/rfc/rfc6716) with [RFC 8251](https://www.rfc-editor.org/rfc/rfc8251), 48 kHz, 20 ms, 48 kb/s |
| the words of an invitation | [proquints](https://arxiv.org/html/0901.4016), 96 bits in six words |
| a recording | WebM, [RFC 9559](https://www.rfc-editor.org/rfc/rfc9559), with Opus as [RFC 7845](https://www.rfc-editor.org/rfc/rfc7845) §5.1 begins it |

Whatever touches a secret key is done by the library of the system: CNG, libcrypto or WebCrypto. Nothing here multiplies
points or runs AES itself.

A group gives forward secrecy and heals: each change of who is in it makes new keys, and so does each device now and then
by itself. A member who is taken out has the keys of no later epoch, so it reads nothing that is said after. A device
that was away has to have been a member when something was said to read it. So a new friend, and a new device of an old
one, sees what is said from then on. MLS is taken without resumption keys and without changes of the extensions of a
group; a message with either is refused.

## 3. The connection

A device reaches its host by TCP at port 18777, or as a WebSocket ([RFC 6455](https://www.rfc-editor.org/rfc/rfc6455))
at `/puck` with the protocol `puck.voice.v1` at the same port, which is how a page does. Behind the handshake of Noise
each message has its length in front, and its first byte says what it is.
[`CircleWire`](../src/std/voice/circles/circlewire.puck) has all of them and their limits.

Frames of a room go as UDP datagrams at the same port once one has gone there and back, and over the connection
otherwise. A datagram has a number, a count and AES-GCM of its own with a key that the connection gave, so nobody else
can send in the name of a session. A frame is at most 1,100 bytes. With 48 kb/s and all fronts a voice takes 9 KB a second.
The host passes frames on in a thread of its own, so they wait neither for its disk nor for words or files.

A host answers to IPv6 and IPv4 at that port, and to IPv4 alone on a system that has no IPv6. Nobody whose only address is
one of IPv6 reaches it then. A host that does not get its port says why and ends.

A device looks for a lost host again after 1 s, 2 s and so on up to 30 s, and at once while somebody looks at the
program. It says again what has no answer yet. An entry that comes twice counts once.

A device knows its host by the key that it met there first, and hangs up on any other. In the last message of the
handshake it says the newest and the oldest version that it speaks, and for which circle it comes. The newest version
that both know counts. What a host does not know it refuses with `unknown`, and the connection goes on.

### A host that is behind

A group has a *mark* after each entry: the first 16 bytes of the SHA-256 of the mark before it, the number of the entry, its
second and its own SHA-256. The mark after the last change is the *root* of the epoch. Who asks for entries says the
number and the mark of its last one. If the host has another mark there, or does not have that entry any more, it
answers with its epoch, root, number and mark. Of the two, whoever has the higher epoch counts, or in the same epoch the
higher number:

- **The device:** the host was put back to an older copy. The device says how far the group is and who is in it, and the
  host goes on behind that in a new file. Words of the time between are only on the devices that had them.
- **The host, with the same root and at most 64 entries missing:** the device goes on from there without them.
- **The host otherwise:** the keys of the device are of no use, and the others let it in anew. It keeps what it has until
  then, because a host can be wrong.

Putting a host back to an older copy puts its members back too. Somebody who was removed since then is a member again,
and somebody who joined since then is not. Words that no device has are lost. The host keeps no list of removals beside
the copy, since a copy can be put back for exactly this. If a device that is ahead connects, its state counts, as above.

### Limits

Everything that arrives is untrusted, from the host too. No length that a peer names is taken from a heap: all room is
there from the start.

| Of a host | |
|---|---|
| circles | 1, or `--circles`; 1,024 of them in memory at a time |
| connections | 536, or 4,096 with several circles; 8 from one address that have not shown yet whose they are |
| connections with a key that no circle knows and that wait at no door | 1 minute each; a quarter of all connections; when hardly one is free, the oldest unknown one goes |
| devices and groups of a circle | 512, 1,024 |
| invitations, strangers at the door | 16, 8; a stranger waits for 30 days |
| a message, an entry | 60,000 and 57,344 bytes |
| what a device can say | 4 MB at once and 1 MB in a second behind that; more ends the connection |
| what waits for a device | 192 KB on the connection, 64 pieces of mail on the disk |
| what was said in a circle | 1 GB; then the oldest part of its largest group goes |
| files and mail of a circle | 64 MiB for each, 8 GB for all or `--files`, and each counts as 4,096 bytes at least; 65,536 files; they stay for good or for `--days` |
| a handshake | 10 s |
| datagrams that wait for the host | 4 MB, or as much as the system allows: `net.core.rmem_max` on Linux |

A device has 64 people, 32 rooms, 8 groups, 32,768 lines and 8,000 bytes in one message. Older lines go first.

## 4. Coming in

An invitation is 96 random bits with the address of the host, as a link or as six words. It works once and for one day.
The host knows a hash of it, by which it lets one stranger wait at the door. The stranger proves with a key from the
secret that its own key goes with it, and any member's device that is there opens. Everybody sees who came in.

The first invitation is made by a new host, which prints it. Who comes in by it begins the circle. The host draws 16 random
bytes as the number of a circle, and tells them to whoever comes in.

With each invitation the host keeps a note of 32 bytes that only the words open. It says whose device is invited, or
nobody's for a friend, and the host cannot tell the two apart. A new device proves that as well. Each device is a member of its own, with the
same person behind it. Any member can take somebody out, and everybody sees that as well.

## 5. Rooms and words

All words are in one group, so everybody in the circle can read every room. Two alone have a group of their own. An entry
says, sealed: a text with a room, an answer to another one and its files; a room and its name; who somebody is; how far
somebody has read; that something is taken back or said better, which only counts from who said it;
how somebody has arranged the parts of the window, which only the other devices of the same person take.

The host puts the entries of a group in one order and numbers them. All devices take them in that order, so all have the
same history.

A device keeps its keys and the words in files that are sealed with AES-GCM. The key for that is held by the system for
this user (DPAPI, the keyring), or by the browser in a form that cannot leave it. Where there is no such place it lies in
a file of the user, and the settings say so.

### What is kept, and when it cannot be read

"There is none" and "it cannot be read" are two answers, and only the system's own word for the first one lets anything
begin. No permission, a share that is away, a file that another program holds, one that is cut short, damaged or of
another version: with any of these the program or the host **does not open the folder, says why, and writes nothing**.
What cannot be read today can often be read tomorrow, and with a new key nothing of the old would ever open again.

| File of a device | Made or written | If it cannot be read, or is missing beside others |
|---|---|---|
| `key` | once, where none of the others is, under a name that nobody has yet | refused |
| `device`: own keys, friends and their keys, groups, rooms, how far it has read, what waits to go out, the arrangement | as a whole | refused, also if only `words` is there |
| `words`: the history | behind what is there; as a whole if something was taken back | refused if it is shorter than it was when `device` was written |
| `picture`: settings | as a whole at the end | left alone until the next start, and the user is told; one of another form is copied to `picture.old-1` first |

| File of a host | Made or written | If it cannot be read, or is missing beside others |
|---|---|---|
| `key`, `first` | once | the host does not start |
| `begins/<name>`: an invitation that begins a circle, then the number of that circle while it is begun; `doors/<name>`: to which circle one leads | as a whole; once | nobody comes in by it |

Each circle has a folder `circles/<number>` with all that is its own. It can be copied and put back alone.

| File of a circle | Made or written | If it cannot be read, or is missing beside others |
|---|---|---|
| `state`: devices, who is in which group, invitations | as a whole | the circle does not open, and the others do |
| `groups/<group>-<first>`: the entries from that number on | behind what is there | the same, if less is there than `state` says |
| `groups/<group>-<first>.at`: where each of them begins | behind what is there | it is made again |
| `mail/*` | one for each piece | it stays, and the later ones wait behind it |
| `files/*` | once for each name, then behind what is there | a part for it is refused |
| `packages/*` | one for each package of a device | nobody begins to talk with that device alone until it has left new ones |

- What is written as a whole goes into a new file beside the old one, is brought to the disk, and takes its place in one
  step. If the program or the machine stops in between, the old one is there.
- `words` is written before `device`, so after such a stop a device reads the last entries once more and never one too few.
  A last part that is not whole is set aside with the file as `words.old-1`, and all before it is there.
- An invitation makes one circle. A folder of a circle with no `state`, `groups`, `mail`, `files` or `packages` holds
  none: the host says so and passes over it.
- An entry is on the disk before anybody hears of it, and its mark shows whether it is whole. If the machine loses its
  power, what was written of the next one is passed over. For a change of a group the host writes `state` first, with
  what was so before, and goes back to that unless the entry is there and its mark is the root of the new epoch.
- An entry that the host could not bring to its disk nobody hears of. The host says that it is full, and what somebody
  wrote waits with who wrote it and is offered again every 5 seconds.
- While something new cannot be kept, a red bar says so and why, and it is tried again every few seconds.
- One program works with a folder at a time. A second one says that and ends, as does a second tab of a page.

A page keeps the same files in IndexedDB. If the browser has lost the key that seals them, they are refused like any other.
`keeping_trials`, `circle_trials` and `host_trials` in [`tests/voicetrials`](../tests/voicetrials) hold all of this.

## 6. Files and pictures

A file is sealed in pieces of 32,752 bytes with AES-256-GCM under a key drawn for it. The nonce is the number of the
piece, and the name and the size are sealed along with each, so no piece fits elsewhere. The host has it under 16 random
bytes. The key, the name and the size go with the words. A file is up to 67,000,000 bytes.

Whoever sends a picture sends a preview of at most 400 × 300 pixels with it, packed as
[QOI](https://qoiformat.org/qoi-specification.pdf). That is all that shows by itself, and
[one small reader](../src/std/faces/previews.puck) is all that meets it. The picture itself is never given to a decoder
of the system unasked. What is saved goes into the folder for downloads under a name without folders, devices or signs
that a system takes for something else, and is never opened. On Windows it has the mark of a file from the internet.

## 7. Sound

Blocks of 10 ms go through this chain, each part of which can be turned off:

1. the echo of what the loudspeaker plays is taken out, by filters in the frequency domain and what they leave over;
2. steady noise is taken out;
3. the voice is brought to an even level;
4. what is no voice does not go out, or without the key if somebody talks by a key.

A frame says, sealed: when it was said, how loud, where the sender stands if that is in a world, and the packet, filled up
to 24 bytes so that its length tells less. Once a second, and at each change, a device says whether it records, is muted
or hears nobody. While it stands in a world it says where ten times a second, also when it is silent.

The devices and the mix are those of [the engine](input.md#the-mix): the voices and the world beside the circle are one
sound before it gets to the loudspeaker. So the echo that is taken out has the world in it, and friends do not hear it through
the microphone. A recording has the voices alone.

Who hears waits as long as frames come unevenly, but no longer. A frame that is missing is made from the next one if that
has it (Opus calls it FEC) and is made up otherwise. Two clocks are never the same, so each voice plays up to 1 in 200
faster or slower.

### Screens and cameras

Who shows something says so, and nothing is packed or sent until somebody watches. A picture has 1280 × 720 pixels at most,
15 in a second with 1.5 Mbit, and goes in pieces of 1,024 bytes as frames of the same room, sealed like the voice. They
have the number of the picture, their own and how many there are, and whether the picture can be seen without another.

Each picture says only what is different from the one before, so none may be missing. Who watches asks for pieces that did
not come, 25 ms after the last one that did and every 90 ms, and the ones behind wait. Who shows keeps the last 8 pictures
for that. After 400 ms it goes on with the next whole one, or wants one. At most 512 pieces wait to be put together, a
picture has 256 at most, and 8 are put together at a time.

The pictures of others are unpacked by the system, for there is no other way, and only when the user has pressed *Watch*.
On Linux only a page shows and sees them.

### How long it takes

| From the mouth to the ear | ms |
|---|---|
| the microphone gives 10 ms | 10, and what the device adds |
| a frame is collected and the encoder looks ahead | 20 + 6.5 |
| the way there | half of a ping to the host, for each side |
| waiting for uneven frames | 5 to 45, as the network is |
| the loudspeaker holds some ahead | 20 to 30 on Windows, 28 to 40 on Linux, and what the device adds |

The aim is under 100 ms beside the network. Without the devices, from sample to sample, two programs on one machine take 56
to 61 ms.

## 8. In a page

A page is the same program as WebAssembly, and has the same circle. The browser gives it a canvas, words, WebCrypto, a
WebSocket and an audio worklet that holds two blocks. It asks for the microphone without the browser's own processing,
because the program does that alike everywhere. It has no datagrams, so a lost packet holds up the ones behind it.

A page needs a [secure origin](web.md#12-browsers): `https`, or this machine. From there it reaches a host
only by `wss`, so a host for pages elsewhere stands behind a server that has a certificate.

## 9. Voices in a world

A world and the voice program of the same machine write each other [letters](input.md#9-datagrams-between-machines), which
are input of a tick. So a recording has all of it, and a replay ends in the same state without a voice. The engine knows
nothing of this. [`Nearby`](../src/std/voice/nearby.puck) is the side of a world, and
[`clearing`](../worlds/clearing/clearing.puck) a world that uses it.

The program listens at UDP port 18778 of this machine alone. Numbers of 16 bits have their higher byte first. Both
letters begin with `P`, `V`, 1 and a byte that says which one it is.

| From a world: 1 | |
|---|---|
| u8, 16 bytes | how the world calls itself |
| i16 × 3, u16 | where its player stands in 1/256 m, and a zone |
| u8 n, then n times | u8 friend, u8 loudness in 1/128, u8 side + 128 from 1 at the left to 255 at the right, u8 how muffled |

| From the program: 2 | |
|---|---|
| u8 n, then n times | u8 friend, u8 with 1 for speaks and 2 for has a place, u8 level, u8 color, i16 × 3 and u16 as above |

The answer goes to where the letter came from, with nine friends at most and the next ones in the next answer. A few
letters a second are enough. A world that is silent for two seconds has gone, and everybody is heard as without it.

A world is an untrusted guest. It gets no answer, and changes nothing, until the user has allowed it. Then it learns who
speaks by a number and a color, never a name or a word. It decides how loud a friend is, up to what the user has set.
