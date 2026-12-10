# Research: remote fights

A research record for [the play plan's remote fights](../play.md#remote-fights), step 5 of its readable interaction:
how a seat on another machine can fight as fairly as a local one. It reads what Puck already does, compares it with
the established answers (rollback in the style of GGPO, Valve's lag compensation, deterministic lockstep with input
delay, and server-authoritative prediction with an input buffer), and says what the design takes from each and why. It
is a snapshot of the code it read and loses to the plan, the decisions and the code.

## Summary

Puck already predicts a remote seat's own body exactly, with the authority's own body step, and replays it from the
authority's continuation when the two disagree. That replay is a client-side rollback, and it is the only rollback the
design needs. The authority should never rewind its state. Instead each seat stamps its input with the authority tick
its own prediction shows it at, and the authority holds an early batch until that tick. Since the seat's own body
answers its input immediately whatever the stamp, stamping ahead costs the player no felt delay, and the press time
reaches the authority exactly. Contact between a seat's strike and another body may be shown early as a cue, keyed so
that it plays once and is withdrawn when the authority denies it; everything a rule writes (health, a gem knocked
loose, a pickup, a grab's hold, a round) is shown only from the authority's deliveries. Puck has a jitter schedule on
its peer streams but no fixed latency and no loss, so the fairness check needs a link conditioner below QUIC.

## What Puck has

**Own-body prediction and its rollback.** `WorldSeatPrediction` restores the authority's continuation of a remote
seat's body (`WorldOwnBody`, delivered to that body's owner alone) into a private population built from the client's
copy of the document, and steps it through the batches the authority has not yet taken with the authority's own body
step (`WorldPopulation.RestorePredicted`, `WorldPopulation.StepBodies`) on the one input fold every authority runs
(`WorldAcceptedInput.Fold`). It keeps the stepped path between frames and replays from a continuation only when a part
of the body (`WorldPopulation.PredictedBodyParts`) or a taken batch differs. The depth of a replay is bounded by the
sent history (`WorldSeatSentInput.Capacity`, 256 batches) and the path (`WorldSeatPrediction.PathTicks`, 512 ticks).
`world.prediction` reads its predictions, steps, restores and corrections by part.

**What the prediction covers.** The body's motion section carries its strike (`BodyMotionSection` holds a
`WorldBodyStrike`), so the strike's clock is predicted. Nothing else of a fight is: a restore releases every other
slot of the private population, and no strike stage, rule, register write or cue runs there. A seat riding another
body is not predicted, and neither is a step through a portal's glass.

**How the seat times its input.** Each sent batch records the seat clock tick it was sent at. The lead is the least of
the recent answers' authority tick less that sent tick, so it carries the clock offset and the link's delay in one
measured figure, and the prediction takes each batch at its sent tick plus the lead. Events are stamped with the tick
after the latest delivered one (`WorldRemoteAuthority.NextInputTick`), which has always passed by the time the batch
arrives.

