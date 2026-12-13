# Art and visual design

This directory contains art briefs, character model specifications, concept art
packages, and visual design guidance for the reference game. Art pages describe
the intended experience and review evidence; the authored world and shader
documents remain the implementation sources.

## Design hubs and concept packages

| Document or package | Scope | Description |
|---|---|---|
| [Caldera water pack](caldera-water-pack/README.md) | C3 water and visible melt | Six B-based references for glacier/lake, falls, river/bridge/pool, reservoir gauge and a matched-camera three-hour end state. |
| [Gallery water feature](water-feature-pack/README.md) | East wall views and water materials | The glacial peak, waterfall, mist, rain, and snow, with views from the east hall and viewing lifts. |
| [Canyon discovery gallery](canyon-discovery-pack/README.md) | Major demo layout and interaction design | B-based portal court, sixteen-station shape workshop, Wonderland/link lab, six-game commons and studio/trail. |
| [Canyon workshop environment pack](canyon-workshop-pack/README.md) | Selected valley and gallery direction | B-based environment views, interior scenes, construction details, and modeller handoff. |
| [Valley and gallery visual references](valley-and-gallery.md) | Environment direction and real-life references | Source references, initial comparisons, and the selected B direction for a painterly, cartoony futuristic valley and gallery. |
| [Armored chibi hero implementation brief](armored-chibi-hero-brief.md) | Character design and motion | Aesthetic brief defining silhouette, chunky chibi anime armor, materials, and movement dynamics for the hero avatar within Puck's signed-distance renderer. |
| [Moth concept pack](moth-concept-pack/README.md) | Concept art and model sheets | The Moth's visual standard: the mech-suit turnaround, construction details, poses and expressions, flight, the off-suit Moth with her scale and fit inside the suit, the handheld at true scale, the flight-pack references and prompt provenance. |
| [Barn swallow reference](barn-swallow-reference.md) | Creature reference | The debug world's swallow: cited field-guide, ringing, museum and photographic sources; the stylized proportions in centimetres and ratios; the silhouette each preview view must show; the palette; what the bake cell allows. |
| [Moth instrument and dance concept pack](instrument-play-pack/README.md) | Instrument, fingering and dance | The forearm instrument, its playing stances and hand studies, and beat-by-beat choreography for the travelling step, spin strike and leap finish. |

## Concept art review

Concept art a modeller builds from carries no glaring mistake (the owner's
ruling). Every panel passes a written audit by both partners, the artist and the
checking partner, covering:

- attachment and continuity;
- joint range;
- physical coherence of the pose (thrust against motion, weight over the feet);
- agreement with the turnaround;
- the camera's perspective;
- compositing seams;
- the character's fixed facts.

A panel that fails is regenerated or removed, never kept with a caveat.

Concept art leads the build; the build never leads the concept art (the owner's
ruling, after a direction pack painted over live captures only restated what
the gallery already was). A pack meant to raise a place's direction is briefed
in words alone: what the place holds, how it is used and the atmosphere it
should have. It is never given captures of the current build to repaint, so it
can propose what the build has not yet imagined. Captures belong to the review
afterwards, when the build is judged against the art.

For the [caldera water pack](caldera-water-pack/review.md), the owner explicitly
assigns the primary artist as the deciding judge. Its written audit records
that scoped arrangement and does not claim checking-partner approval.

## The visual bar

The owner's ruling: "I need you to ensure that some bar is defined and adhered
to." The bar stands beside the frame bar, and a place meets both at once.

