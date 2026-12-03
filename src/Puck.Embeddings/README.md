# Puck.Embeddings

`Puck.Embeddings` defines embedding generators, batching, and quantization
for deterministic simulation state in Puck.

The simulation never runs a model directly:
- **Authored text** is compiled into a committed lock file by `puck embed`.
- **Runtime text** is embedded outside the tick by an operator-approved host service.
- **Vectors** enter state as deterministic signed 8-bit components normalized on radius 127.

## Embedding identity

Every generator is built for one `Puck.State.EmbeddingIdentity`: the model name
(for example, `puck-fixture` or `text-embedding-3-small`), its revision, and a
dimension count from 8 to 1,024. `Puck.State` owns the identity and its limits,
so this package references `Puck.State`. See
[Vectors and embedding spaces](../../docs/reference/state/vectors.md#declare-a-space-and-vector-rows).

## Embedding generators

Embedding generation standardizes on Microsoft's provider-agnostic
`IEmbeddingGenerator<string, Embedding<float>>` (`Microsoft.Extensions.AI`).

This package provides the provider-neutral reference generator,
`FixtureEmbeddingGenerator`: an offline generator answering model `puck-fixture`.
Component `i` is signed byte `i mod 32` of
`SHA-256(model ‖ 0 ‖ revision ‖ 0 ‖ dimensions ‖ 0 ‖ text ‖ 0 ‖ ⌊i/32⌋)`, with `-128 → -127`, then normalized.

A hosted model is a provider's implementation of the same interface, in that
provider's own project: `Puck.Embeddings.Azure`'s
`AzureOpenAiEmbeddingGeneratorFactory` builds one over an Azure OpenAI
deployment with an Azure token credential. This package carries no provider SDK.

## Offline clustering

`EMeansTrainer.Fit` trains an unnormalized Euclidean codebook on a row-major
matrix before simulation. Its defaults follow [Bessa et al., e-means](https://arxiv.org/abs/2611.09501):
scaling-law settings, EMA with cosine annealing, proportional donor revival,
and last-epoch means. The last partial batch is retained and its contribution
scaled to the nominal batch size. Its draws (the starting samples, each epoch's
shuffle and donor choice) come from one seeded `Puck.Maths.Pcg32XshRr` stream.
Assignment is exact and SIMD (`VectorFunctions.SquaredDistance`), and with
`Fork` a large batch forks across idle processors through `PoolFork`; the batch
reductions stay serial and in sample order, so forking never changes the
codebook. This is not the paper's specialized GPU or approximate
large-codebook implementation.

See [the authoring workflow](../../docs/reference/state/vectors.md#bake-groups-from-a-fixed-dataset).

## Quantization

`VectorQuantizer.TryQuantizeUnit` maps floating-point embeddings through
`Puck.Maths.SignedByteVectorFunctions.TryQuantizeUnit` into normalized 8-bit signed integer
components admitted into `Puck.State.StateVector`.
