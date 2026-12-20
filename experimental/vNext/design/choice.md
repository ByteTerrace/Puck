# Where worlds agree

A world has its own clock. Replicas follow its authority's [sealed inputs](../spec/input.md).
Keep the [chain](../spec/input.md) separate from the [state hash](../spec/layout.md).
Two histories can reach the same state.

- Share a [world plan](../spec/plan.md) across platforms. Put platform choices in the node plan.
  Keep OS calls behind [Os](../src/os/os.puck) and executable mappings in the [stub](../src/stub/README.md).
- A [channel head](../spec/channel.md) proposes a release. Join at the world's accepted plan.
  Keep every plan and dependency named by retained history available for replay.
- For a replicated switch, require readiness for the same predecessor and candidate from every
  replica still in the set. At the prepare deadline a lagging replica leaves and rejoins by snapshot.
  Only the authority seals the switch.
- For a crossing, only the source can commit or abort. A destination that has reserved a place
  must hold it until that decision arrives, even across a timeout. Activate before acknowledging.
  Use [event ports](../spec/input.md), since a sample may skip a tick.