**How the authority takes remote input.** `WorldTick.ApplyFederatedIntents` is the one place a remote batch enters the
tick. It takes each batch on the tick it arrives, holds a burst the owner has no room for in a pending queue for later
ticks, and repeats the held image on ticks no new batch arrives. `WorldInputOwner.TryAdmit` with retiming keeps a
claimed capture time only inside `WorldInputHistory.MaximumLatenessSeconds` (zero unless a world authors it) and moves
any other event to the admitting tick, counted as `world.tick.federated-retimed` (`WorldTickWork.FederatedRetimed`). So
every remote press loses its sub-tick offset today. The tape records each tick's held remote packets
(`WorldReplayTape`'s federated intents entry), so a replay makes the same decisions.

**The strike stage.** `WorldPopulation.ResolveStrikes` runs on the authority alone, after the bodies step and before
the rules, and takes every meeting of the tick against one pose image, so two bodies striking each other in one tick
both report. It is the one writer of the meetings (`WorldStrikeWitness`) and of each strike's met set, which rides the
striker's motion section. Only the stage reads the met set; the body's own step copies it forward.

**Cues.** A rule's `emitCue` is recorded on the authority and delivered only in the delivery of the tick that made it
(`WorldTick.PresentCues`), then cleared, so each recipient stream carries each cue once. On the client, both delivery
paths turn a snapshot's cues into presentation ticks through `WorldPresentationCueFeed.Capture`. A `WorldGameplayCue`
carries a name, a body, its tick and an argument, with no identity a second source could share.

**A seat's own guess.** The guess layer already draws, in a seat's own view alone, an input edge the authority has
not yet answered (`IWorldSeatGuess`, `WorldSeatInput.TryLead`), and keeps an answered edge answered whatever a later
delivery carries. It is the precedent for showing a predicted contact to the striker only.

**Other bodies.** Every body but the seat's own is drawn between its last two delivered poses, never extrapolated
(`WorldClient.PresentPredictedSeats` for the seat's own, the delivered blend for the rest).

**The wire and its conditioner.** Replicated state rides reliable ordered QUIC streams, by decision
([the transport lane](../../decisions/worlds-and-federation.md#the-wires-transport-lane)); `QuicPeerTransport` carries
no datagrams. The only conditioner is `PeerDeliverySchedule`, a seeded per-stream schedule of jitter, bunching stalls
and write stalls applied to `PeerStream` reads and writes (`--peer-jitter-ms`, `--peer-jitter-seed`,
`puck benchmark --remote --jitter-ms`). It has no fixed latency and cannot lose a packet, so it cannot show what loss
does to a reliable stream: a retransmission stalls every record behind it.

## How established designs answer the questions

**Rollback (GGPO, NetherRealm).** Each peer runs the whole game, predicts the remote player's input from the last one
seen, and when the real input arrives rewinds to the frame it belongs to and re-simulates forward "with the corrected
input stream" before drawing. The game must be "fully deterministic" and its state "fully encapsulated and
serializable"; sounds and effects "need to be deferred until after the rollback is finished", since the advance
callback runs many times during one. A small input delay can still be added and tuned mid-game.
([GGPO](https://github.com/pond3r/ggpo/blob/master/doc/README.md),
[its developer guide](https://github.com/pond3r/ggpo/blob/master/doc/DeveloperGuide.md)). NetherRealm's port to
rollback had to re-simulate up to eight frames inside one 16 ms frame, which made rollback a frame-budget problem
([GDC Vault](https://gdcvault.com/play/1025471/8-Frames-in-16ms-Rollback)). The fighting-game explainer by Infil sets
out why rollback beat delay-based play for that genre: delay makes every local press feel late
([Infil](https://words.infil.net/w02-netcode-p5.html)).

**Lag compensation (Valve).** The server keeps a short history of player positions; when a shot arrives it rewinds the
targets to where the shooter saw them, tests the shot, and restores them. It shares the client's movement code so
prediction rarely disagrees ([Bernier's GDC paper](https://developer.valvesoftware.com/wiki/Latency_Compensating_Methods_in_Client/Server_In-game_Protocol_Design_and_Optimization)).
The cost falls on the target: "they may still be shot up to a few milliseconds after they took cover"
([Gambetta](https://www.gabrielgambetta.com/lag-compensation.html)).

**Deterministic lockstep with input delay.** Only inputs travel, and each is scheduled for a turn far enough ahead
that it has arrived everywhere: Age of Empires ran commands two turns later and let the turn length rise quickly with
latency and settle slowly ([Bettner and Terrano](https://www.gamedeveloper.com/programming/1500-archers-on-a-28-8-network-programming-in-age-of-empires-and-beyond)).
A playout buffer makes irregular arrivals "appear to be arriving at a steady rate" at the price of latency, and over a
reliable stream "each time a packet is lost, TCP has to wait RTT*2 while it is resent"
([Fiedler](https://gafferongames.com/post/deterministic_lockstep/)).

**Server-authoritative prediction with an input buffer.** Overwatch and Rocket League run an authoritative server and
let each client run ahead of it by about the trip time, so its input reaches the server just before the tick that
needs it; the server keeps a small per-client input buffer and the client re-simulates its own prediction when the
server's state disagrees ([Overwatch's GDC talk](https://gdcvault.com/play/1024001),
[Rocket League's GDC talk](https://www.gdcvault.com/play/1024972/)). The session pages are cited; the per-client
buffer is as the recorded talks describe it and was not re-read for this record, so treat that detail as unverified.
Puck's own-body prediction is already this shape on the client; what it lacks is the buffer at the server.

## The questions, compared

| Question | GGPO-style rollback | Valve | Lockstep with delay | Puck's design |
|---|---|---|---|---|
| Who decides an outcome | Every peer, identically | The server, in the shooter's past | Every peer, identically | The world's authority, at the tick the input was stamped for |
| What a client predicts | Everything, with remote input guessed | Its own movement | Nothing | Its own body exactly, and its strike's contact as a cue |
| Where rollback happens | Every peer, whole game | Nowhere (targets rewound for one test) | Nowhere | The client's own-body replay only |
| How lateness is absorbed | Rollback depth | The rewind history | Input delay | The seat's lead: input waits at the authority for its tick |
| A late input | Re-simulated | Tested in the past | Stalls the game | Moved to the tick it arrives on, by one rule, and counted |
| Effects during correction | Deferred until the rollback ends | Not replayed | None | A predicted cue plays once, keyed; a denied one is withdrawn |

## What the design takes, and why

**From rollback: determinism, bounded replay and keyed effects, but not the authority rewind.** Puck's simulation is
already deterministic and its body continuation serializable, which is what GGPO needs. Rolling back the whole world
fits a game of two to four players whose whole state each peer holds. A Puck authority holds a zone: re-simulating it
for every late batch would snapshot every tick and re-step up to seats times window ticks per tick, and the re-stepped
state could differ from state already delivered to every other recipient, so no outcome could be shown as confirmed
until the window passed. Rollback also needs every client to hold every input and all the state, where Puck discloses
to each recipient only what its view allows. GGPO's rule that effects wait until a rollback ends becomes Puck's cue
ledger: a predicted cue and its confirmation share a key, so neither replays the other.

**From lockstep and the input-buffer servers: stamp ahead and wait.** GGPO's case against input delay is that a local
press feels late. In Puck the seat's own body answers its press at once whatever the stamp, because it is predicted
with the authority's own step, so the delay costs the player nothing they feel on their own body. Stamping each event
with the tick the seat's prediction shows it at, and holding early batches at the authority, delivers the press time
exactly and turns the prediction's input schedule from an inference into a fact. The cost moves to where every scheme
pays it: other bodies are seen later, and an outcome is confirmed after the trip.

**From Valve: the bounded history idea, not the rewind.** Lag compensation would test each striker against other
bodies where that striker saw them, so two strikers in one tick would read two different pose images. The strike stage
takes every meeting of a tick against one image, which is what makes a simultaneous trade report both hits. It also
lets a slower link buy time against a defender, which a defence window cannot tolerate. The engine's default is one
timeline; no world asks for another yet.

**Puck's own: the future is readable.** A strike's path is a pure function of its clock, so once a strike's start is
delivered, the client can draw its whole remaining sweep exactly, ahead of the delivered pose, without extrapolating
anything. A remote defender therefore loses only the time before the strike's start reaches it, as a GGPO player loses
the one-way trip before an opponent's input arrives. Authors size a strike's startup against the latency their arena
admits.

## The arithmetic

These figures are arithmetic from the code's constants, not measurements. At the unauthored rate of 30 ticks a second
(`WorldDefinition.UnauthoredSimulationRateHz`), a 100 ms round trip with 30 ms of jitter gives a one-way trip of about
1.5 ticks and a lead of about 2.5 ticks (the one-way trip plus a margin covering the jitter). A seat's view of the
others then trails its own body by the lead plus the delivery's age, about 5 ticks (170 ms).

- **The client's replay on a correction:** one body stepped for the lead plus the delivery's age, about 5 to 6 body
  steps; a client of four co-located seats replays at most four such paths.
- **The authority's arrival queue:** a held batch per seat per tick of lead, popped in seat order, a few dozen
  packets at four seats; nothing is re-stepped.
- **The rejected authority rewind:** a whole-world snapshot every tick, and in the worst case each of four seats late
  by the 2.5-tick margin, so up to 10 extra world steps per tick. At four fighters that fits; in a zone of a few
  thousand bodies it multiplies the frame thread's tick cost by up to eleven.
- **The client's contact probe:** one sphere's path against at most three other fighters' colliders per predicted tick
  of an open strike window, through the same kernel the authority uses (`FixedStrikeContact.TryFirstContact`).

## What stays open

- **Other fighters in the prediction.** The private population holds only the seat's own body, so a predicted body
  passes through another fighter until the next delivery corrects it. Whether holding the others at their delivered
  poses as obstacles would cut corrections or add them is a measurement: `world.prediction`'s corrections by part,
  read over a bout, name it.
- **A tie inside one tick.** Two fighters reaching one gem in the same tick are decided by the reach's sweep order,
  remote or local alike; a tie decided by the earlier arrival inside the tick would need the sweep to read sub-tick
  entry times.
- **A datagram lane.** The transport decision keeps reliable streams until a measurement of late samples under loss
  says otherwise ([replication, decision 3](../replication.md#decision-3-the-transport-lane)). The fairness check's
  count of late batches under authored loss is that measurement for fights.
