# Puck.Mcp.Tests

The stdio cancellation laws observe the request timer disarming while its operation stays live.
They also buffer a reply before cancellation and check that the client ignores just that id,
as specified by [MCP cancellation](https://modelcontextprotocol.io/specification/2026-07-28/basic/utilities/cancellation).

These laws hold the MCP server, its remote proxy and its hosting over a fixture World server: standard input that ends
only at a well-formed end of file, a blocked standard output's deadline and bounded reply queue, cancellation, closed
and followed attachments, hosted configuration and readiness, and grant revocation and the validated caller. The
operation laws (`OperatorOperationLawTests`) hold that a start, script or capture outlives the call that dispatched it:
a call whose window ends answers pending with its `operationId` and `puck_wait` answers the outcome when it ends; each
World's attachment keeps its order without holding another World; a later session reads an earlier one's record; the
window stays under the client's own tool-call limit; and a refused argument or tool names what the caller meant. The `puck mcp` process interop laws run the composed
`puck` tool and live in [`Puck.Cli.Tests`](../Puck.Cli.Tests/README.md).

## Verification

Run the suite's CPU laws from the repository root:

```powershell
dotnet test --project tests/Puck.Mcp.Tests/Puck.Mcp.Tests.csproj -c Release --filter-not-trait Category=Gpu
```

## Documentation

📚 [Puck.Mcp](../../src/Puck.Mcp/README.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
