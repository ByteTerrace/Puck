# Code for the processor that runs it

**This page ends** when vectors of 64 bytes are made for ISA 2 or found not to pay.

Every module is made for two instruction sets, on a save as in a release, and the launcher takes what its processor runs. What that is and how it is held stands in the specification: the
[instruction sets and the choice](../../spec/abi.md#1-the-puck-abi), [both targets in a build](../../spec/plan.md#pieces-of-a-function), [the image](../../spec/image.md). An author writes nothing. [The paper](ends-paper.md) has the
measurements that decided it.

**Not built, on purpose:** a word in the source for such modules, a body of its own for ISA 2 (`upper fn`), a table that tells a processor to skip ISA 2. The two proposals that had them are in Git: `design/versions` before 12-21, and 4c48f4e1ad.

**Open:**
- **64 bytes.** `Tier.Upper` says 32 as `Tier.Low` does, because the emitter writes few forms with an EVEX prefix: `vpternlogd` and `vpternlogq`, and moves of 64 bytes. [Lanes](lanes.md) ask `Asking.Width`. When their loops stand, the forms for 64 bytes come here, and then the number changes.
- **Folding spilled values on Zen 4.** Both targets fold ([why](../allocator/README.md)). A measurement on the Steam Machine can change it.
- **Zen 3 and Intel without AVX-512** run ISA 1 and with it a loop where their `pdep` would take one µop. A third instruction set would be a row more; it waits for a program that needs it.
