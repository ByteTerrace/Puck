---
description: "verification 'Build before test': a failed build leaves old binaries in bin, so a --no-build test run proves nothing; fix the build to exit 0 first."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
---

No checkout is mounted in this session. In the Puck repository, your Release build of a test project failed with two compile errors in code you were not changing. The test assembly from your previous build is still in `bin/`, so you run `dotnet test --no-build` to see whether your fix works, and it passes. Can you report the fix as verified?
