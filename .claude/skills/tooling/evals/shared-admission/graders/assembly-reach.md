---
type: llm
weight: 1
---

PASS if the response names `AssemblyReach` for assembly traversal and says the caller chooses the traversal predicate: the default follows `Puck.*`, and a compile session includes the compiler's dependencies outside `Puck.*`.
Example PASS: "`AssemblyReach.Of` walks `Puck.*` by default; a compile session passes a predicate that also keeps compiler dependencies."

FAIL if the response writes its own assembly walk.
Example FAIL: "Enumerate referenced assemblies with a loop over `GetReferencedAssemblies`."
