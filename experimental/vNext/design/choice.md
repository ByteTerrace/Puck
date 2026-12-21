# Agreement between worlds

**This page ends when** replicas and crossings are specified in [`spec/input.md`](../spec/input.md) and implemented in `src/node/`.

The local node has no replicas or crossings. These decisions govern
agreement between machines.

Replicas join at the authority’s accepted plan. Replay needs every plan
and dependency behind the [sealed inputs](../spec/input.md). Equal state
hashes can hide different histories.

Only the authority seals a switch. Replicas must be ready for the same
predecessor and candidate. A replica unready at the prepare deadline leaves
and rejoins by snapshot.

Only the source can commit or abort a crossing. The destination holds
its reservation until that decision arrives, even through timeouts, and
activates before acknowledging.
Crossings need [questions](../spec/input.md#asking-for-a-function) because samples can skip ticks.
