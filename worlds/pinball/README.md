# Eclipse

Light both red suns, then shoot the scoop between the posts. The gold ball
joins play for up to 12 seconds. Losing either ball ends the bonus.
The survivor stays in play.

Hold **A** to pull the plunger. Release to launch. Use **LB** and **RB**
for the flippers. Catch a slow return by holding a flipper up. Lower it
to let the ball roll towards the tip, then press again. An early contact
sends the ball across the table. A later one aims up the middle.

Connecting a gamepad ends the demonstration and takes over the current ball.
Disconnecting releases the controls without restarting the demonstration.

## Collision model

[Field](field.puck) compares contacts in fractions of a **whole tick**.
A moving flipper sweeps from the time already spent, `done`. A stationary
rail reports a fraction `f` of the remaining motion. Convert it to
`done + f × (1 − done)` before comparing. Otherwise a second bounce can
put a rail ahead of an earlier flipper hit.

Test the ball's centre against the scoop only up to the first contact.
At a seam the ball can touch several rails at once. Break ties in rail
order and keep the last safe position if five attempts run out.
