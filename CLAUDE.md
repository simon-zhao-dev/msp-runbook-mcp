# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

A C# (.NET 10) MCP server that lets AI assistants search an MSP's runbooks and past tickets, **scoped to one client**,
and cite the source. Transport is stdio.

## Commands

```bash
dotnet build
dotnet test
dotnet test --logger "console;verbosity=detailed"                # shows golden-question PASS/MISS lines and hit@1/hit@3
dotnet test --filter "FullyQualifiedName~ClientIsolationTests"   # one test class
dotnet test --filter "FullyQualifiedName~GoldenQuestionTests.Golden_questions_find_the_expected_source"  # one test

# Run the server under the MCP Inspector
npx @modelcontextprotocol/inspector dotnet run --project src/RunbookMcp.Server -- --DataPath ./data
```

CI (`.github/workflows/ci.yml`) runs restore, a Release build and detailed-logger tests on ubuntu. There is no separate linter.
Shared build settings (target framework, nullable, implicit usings) live in `Directory.Build.props`; the solution file is `MspRunbookMcp.slnx`.

## Architecture

- **`RunbookMcp.Core`**: all logic, and **no NuGet dependencies by design** (parsing and BM25 search are hand-written
  to stay readable). Keep it that way; it's meant to be reused later by a web app or Teams bot.
- **`RunbookMcp.Server`**: thin MCP host (`ModelContextProtocol` SDK, `WithToolsFromAssembly`). Tools in
  `Tools/RunbookTools.cs` just call `KnowledgeBase` and serialize results to JSON. A `ClientAccessException` is
  returned as `{"error": "..."}` so the assistant can recover (e.g. by calling `list_clients`), not thrown.
  Assembly name is `runbook-mcp`.
- **stdout is the MCP protocol channel.** All logging is routed to stderr in `Program.cs`; never write to stdout
  from server code.

### Data flow

`KnowledgeBase.Load` reads everything once at startup (so bad data fails fast) from the data folder, resolved by
`DataFolder.Resolve`: `--DataPath`, else `RUNBOOK_DATA`, else the nearest `data/clients.json` walking up from the
current directory or app base directory. Tests rely on this walk-up (`TestData.cs` calls `Resolve(null)`), so they
use the repo's real `data/` folder.

Each client in `data/clients.json` gets a `ClientPartition` with its own two `ISearchIndex` instances (runbook
sections, tickets), currently `Bm25Index`; v2 hybrid search is meant to plug in behind that interface. Indexing boosts fields by repeating text (runbook title/tags/heading twice, ticket title twice) — see
`ClientPartition.Load`. `Tokenizer` lowercases, drops stop words and does a crude suffix stem.

### Client isolation (the core invariant)

- Every query goes through `KnowledgeBase.GetClient` (the "client guard"): missing or unknown client ID throws
  `ClientAccessException`. There must never be a code path that searches across clients.
- A document's client comes from its **folder name**, never from file contents (`client:` front matter and the
  `client` CSV column are ignored), so mislabeled data can't leak into another client.
- Client IDs and runbook IDs must match `^[a-z0-9][a-z0-9-]*$`.
- `ClientIsolationTests` covers this, including a per-client theory that searches topics shared across clients;
  extend it when adding tools or data paths. Ticket ID prefixes are unique per client (DC-, HL-, LA-, NB-, RV-).

## Data format

```
data/clients.json                          # [{ id, name, description }]
data/clients/<client-id>/runbooks/*.md     # front matter (id, title, tags, updated) + one section per "## " heading
data/clients/<client-id>/tickets.csv       # ticket_id, client, opened, title, description, resolution, category
```

Runbook parsing (`RunbookParser`): front matter is simple `key: value` lines; `id` defaults to the file name; text
before the first `## ` becomes the "Overview" section; `# ` lines only set the title. Sections are addressed by a slug
of the heading (`get_runbook_section` matches exact slug, then substring). All demo data is synthetic.

## Search quality gate

`tests/RunbookMcp.Tests/golden-questions.json` lists `{client, kind: "ticket"|"runbook", wording: "close"|"reworded", question, expected}`.
`GoldenQuestionTests` fails if hit@3 drops below `MinimumHitAt3` (0.85). When changing tokenizer, boosting or
ranking, run tests with the detailed logger and compare hit@1/hit@3/hit@5; when adding demo data, add golden questions for it.
Raise the threshold as search improves rather than lowering it.

## Design doc vs. code

The v1 design doc is private: `docs/` is gitignored, so it exists only on the maintainer's machine. Don't commit it or
link to it from public files. Where it's available, treat it as the v1 plan, not a spec of the current code:

- **Deliberate:** the doc lists Markdig, YamlDotNet and CsvHelper; the code uses hand-written parsers instead so Core
  has no dependencies. Don't add those packages to "match the doc".
- The doc's "Open questions" about packaging (`dotnet tool` or Docker image) and HTTP transport in v1 are still
  undecided; ask rather than assume. Demo clients: settled at 5.

## Notes

- `ModelContextProtocol` is pinned to an exact version so SDK releases can't break the build. The tests don't reference
  the Server project, so after upgrading it, also run the server (e.g. with the MCP Inspector).
- Roadmap (README): more demo clients, v2 hybrid search with embeddings + pgvector, HTTP transport, PSA/doc-tool connectors.
