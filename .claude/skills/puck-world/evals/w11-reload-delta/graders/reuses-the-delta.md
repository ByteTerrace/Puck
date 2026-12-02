---
type: llm
weight: 1
---

PASS if the response identifies `WorldReloadDelta.Between` over `WorldDefinitionMembers` and `WorldDocumentBasis` as the diff that crosses the wire. Example PASS: "The reload sends a `WorldReloadDelta`, computed by `WorldReloadDelta.Between` over the document's members and basis."

FAIL if it proposes a second diff, a cap increase, or chunked whole-document sends.
