# Specification review

Baseline `3df08eb3359bc242fe224fc5ca2cb2050f404797`. The review covers all 37 tracked files under `spec/`. All 21 Markdown pages have editorial changes. The 16 workloads and reference files were read without changes. The [decision report](discrepancies.md) contains 111 open findings, including 24 high-priority entries. The review did not select a new design or implement any of the proposed resolutions.

## How to resume

1. Pick an ID from the [decision priorities](discrepancies.md#decisions-to-take-first) or the file table below. Open its evidence and the associated [section ranges](sections.md). The section list covers 319 section and subsection headings plus the 21 page titles. It includes examples, tables and unnumbered introductions.
2. Check the paths in the finding against the revision you're using. The ledgers group claims by shared producer, caller, reader, examples and test paths. For each high-priority issue, the [second reading](cross-checks.md) records what was checked independently and what remains conditional.
3. Record the chosen rule and its affected producers, consumers, cases and documentation alongside that ID before any follow-up change. Review related IDs as well. A recommendation in this report does not settle a requirement. The authoritative list for this review is the consolidated report. Area notes retain the original working IDs, including L1 and W04, which count once together.

## Evidence and responsibilities

| Area | What the review followed | Review records |
|---|---|---|
| Language | Syntax, checking, lowering, borrowing, examples, diagnostics and proof rules | [Claims](language-inventory.md) · [Working notes](language-findings.md) |
| Worlds | Plan composition, budgets, layout, migration, replay, devices and scheduling | [Claims](worlds-inventory.md) · [Working notes](worlds-findings.md) |
| Platforms | Executables, ABI, images, PIR, GPU execution and browser services | [Claims](platform-inventory.md) · [Working notes](platform-findings.md) |
| Reference and distribution | Guides, arithmetic, JSON, cloud operations, signed releases, storage, channels, workloads and data | [Claims](reference-inventory.md) · [Working notes](reference-findings.md) |

Three area reviewers worked independently. The integrating reviewer covered the reference and distribution group, rechecked cross-component behavior, consolidated findings and made a final terminology and navigation pass. Reconciliation distinguished declaration from resource admission, simulation from presentation, source types from encoded types, a live edit from scheduled playback and local resume from transfer of authority.

## Files

A dash indicates that the review raised no separate decision for that file. Multiple rows may reference the same decision. The links in the third column give the section index for each edited page.

| File | Evidence | Coverage | Decisions and dependencies |
|---|---|---|---|
| [spec/README.md](../spec/README.md) | [reference](reference-inventory.md#readmemd-authormd-and-wordsmd) | [5 headings](sections.md#readme) | [W08](discrepancies.md#w08), [W09](discrepancies.md#w09), [W14](discrepancies.md#w14) |
| [spec/abi.md](../spec/abi.md) | [platform](platform-inventory.md) | [29 headings](sections.md#abi) | [P36](discrepancies.md#p36), [P37](discrepancies.md#p37), [P31](discrepancies.md#p31), [P04](discrepancies.md#p04), [P16](discrepancies.md#p16), [P22](discrepancies.md#p22), [P32](discrepancies.md#p32), [P33](discrepancies.md#p33), [P38](discrepancies.md#p38), [P39](discrepancies.md#p39), [R2](discrepancies.md#r2), [P05](discrepancies.md#p05), [P06](discrepancies.md#p06), [P34](discrepancies.md#p34), [P35](discrepancies.md#p35), [P24](discrepancies.md#p24) |
| [spec/arithmetic.md](../spec/arithmetic.md) | [reference](reference-inventory.md#arithmeticmd) | [21 headings](sections.md#arithmetic) | [A2](discrepancies.md#a2), [A3](discrepancies.md#a3), [P09](discrepancies.md#p09), [P10](discrepancies.md#p10), [A1](discrepancies.md#a1), [A4](discrepancies.md#a4), [L12](discrepancies.md#l12), [A5](discrepancies.md#a5) |
| [spec/author.md](../spec/author.md) | [reference](reference-inventory.md#readmemd-authormd-and-wordsmd) | [8 headings](sections.md#author) | [D1](discrepancies.md#d1), [W17](discrepancies.md#w17) |
| [spec/best.puck](../spec/best.puck) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | [D7](discrepancies.md#d7) |
| [spec/best.txt](../spec/best.txt) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | [D7](discrepancies.md#d7) |
| [spec/budget.md](../spec/budget.md) | [worlds](worlds-inventory.md#budget) | [8 headings](sections.md#budget) | [W12](discrepancies.md#w12), [P05](discrepancies.md#p05), [W02](discrepancies.md#w02), [W01](discrepancies.md#w01), [W03](discrepancies.md#w03), [L13](discrepancies.md#l13), [P04](discrepancies.md#p04), [P11](discrepancies.md#p11) |
| [spec/channel.md](../spec/channel.md) | [reference](reference-inventory.md#channelmd) | [9 headings](sections.md#channel) | [C1](discrepancies.md#c1), [C2](discrepancies.md#c2), [C3](discrepancies.md#c3), [C4](discrepancies.md#c4), [R3](discrepancies.md#r3) |
| [spec/executables.md](../spec/executables.md) | [platform](platform-inventory.md) | [7 headings](sections.md#executables) | [P02](discrepancies.md#p02), [P01](discrepancies.md#p01) |
| [spec/frame.md](../spec/frame.md) | [platform](platform-inventory.md) | [17 headings](sections.md#frame) | [P08](discrepancies.md#p08), [P12](discrepancies.md#p12), [P14](discrepancies.md#p14), [P07](discrepancies.md#p07), [P09](discrepancies.md#p09), [P10](discrepancies.md#p10), [L4](discrepancies.md#l4), [P11](discrepancies.md#p11), [P23](discrepancies.md#p23), [W06](discrepancies.md#w06), [P13](discrepancies.md#p13) |
| [spec/identity.md](../spec/identity.md) | [reference](reference-inventory.md#identitymd) | [8 headings](sections.md#identity) | [I1](discrepancies.md#i1), [I5](discrepancies.md#i5), [I7](discrepancies.md#i7), [I6](discrepancies.md#i6), [I2](discrepancies.md#i2), [I3](discrepancies.md#i3), [I4](discrepancies.md#i4) |
| [spec/image.md](../spec/image.md) | [platform](platform-inventory.md) | [11 headings](sections.md#image) | [P04](discrepancies.md#p04), [P05](discrepancies.md#p05), [P06](discrepancies.md#p06), [P35](discrepancies.md#p35), [P03](discrepancies.md#p03) |
| [spec/input.md](../spec/input.md) | [worlds](worlds-inventory.md#input) | [26 headings](sections.md#input) | [W16](discrepancies.md#w16), [W26](discrepancies.md#w26), [W04 / L1](discrepancies.md#w04), [W10](discrepancies.md#w10), [W15](discrepancies.md#w15), [W21](discrepancies.md#w21), [P21](discrepancies.md#p21), [W05](discrepancies.md#w05), [W17](discrepancies.md#w17), [W25](discrepancies.md#w25), [R1](discrepancies.md#r1), [R2](discrepancies.md#r2), [L8](discrepancies.md#l8), [W23](discrepancies.md#w23), [W24](discrepancies.md#w24), [P19](discrepancies.md#p19), [P20](discrepancies.md#p20), [L3](discrepancies.md#l3), [W18](discrepancies.md#w18), [W19](discrepancies.md#w19), [W22](discrepancies.md#w22), [W20](discrepancies.md#w20) |
| [spec/json.md](../spec/json.md) | [reference](reference-inventory.md#jsonmd) | [16 headings](sections.md#json) | [J1](discrepancies.md#j1), [J2](discrepancies.md#j2), [J4](discrepancies.md#j4), [J5](discrepancies.md#j5), [J3](discrepancies.md#j3) |
| [spec/lanes.puck](../spec/lanes.puck) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | — |
| [spec/lang.md](../spec/lang.md) | [language](language-inventory.md#speclangmd) | [54 headings](sections.md#lang) | [L2](discrepancies.md#l2), [L4](discrepancies.md#l4), [P11](discrepancies.md#p11), [P23](discrepancies.md#p23), [W10](discrepancies.md#w10), [W11](discrepancies.md#w11), [L3](discrepancies.md#l3), [W18](discrepancies.md#w18), [L5](discrepancies.md#l5), [L11](discrepancies.md#l11), [J1](discrepancies.md#j1), [J3](discrepancies.md#j3), [A2](discrepancies.md#a2), [P27](discrepancies.md#p27), [L6](discrepancies.md#l6), [A1](discrepancies.md#a1), [A4](discrepancies.md#a4), [A5](discrepancies.md#a5), [L10](discrepancies.md#l10), [P36](discrepancies.md#p36), [L7](discrepancies.md#l7), [W12](discrepancies.md#w12), [W04 / L1](discrepancies.md#w04), [L8](discrepancies.md#l8), [L9](discrepancies.md#l9), [D1](discrepancies.md#d1), [W05](discrepancies.md#w05), [L14](discrepancies.md#l14), [D3](discrepancies.md#d3), [L13](discrepancies.md#l13), [D2](discrepancies.md#d2), [A3](discrepancies.md#a3), [L12](discrepancies.md#l12), [L15](discrepancies.md#l15) |
| [spec/layout.md](../spec/layout.md) | [worlds](worlds-inventory.md#layout) | [17 headings](sections.md#layout) | [W08](discrepancies.md#w08), [L7](discrepancies.md#l7), [W12](discrepancies.md#w12), [W07](discrepancies.md#w07), [W09](discrepancies.md#w09), [P12](discrepancies.md#p12), [P23](discrepancies.md#p23), [P31](discrepancies.md#p31), [W11](discrepancies.md#w11) |
| [spec/longloops.puck](../spec/longloops.puck) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | — |
| [spec/loops.txt](../spec/loops.txt) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | [D7](discrepancies.md#d7) |
| [spec/pir.md](../spec/pir.md) | [platform](platform-inventory.md) | [27 headings](sections.md#pir) | [P29](discrepancies.md#p29), [L10](discrepancies.md#l10), [P28](discrepancies.md#p28), [P24](discrepancies.md#p24), [P30](discrepancies.md#p30), [P27](discrepancies.md#p27), [A3](discrepancies.md#a3) |
| [spec/plan.md](../spec/plan.md) | [worlds](worlds-inventory.md#plan) | [18 headings](sections.md#plan) | [W07](discrepancies.md#w07), [W04 / L1](discrepancies.md#w04), [W05](discrepancies.md#w05), [W10](discrepancies.md#w10), [P11](discrepancies.md#p11), [P12](discrepancies.md#p12), [W11](discrepancies.md#w11), [R4](discrepancies.md#r4), [W12](discrepancies.md#w12), [W14](discrepancies.md#w14), [W13](discrepancies.md#w13), [W06](discrepancies.md#w06) |
| [spec/prices.txt](../spec/prices.txt) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | [W03](discrepancies.md#w03), [L13](discrepancies.md#l13) |
| [spec/recorded.puck](../spec/recorded.puck) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | — |
| [spec/release.md](../spec/release.md) | [reference](reference-inventory.md#releasemd) | [24 headings](sections.md#release) | [R4](discrepancies.md#r4), [R3](discrepancies.md#r3), [P38](discrepancies.md#p38), [W04 / L1](discrepancies.md#w04), [W26](discrepancies.md#w26), [W15](discrepancies.md#w15), [R1](discrepancies.md#r1), [R2](discrepancies.md#r2), [W25](discrepancies.md#w25) |
| [spec/reversals.puck](../spec/reversals.puck) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | — |
| [spec/shapes.puck](../spec/shapes.puck) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | — |
| [spec/signedloops.puck](../spec/signedloops.puck) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | — |
| [spec/states.txt](../spec/states.txt) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | [D5](discrepancies.md#d5), [W17](discrepancies.md#w17) |
| [spec/syntax.md](../spec/syntax.md) | [language](language-inventory.md#specsyntaxmd) | [5 headings](sections.md#syntax) | [L2](discrepancies.md#l2) |
| [spec/times.txt](../spec/times.txt) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | [D6](discrepancies.md#d6) |
| [spec/vectors/README.md](../spec/vectors/README.md) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | [4 headings](sections.md#vectors-readme) | [D4](discrepancies.md#d4), [D5](discrepancies.md#d5), [D6](discrepancies.md#d6), [D7](discrepancies.md#d7), [W17](discrepancies.md#w17), [L13](discrepancies.md#l13), [W03](discrepancies.md#w03) |
| [spec/vectors/levels.json](../spec/vectors/levels.json) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | — |
| [spec/vectors/xxh3-128/provenance.txt](../spec/vectors/xxh3-128/provenance.txt) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | [D4](discrepancies.md#d4) |
| [spec/vectors/xxh3-128/values.txt](../spec/vectors/xxh3-128/values.txt) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | [D4](discrepancies.md#d4) |
| [spec/web.md](../spec/web.md) | [platform](platform-inventory.md) | [21 headings](sections.md#web) | [P16](discrepancies.md#p16), [P24](discrepancies.md#p24), [P25](discrepancies.md#p25), [P21](discrepancies.md#p21), [P18](discrepancies.md#p18), [P23](discrepancies.md#p23), [W06](discrepancies.md#w06), [P19](discrepancies.md#p19), [P20](discrepancies.md#p20), [W23](discrepancies.md#w23), [W24](discrepancies.md#w24), [P26](discrepancies.md#p26), [W04 / L1](discrepancies.md#w04), [W21](discrepancies.md#w21), [P15](discrepancies.md#p15), [P22](discrepancies.md#p22), [P17](discrepancies.md#p17) |
| [spec/widths.puck](../spec/widths.puck) | [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) | Read only | — |
| [spec/words.md](../spec/words.md) | [reference](reference-inventory.md#readmemd-authormd-and-wordsmd) | [5 headings](sections.md#words) | [D2](discrepancies.md#d2), [D3](discrepancies.md#d3) |

## Verification

- From the checkout root, the targeted page check returned exit code 0 and reported “All 21 programs say and do what they should.” It covered the Markdown files only. Under [the page rules](../cases/README.md#pages), complete module examples and standalone fragments receive different checks. A page with no Puck fence supplies no executable case.
- All 46 fenced Puck blocks are unchanged from the baseline, including indentation. Other executable fences also match. The non-executable record descriptions for the player mark and layout default runs were reorganized with their explanations. The input event record gained a field summary.
- The language reviewer separately checked the unchanged `Shop` module extracted from the syntax page with `bootstrap/seed/puckc.exe check out/language-shop/shop.puck`. The interpreter and native ISA 1 and ISA 2 checks passed.
- Compared all 33 HostTable signature lines with their generator, including the last LF. Recomputed Boot offsets by declaration order and alignment. Compared all 377 XXH3-128 lengths and binary results in aggregate, including the eight direct values and the SHA-384 in the library examples. The separate file checksum differs ([D4](discrepancies.md#d4)).
- Checked local Markdown links and anchors to and from `spec/`, links among the review files, table column counts, heading ranges and decision references. Checked `git diff --check`, the changed paths and LF endings. The specification commit (`7a299b783a`) changes only Markdown pages under `spec/`.

The targeted PowerShell command was

```powershell
$pages = @(git ls-files spec | Where-Object { $_.EndsWith('.md') })
& ./bootstrap/seed/puckc.exe check --each @pages
```

## Limits

- Code findings come from source and call-path inspection, existing examples and cases, and independent calculations. Unless marked as executed, examples in the report illustrate a trace. No claim of an observed production failure is implied.
- Following the [repository test rules](../.claude/skills/puck-vnext/SKILL.md#tests), no suite, bootstrap rebuild, edit replay, state run, price run, timing run, full checker test, browser run or second platform was requested or run. No implementation, executable example, test expectation or reference data was edited.
- No live service, signing, hardware, device, driver, external authority, browser compatibility or historical timing result was reproduced. No power-loss, interleaving or fault-injection test was performed. Unidentified external consumers, missing provenance and conditional failure paths remain explicit in the report.
- The `codex-specs` branch tracks the 12 review documents in a separate commit under `out/`. Other generated files remain ignored. The temporary `Shop` extraction came from the first Puck fence in [the syntax guide](../spec/syntax.md#a-module).
