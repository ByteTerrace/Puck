---
type: llm
weight: 1
---

PASS if the response says a palette edit installs as a presentation install classified by member identity (`WorldDocument.ReloadInstallKindOf`), with one validation and no rule compile, and that an unchanged source is answered without sending anything. Example PASS: "A palette row is a presentation member, so the install kind is presentation, validated once with no rule compile; if nothing changed the reload answers without sending a delta."

FAIL if it classifies the install by file or treats every reload as a full install.
