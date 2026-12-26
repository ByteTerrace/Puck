# Presenter

How a window shows several things at once, and how they trade places. The voice program has it. A world in the corner of
a circle and a circle around a world are the same parts in other places. The [router of the hands](input.md#who-has-the-hands)
decides who gets what a player does, and this says where things are and who draws them.

## 1. Parts and places

A window is a tree ([`Docks`](../src/std/faces/docks.puck)) of areas that are cut in two, beside each other or one below
the other, with a share in thousandths. Each leaf holds one part. A part can be put at any side of any other, trade with
another, get another share, go away and come back. At least one is there.

The same tree in the same window gives the same places, so an arrangement is kept as its bytes. There is one for narrow
windows, one for usual ones and one for wide ones, by the width in units of 1/96 inch after the scale of the user: below
640, below 1,500, and above.

The user arranges by dragging the edges, by Ctrl+Shift+L or Ctrl+Alt+A and the arrows, by holding the button with the
sign of the maker on a pad, or with a finger. While parts are being moved, nothing else can be hit.

## 2. Two sorts of surfaces

- A *view* belongs to the program. It says each time all that is to be seen, as a list of areas, words, pictures and
  lights ([`Painters`](../src/std/faces/painters.puck)). The list is cut into tiles of 64 pixels, each with a digest, and
  only tiles with another digest are painted and shown. A still picture costs nothing.
- A *world* is a program of its own with a window of its own. The presenter finds it by its class, takes its frame away
  and says where it lies. It never touches its picture.

| | A world that comes in |
|---|---|
| Windows | a window of the class `Puck`, right in front of the own window and moved with it. It is no child, since Windows would join the input of both and a world that hangs would hold up the talk. |
| X11 | a window with the `WM_CLASS` `puck`, put into the own one. The server gives it back if this program ends. |
| a page | the [page of worlds](../src/puckc/README.md#a-page-of-the-web) in the folder `worlds` beside it, in a frame over the canvas |

A world never learns that it is a part, only how big its window is, as ever. It gets its frame and its place back when it
is let go, and goes on in any case.

## 3. Trading places

The main place belongs to the bigger one of the world and what is written. *Trade* lets those two change places. Twice is
as before. A world that runs beside comes in by the first trade. Either side can have the whole screen: then the world is
all there is, with a strip above that says who speaks, or the circle is.

- The world has its new place in the next picture. The parts of the program glide there for 120 ms, or jump if the user
  wants nothing to move.
- Nothing restarts, nothing is loaded and no sound stops.
- The hands go to the main place with it.

The keys are the player's as [`Parts`](../src/std/hands/parts.puck) has them: Ctrl+Alt with Enter to trade, M to mute, N to
deafen, A to arrange and Escape to go back, and the button with the sign of the maker. While a world is in or somebody
talks they count whoever has the keyboard. A system that lets nobody do that (Wayland, a page without the focus) keeps
them to the own window.

A pad is heard by every program at once. So here it counts only while the own window has the hands, but for those controls.

## 4. Sound

While somebody talks, the voice program [mixes](input.md#the-mix) the voices and the sound of the world beside the circle.
That does not change when they trade places, so nothing is heard of it. The world comes out of the loudspeaker that was
chosen for the voices then. At the beginning and at the end of a talk the world goes from one program to the other, with a
gap of less than a tenth of a second. While nobody talks, and for a world that is not in, each program plays by itself and
the system mixes them, as it does with every other program.

A world never gets the voices. It says with
[letters](voice.md#9-voices-in-a-world) how the voices come from its places, if the user lets it.

## 5. Use

- What people do each day takes one action from anywhere: talk, mute, write, trade.
- Everything works with a mouse, with keys alone, with a pad alone and with a finger, by one list of what can be hit.
- What can be hit is at least 22 units high, and 30 or more for all that is used often. The user scales all of it from 50 to 300 percent.
- A press counts where it ends, if that is where it began.
- From a press to the picture less than 16 ms. The program measures this, and `times` in a script tells it.
