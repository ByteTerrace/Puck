## Working terms

Read AGENTS.md, the relevant skills and project READMEs. Verify the reported failure before fixing it. Write a law and see it fail before changing the implementation. Use real arguments on the affected path. Record a passing result against the revision tested.

Use puck on PATH from this checkout and check puck --version for fallback. Check load and leases before heavy work. Commit useful changes with explicit paths before building. Build affected projects in Release under puck lease build with your run id as holder. Run suites separately with dotnet test --project <suite> -c Release --no-build on that same revision. Start puck gate with --suite-jobs 1 and at least 10 GB free.

Preserve unrelated work. Merge if the base is needed and name that merge in the hand-off. Leave landing to the lead. Update docs and skills with behavior. Resolve demonstrated defects directly. Repeat a check to settle a specific doubt. Compare performance on the same workload and report variation and load.
