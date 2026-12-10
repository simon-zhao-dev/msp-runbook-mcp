# MSP Runbook MCP Server

An [MCP](https://modelcontextprotocol.io) server in C# that lets AI assistants (Claude Desktop, GitHub Copilot in
VS Code, or any MCP client) search a managed service provider's runbooks and past tickets, **scoped to one client**,
and cite the source.

> Technician: "How did we fix Outlook sync for the dental clinic last time?"
> Assistant: calls `find_similar_tickets`, finds **DC-1042**, and explains the fix: rebuild the Outlook profile,
> then re-add the shared mailbox (source: `clients/dental-clinic/runbooks/outlook-sync.md`).

![Claude Desktop answers "How did we fix that last time?" using the runbook tools and cites ticket DC-1042 and the Outlook sync runbook](assets/demo.gif)

*Claude Desktop with this server connected. Waiting time is cut.*

## Why

MSP technicians support dozens of client environments, each set up differently. The answer to most tickets
already exists somewhere: a runbook, a note, or a ticket someone closed last month. This server makes that
knowledge searchable by an AI assistant, while keeping each client's data separate.

## Tools

| Tool | What it does |
| --- | --- |
| `list_clients` | Lists client IDs and names |
| `search_runbooks` | Ranked runbook sections for one client, with excerpt and file path |
| `get_runbook_section` | Full text of a section (or a whole runbook) for citation |
| `find_similar_tickets` | Past tickets for one client that match a new problem, with their resolutions |

Every search tool **requires a client ID**. An unknown or missing client returns an error, never results from
all clients.

Isolation applies to each search, not to the whole conversation: an assistant can still search several clients one
after another and combine the results in one answer.

## Architecture

```
MCP client ──stdio──> RunbookMcp.Server (tools, thin)
                            │
                            ▼
                      RunbookMcp.Core
                        ├─ Client guard   (no client ID, no results)
                        ├─ BM25 index     (one partition per client)
                        └─ Loaders        (Markdown runbooks, tickets CSV)
                            │
                            ▼
                         data/  (loaded once at startup)
```

All logic lives in `RunbookMcp.Core`, so the same library can later power a web app or a Teams bot.

## Run it

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
git clone <your-repo-url> msp-runbook-mcp
cd msp-runbook-mcp
dotnet build
dotnet test
```

### Try it with the MCP Inspector

```bash
npx @modelcontextprotocol/inspector dotnet run --project src/RunbookMcp.Server -- --DataPath ./data
```

### Use it from VS Code (GitHub Copilot agent mode)

The repo includes `.vscode/mcp.json`. Open the folder in VS Code, start the `msp-runbooks` server from the
MCP view, then ask Copilot Chat in agent mode: *"Use the runbook tools: what's the backup setup for the dental clinic?"*

### Use it from Claude Desktop

Add this to Claude Desktop's config file (`claude_desktop_config.json`), using absolute paths:

```json
{
  "mcpServers": {
    "msp-runbooks": {
      "command": "dotnet",
      "args": [
        "run", "--project", "/ABSOLUTE/PATH/msp-runbook-mcp/src/RunbookMcp.Server",
        "--", "--DataPath", "/ABSOLUTE/PATH/msp-runbook-mcp/data"
      ]
    }
  }
}
```

For a faster start, publish once (`dotnet publish src/RunbookMcp.Server -c Release -o publish`) and point
`command` at `publish/runbook-mcp` (or `runbook-mcp.exe` on Windows) instead of `dotnet run`.

## Data

Everything in `data/` is **synthetic**: a fictional MSP with five fictional clients
(dental clinic, law office, accounting firm, construction company, veterinary clinic) and about 100 tickets.

```
data/
  clients.json
  clients/<client-id>/
    runbooks/*.md     # front matter (id, title, tags, updated) + "## " sections
    tickets.csv       # ticket_id, opened, title, description, resolution, category
```

The client always comes from the folder name, never from file contents, so a mislabeled row can't leak into
another client's results.

## Search quality

`tests/RunbookMcp.Tests/golden-questions.json` lists questions with the runbook or ticket that should come back.
`dotnet test` prints hit@1 and hit@3 and fails if hit@3 drops below the minimum set in `GoldenQuestionTests.cs`.
Run `dotnet test --logger "console;verbosity=detailed"` to see each question's result.

## Roadmap

- [x] v1: keyword (BM25) search, client isolation, golden-question evaluation
- [x] More clients and tickets in the demo data (5 clients, 99 tickets)
- [ ] v2: hybrid search with embeddings (Ollama locally, Azure OpenAI in the cloud) and pgvector
- [ ] HTTP transport for remote use
- [ ] Connectors for MSP ticketing and documentation tools

## License

MIT