**The direction.** Painterly, with The Wind Waker and quality toon animation as
the character of the treatment; cartoony and slightly futuristic; Study B's
warm layered canyon cliffs, cream and ochre modules and deep teal
([valley and gallery](valley-and-gallery.md)). The concept packs here set the
direction, and they are few: most places and creations have no panel of their
own (the owner's ruling). They are a starting point to expand and generalize
from, never a target to match panel by panel. Whoever judges a place
widens them from context: real-world photographs of the thing the place is,
and frames from shipped stylized games that show it at the quality the bar
asks for. Those outside images are other people's work, so they stay out of
the repository. The place's guide names each reference by its source and
states the traits to hit, so the next reader can find the same images.

**The bar.** Every place in the debug world:

- reads at first sight as what it is: ice as ice, water as water, rock as rock,
  a cloud as a cloud, a glacier as a glacier;
- meets its reference panel's material hierarchy and contacts (the caldera
  pack's builder handoff is the model: grounded ice with crevasses and sun
  planes, transparent shallows over coloured depth, foam and spray where water
  breaks, wet stone where it falls, banks the water meets);
- carries the treatment: stylized shading with a held palette, never smooth
  generic shading over flat colour;
- has no unexplained shape, colour or object, and no seam, cut-out, blown-out
  or clipped region;
- holds across the day: night is a night sky with its moons and a mood, not a
  void over a lit model.

**Who decides.** Look intent is the lead's and the lanes' artistic freedom
(the owner's ruling): they draft it from these references and their own
knowledge and hold work to it; the owner corrects a specific miss and never has
to point out the obvious. Each place's guide (the old debug world's `experimental/debug-world/<place>.md`, prior art, or
the gallery's `worlds/gallery/*.md`) names its reference panels and its look
intent in a sentence or two.

**How it is judged.** References come before the build: the place's panels,
or for a new creation a few named references and the traits to hit, written
into its guide. A look change is captured in the scene-read order (position,
place guide, `world.view.pick` across the frame, the authored intent, then the
pixels) from every side that matters: front, side, three-quarter, back and
close, plus a presented burst through the extreme poses of anything that
moves. The builder judges those captures against the references under the
headings above and the [concept art review](#concept-art-review)'s
attachment, physical coherence, perspective and compositing checks, and keeps
iterating while it can see a defect its authoring can fix. Any seam, tear,
facet, fragment or unexplained shape fails; there is no pass with caveats, and
work the builder knows fails is never presented as progress. The failure the
bar exists for is not misjudging: it is knowing and showing anyway. Outside
review (the `look-critic` agent, `.claude/agents/look-critic.md`, which judges
captures against references without the builder's account) is a tool for a
milestone or a real doubt, not a toll on every pass, and a creation gets at
most two such rounds per wave. A failure is a defect fixed at its cause,
including the rendering feature or engine path the work needs: when the cause
is an engine limit, the builder stops sculpting around it and the gap goes to
the front of its owning plan ([Puck's purpose](../../../AGENTS.md#pucks-purpose)).
Only such work, a creation whose remaining failures rest on a named engine
limit, may land while it still misses the bar, and only when it is a material
improvement on what the tree holds, with its failures and the gaps behind them
stated in the commit; it is not thereby called a pass. Any other look change
that misses the bar (a global lighting retune, a palette or treatment pass)
lands only when its captures meet the reference, never on relative
improvement alone.
The lead puts current captures beside their references before the owner on a
regular cadence ([orchestration](../../../.claude/skills/orchestration/SKILL.md#land-in-batches)).

## Authored avatars

Live avatar implementations, authored SDF primitives, and in-game controls live directly alongside the world assets:

- [The standard's avatar kit](../../../worlds/standard/avatar/README.md)—The humanoid and the default character: authored body geometry, appearance, power suits, and live iteration recipes.

- [Moth courtyard](../../../experimental/src/Puck.World/Assets/worlds/moth-courtyard.md)—Quarantined prior art: a playable environment combining authored terrain, lighting, and avatar locomotion.

## Rendering aesthetics

For the mathematical principles, lighting models, material palettes, and signed-distance rendering techniques used to present this art, see:

- [SDF handbook](../../rendering/sdf/handbook/README.md)—A nine-chapter guide to signed-distance evaluation and shader pipelines.

- [SDF technical reference](../../rendering/sdf/reference/README.md)—Focused references on distance bounds, blending, and lighting formulations.
