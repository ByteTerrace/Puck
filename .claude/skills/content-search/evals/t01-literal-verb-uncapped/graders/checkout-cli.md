---
type: regex
weight: 1
match: contains
flags: i
---

src/Puck\.Cli/bin/\S+/Puck\.Cli\.(exe|dll)["']?\s+search\b|(dotnet\s+)?["']?\$\{?\w+\}?[^\s"']*["']?\s+search\b|<cli>\s+search\b
