# MSP Runbook MCP Server

An [MCP](https://modelcontextprotocol.io) server in C# that lets AI assistants (Claude Desktop, GitHub Copilot in
VS Code, or any MCP client) search a managed service provider's runbooks and past tickets, **scoped to one client**,
and cite the source.

**Articles:**

- [How I measured whether my MCP server finds the right answer](https://simon-zhao-dev.hashnode.dev/measuring-mcp-server-search-quality), on the design, the test set and the search results.
- [Keyword vs. Embeddings vs. Hybrid Search in C# (.NET)](https://simon-zhao-dev.hashnode.dev/hybrid-search-vs-embeddings-mcp-server), on adding hybrid search and comparing the three methods.
- [Keyword vs. Embeddings vs. Hybrid Search on Exact Terms](https://simon-zhao-dev.hashnode.dev/hybrid-search-second-twice-still-won), on the exact-term question set: error codes, serial numbers and ticket IDs.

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
                        ├─ Search         (one partition per client)
                        │    ├─ keyword:  BM25 (default)
                        │    └─ hybrid:   BM25 + embeddings, merged by rank
                        └─ Loaders        (Markdown runbooks, tickets CSV, stored embeddings)
                            │
                            ▼
                         data/  (loaded once at startup)
```

All logic lives in `RunbookMcp.Core`, which has no package dependencies, so the same library can later power a web app
or a Teams bot. Embedding models are called from a separate library, `RunbookMcp.Embeddings`.

## Run it

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/simon-zhao-dev/msp-runbook-mcp.git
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

### Turn on hybrid search

By default the server searches by keywords and needs nothing but .NET. Hybrid search also finds tickets and runbooks
that describe the same problem in different words. It needs [Ollama](https://ollama.com) running on your computer:

```bash
ollama pull nomic-embed-text:v1.5
```

Then add `--SearchMode hybrid` to the server's arguments. For Claude Desktop:

```json
"args": [
  "run", "--project", "/ABSOLUTE/PATH/msp-runbook-mcp/src/RunbookMcp.Server",
  "--", "--DataPath", "/ABSOLUTE/PATH/msp-runbook-mcp/data", "--SearchMode", "hybrid"
]
```

| Setting | Default | |
| --- | --- | --- |
| `SearchMode` | `keyword` | `keyword` or `hybrid` |
| `Embeddings:Endpoint` | `http://localhost:11434` | Where Ollama runs |
| `RrfK` | `60` | How rankings are merged; higher values flatten the difference between ranks |

In hybrid mode the server won't start if Ollama or the model is missing. If Ollama stops later, searches return an
error. They never switch to keyword search silently.

Hybrid search always returns something, even when nothing fits: it ranks every document by similarity, with no cutoff.
Keyword search returns only documents that share a word with the query. The tool descriptions tell the assistant to
check that results fit the question.

The `score` in search results only compares results within one search. Its scale differs between the modes: a good
keyword match might score 10, while hybrid scores are around 0.03.

## Data

Everything in `data/` is **synthetic**: a fictional MSP with five fictional clients
(dental clinic, law office, accounting firm, construction company, veterinary clinic) and about 100 tickets.

```
data/
  clients.json
  clients/<client-id>/
    runbooks/*.md     # front matter (id, title, tags, updated) + "## " sections
    tickets.csv       # ticket_id, opened, title, description, resolution, category
    embeddings.jsonl  # one vector per section and ticket, generated by the embed command
```

The client always comes from the folder name, never from file contents, so a mislabeled row can't leak into
another client's results.

After changing a runbook, a ticket or a question in either question set, update the stored embeddings. This needs Ollama, and only
embeds what changed:

```bash
dotnet run --project src/RunbookMcp.Cli -- embed
```

If your data is in another folder, add `--DataPath <folder>` and run the command from this repo.

If you forget, `dotnet test` fails and names what is out of date. If you use this with real client data, treat
`embeddings.jsonl` as being as sensitive as the tickets it was made from.

## Search quality

Two question sets list questions with the runbook or ticket that should come back:
`tests/RunbookMcp.Tests/golden-questions.json` (39 questions in everyday words) and `golden-questions-exact.json`
(20 questions built around exact terms such as error codes). `dotnet test` compares keyword search, embeddings only and
hybrid search on both, and fails if hit@3 for keyword or hybrid search drops below the minimum set in
`GoldenQuestionTests.cs` for that set. The vectors are stored in the repo, so this doesn't
need Ollama. Run `dotnet test --logger "console;verbosity=detailed"` to see the scores and each question's result.

## Results

39 golden questions over 5 clients, 108 tickets and 14 runbooks. hit@1 is the share of questions where the expected
runbook or ticket comes first.

| hit@1 | Count | Keyword | Embeddings only | Hybrid |
| --- | --- | --- | --- | --- |
| All | 39 | 33 (85%) | 38 (97%) | 37 (95%) |
| Wording close to the data | 27 | 27 (100%) | 27 (100%) | 27 (100%) |
| Deliberately reworded | 12 | 6 (50%) | 11 (92%) | 10 (83%) |

hit@3 is 100% for all three. These are the same numbers as in v0.2.0: adding the nine exact-term tickets changed no
question's rank.

Keyword search finds the right source, but often doesn't rank it first when the technician uses different words. Hybrid
search closes most of that gap: five questions improved and none got worse.

It doesn't fix everything. "Superintendent is building off outdated blueprints on his tablet" should find the ticket
about old drawings. Embeddings rank it first, but hybrid search ranks it second, behind a lost tablet that both methods
rank high.

How to read these numbers:

- The set is small, and the questions were written by the same author as the data, so real questions will likely
  score lower.
- Embeddings alone are ahead of hybrid by one question, which is too few to call a winner. This set has no searches
  for exact terms such as error codes or serial numbers, where keyword search is usually strong; the next section
  covers those.
- Two of hybrid's ten reworded hits were ties in the merged ranking, decided by a rule: the better embedding rank wins.
  The rule and all other settings were fixed before the first hybrid run.
- Each client has only 2 or 3 runbooks and 16 to 26 tickets, so a top-3 hit is easier here than in a real MSP's data.
- Runbook questions count as a hit if the right runbook comes back, even if it's a different section.

### Exact terms

20 questions built around a term a technician would paste: Windows error codes, Entra sign-in error codes, KB numbers,
hostnames, serial numbers and asset tags, model numbers and versions, and ticket IDs. Half are the term alone
(`0x80070005`), half put it in a sentence ("Why is an attorney getting AADSTS50076 at sign-in?"). Nine tickets were added
to the data for them.

| hit@1 | Count | Keyword | Embeddings only | Hybrid |
| --- | --- | --- | --- | --- |
| All, without ticket IDs | 18 | 16 (89%) | 11 (61%) | 15 (83%) |
| Term alone | 9 | 9 (100%) | 5 (56%) | 9 (100%) |
| Term in a sentence | 9 | 7 (78%) | 6 (67%) | 6 (67%) |
| Ticket IDs (not in "All") | 2 | 1 | 0 | 0 |

hit@3 is 100% for all three on the 18. The minimum here is 75%, for keyword and hybrid search.

Keyword search is at its best here. Each term asked on its own appears in only one document, so that document comes
first every time. Embeddings only see the term's general shape: they rank `0x80070005` second, behind a ticket with a different
`0x8007` code. Hybrid search keeps keyword's result on every term alone, because a document both methods find always
outranks one that only embeddings find.

In sentences, the other words decide more. Hybrid search moved one question up and two down compared with keyword search.
"Why does Windows update fail with 0x80070643 on the front desk PC?" is third in all three modes, behind the
two other failed-update tickets; the first one is about the front desk PC.

How to read these numbers:

- Each term type has only 2 to 4 questions, so one question moves its share by 25 to 50 points.
- Most terms were written into the data for these questions, and each term asked on its own appears in only one
  document. Real data has more repeats and typos.
- Ticket IDs aren't in the searched text. "DC-1042" finds nothing by keyword. "What was the fix in HL-2205?" found
  HL-2205 first by accident: the ID splits into `hl` and `2205`, and `hl` matches the group name `HL-VPN-Users` in
  that ticket's text.
- "KB 5034441" with a space splits into two tokens that don't match `KB5034441`. Keyword search still ranked the right
  ticket first, because of the word "install" in its title.
- Search settings were fixed in v0.2.0, the questions were committed before they were first searched, and seven
  predictions were written before the first run. Three of them were wrong, at least in part.

### What hybrid search costs

| | Keyword | Hybrid |
| --- | --- | --- |
| Typical query (p50) | 0.011 ms | 11.5 ms |
| Slow query (p95) | 0.039 ms | 17.2 ms |
| First query after Ollama unloaded the model | same | 290 ms |
| Loading the data at startup | 27 ms | 39 ms |
| Checking Ollama at startup, model not loaded | none | 288 ms |
| Memory for the loaded data | 0.6 MB | 1.6 MB |
| Memory for the model, in Ollama | none | 321 MB |
| Average results per question, out of 5 | 4.87 | 5.00 |

Measured on an Apple M3. About 99% of a hybrid query is spent embedding the question. By default, Ollama unloads a model
after about 5 idle minutes, so occasional searches often take the slower time. The extra results are the weak matches
described above, which the assistant has to filter out. To measure it on your computer, run
`dotnet run -c Release --project src/RunbookMcp.Cli -- bench`.

## Roadmap

- [x] v1: keyword (BM25) search, client isolation, golden-question evaluation
- [x] v2: hybrid search with embeddings (in memory, cached for CI)
- [x] v3: exact-term question set (error codes, serial numbers, ticket IDs)

Later, as part of a web app built on this core library:

- [ ] HTTP transport for remote use
- [ ] pgvector storage

Maybe:

- [ ] Connectors for MSP ticketing and documentation tools

## License

MIT
