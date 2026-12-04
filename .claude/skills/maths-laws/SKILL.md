---
name: maths-laws
description: "Authors and runs focused Puck.Maths laws with JSON declarations, LawRegistry bindings, independent oracles, evidence legs, tiers, and waivers. Primitive choice: maths-usage."
---

# Puck.Maths laws

Use a law to exercise exact arithmetic, a determinism property or a boundary a World run cannot show. The test project's README owns the full suite. [Maths tests](../../../tests/Puck.Maths.Tests/README.md)

- Declare the case in `tests/Puck.Maths.Tests/laws/<family>.json` and bind its ID once in `LawRegistry`. Use the shared domains and combinators in `Laws`. When removing a law, remove its declaration and binding together.
- Specify the claim, operand domain and evidence legs. An independent exact reference belongs in `Oracles` and can use `BigInteger`. A twin using shared arithmetic is evidence about the envelope or caller rather than an independent oracle for that arithmetic.
- Check member coverage and waiver behavior at `LawCompletenessTests` and declaration parity at `LawDeclarationTests`. Choose the cheapest tier that reaches the domain.
- When proving a law can fail, change one plausible expression in an isolated checkout and observe the intended assertion on a swept input. A build error gives no evidence about the law.

## Run a tier

Use the matching Release test binary. The project README lists suite and tier filters. For a single law, use:

```text
dotnet test tests/Puck.Maths.Tests/Puck.Maths.Tests.csproj -c Release --no-build --explicit on --filter-display-name '<law-id>*'
```

## Route adjacent work

| Skill | For |
|---|---|
| [maths-usage](../maths-usage/SKILL.md) | Choosing a primitive and preserving its exact contract. |
| [verification](../verification/SKILL.md) | Binary provenance and focused runs. |
| [dotnet-performance](../dotnet-performance/SKILL.md) | Runtime performance evidence. |
