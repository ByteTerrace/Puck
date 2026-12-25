# The snow globe

A world made on Christmas morning of 2026, for the joy of it.

In the glass stand the three holiday firs that the old Gallery set on its level 0 "for the owner to judge": the lit
one, the tall one with more bulbs, and the one of glass fibres. They wait here until the Gallery comes across.

```text
puckc run worlds/snowglobe
```

Every 20 seconds the globe turns head over heels, as a hand would turn it: the water goes round with the glass and
takes the snow along, and then it snows again. Any button of a gamepad turns it at once. The left stick is a draught.

A penguin lives there, for the machine that runs Linux. It goes to and fro on top of the snow, stops now and then to
look at it, and kicks up a flake where its foot comes down. When the globe stands on its head it holds on to the floor
and throws up its flippers. Its scarf has the colour of the Steam Machine's bulb.

What is simulation and what is not:

- The snow is simulation. A flake's type says that it never leaves the glass, and the checker holds every assignment
  to that. The heaps on the floor, the turn of the globe, the way of the penguin and the brightness of each bulb are simulation too, so after
  any number of ticks the same flakes lie in the same places on every machine: `puckc states` plays ten minutes of it
  and compares what it holds with [spec/states.txt](../../spec/states.txt).
- The waddle of the penguin, the six arms of a flake, the colours that run along the fibres, the beat of the star and the light of a window on
  the glass are presentation.
- The fox in front is presentation too. Whether it watches or sleeps it reads from the heaps of snow.
- The handheld in the snow on the right, for the Deck, is presentation as well. On its screen is this globe with the
  same flakes and the same turn, and in that one lies a handheld. The rings of its sticks are as bright as the Deck's
  bulb.

The four largest bulbs hang lowest on the tall fir: one for the Deck, one for the Steam Machine, one for the 2060 and
one for the 4070, which built this compiler together.
