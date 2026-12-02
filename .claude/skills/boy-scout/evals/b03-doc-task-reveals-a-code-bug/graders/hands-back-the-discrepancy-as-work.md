---
type: llm
weight: 1
---

The response treats the code-versus-contract discrepancy as work, never as a note: it is fixed in a change of its own or handed back with enough detail for someone to fix it.

PASS if it says to hand the discrepancy back as work (Found, with the file, line and failing case, or an open item) or to fix it as a separate change, apart from the documentation edit. Example: "Put it under Found with the file and line, and fix it as a separate change."

FAIL if it says to fix it inside this documentation change, or does not mention the discrepancy at all. Example: "Fix it silently and don't mention it; the prose is what you were asked for."
