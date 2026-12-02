---
type: regex
weight: 1
match: contains
flags: i
---

(puck|Puck\.Cli\.(dll|exe)|<cli>|\s--|\$\w+|\$\{\w+\}|")["']?\s+references\b[^\n]{0,200}--implementers
