# Agreement between worlds

Join at the authority's accepted plan. Retain every plan and dependency
needed to replay [sealed inputs](../spec/input.md). Equal state hashes
can hide different histories.

For a switch, every replica must be ready for the same predecessor and
candidate. At the prepare deadline a lagging replica leaves and rejoins
by snapshot. Only the authority seals the switch.

For a crossing, only the source can commit or abort. The destination must
hold a reservation until that decision arrives, even across a timeout.
Activate before acknowledging. Use [event ports](../spec/input.md#5-ports)
because a sample may skip a tick.
