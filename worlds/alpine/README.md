# Puck Pinball

Run `out/puckc run worlds/alpine --msaa` from the checkout root. This uses the
native Vulkan card. Omit `--msaa` for one sample per pixel. The software card's
triangle pool cannot hold this table.

Use a compiler built from this checkout. The table reads the font atlas from
a shader callback, which needs the compiler's fixed-field relocation for callbacks.
To build a local Windows executable in PowerShell, leaving the seed alone, run

```powershell
$sources = Get-Content programs/compiler/Windows.sources
bootstrap/seed/puckc link @sources --platform windows --out-file out/puckc.exe
```

Hold Launch to 100%, release it, then hold the right flipper. The ball runs
the outer orbit and settles on the raised bat. Let it roll down. Flip again
as it reaches the gold band. The magnet in the left pocket carries the ball
to the high wire on the right. Keep the right flipper raised to catch the return.

| Action | Keyboard | Gamepad | Mouse or touch |
| --- | --- | --- | --- |
| Launch | Space | South face button | Hold Launch and release |
| Flip | Shift keys or left and right arrows | Shoulders or triggers | Mouse buttons or touch either half |
| Nudge | Z, up arrow, slash | Left stick | Nudge button |
| Pause | P or Escape | Start | Pause |
| Practice | F | West face button | Practice |
| Inspect | I | Back | Inspect |

In inspection, select Table, Lift, Train or Flippers with 1–4 or the shoulders.
Drag to orbit and scroll or pinch to zoom. **Run lift** (D or the south button)
rehearses the transfer. Choose **Play** to return. Practice alternates the two
inlanes after drains. Leaving practice restores the game.

## The table

Three balls. Each has one eight-second save. Nudging too often tilts the
cabinet, disabling the flippers, scoring and save for that ball.

| Shot | Points |
| --- | ---: |
| Slingshot or bell | 120 or 250 |
| Outer orbit | 1,000 |
| Each drop target | 500 |
| Complete the target bank | 3,000 bonus |
| Magnet pickup and transfer | 1,200 then 3,500 |
| Complete the wire return from either route | 1,800 |

The right ramp needs enough speed to crest the bend. A weak shot rolls back
without a return award. The train runs on its own line behind the playfield.

## Reproduce a shot

Use `out/puckc run worlds/alpine --headless --paused --console --out out/shot`
with an unused output folder. A headless run has no Vulkan card, so omit
`--msaa`. Send this as one line. The final score should be 7,500.

```text
resume at(5, alpine.press(keys = 4, ticks = 54)) at(59, alpine.press(keys = 2, ticks = 180)) at(282, alpine.press(keys = 2, ticks = 330)) at(611, Cabinet.game.score) pause
```

Moving the third press to tick 283 also makes the shot. Use `quit` to end the run.

## Model data

[Post](post.puck) advances the ball and switches twelve times per tick.
[Cabinet](cabinet.puck) handles input and sound. [Foundry](foundry.puck)
projects and shades the moving parts. [Panel](panel.puck) draws the controls.
The lettering in [AlpineType](alpinetype.puck) was baked from DejaVu Sans
with `tools/letters` at 32 texels per em and a four-texel distance band.
See the [font licence](DejaVu-LICENSE.txt).

The three data files are zlib blocks of up to 128 KiB. Each is stored as
base64 preceded by a four-character base64 encoding of the text length in
three little-endian bytes. The loader checks exact lengths, checksums and
triangle indices. The world needs no separate asset server.

* `points.b64` stores four words per vertex. The first holds X and Y biased by
  32768, the next holds Z, a seven-bit part number, a scale bit and normal X.
  The third holds normal Y and Z. The fourth holds RGB and finish. Distances
  are sixteenths of a millimetre on the mechanism and quarters on the mountain.
* `faces.b64` lists 32-bit vertex indices in triples for the opaque model,
  shared fir mesh and translucent chute, in that order.
* `enamel.b64` holds the 610 by 1,130 playfield print. Each word packs two
  RGB565 pixels, red in the low five bits.
