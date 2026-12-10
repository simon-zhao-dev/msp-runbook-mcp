using System.Text.Json;
using System.Text.RegularExpressions;
using RunbookMcp.Core.Loading;
using RunbookMcp.Core.Search;

namespace RunbookMcp.Core;

/// <summary>
/// All clients' runbooks and tickets, loaded once at startup and partitioned by client.
/// Every query goes through <see cref="GetClient"/>, the client guard: no client ID, no results.
/// </summary>
public sealed partial class KnowledgeBase
{
    public const int DefaultMaxResults = 5;
    public const int MaxResultsLimit = 20;

    private readonly Dictionary<string, ClientPartition> _clients;

    private KnowledgeBase(Dictionary<string, ClientPartition> clients)
    {
        _clients = clients;
        Clients = clients.Values.Select(c => c.Info).OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
    }

    public IReadOnlyList<ClientInfo> Clients { get; }

    public static KnowledgeBase Load(string dataRoot)
    {
        var root = Path.GetFullPath(dataRoot);
        var clientsFile = Path.Combine(root, "clients.json");
        if (!File.Exists(clientsFile))
        {
            throw new FileNotFoundException($"clients.json not found in '{root}'.", clientsFile);
        }

        var infos = JsonSerializer.Deserialize<List<ClientInfo>>(
            File.ReadAllText(clientsFile),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];

        var partitions = new Dictionary<string, ClientPartition>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in infos)
        {
            if (!SafeId().IsMatch(info.Id))
            {
                throw new FormatException(
                    $"Client ID '{info.Id}' is invalid. Use lowercase letters, digits and hyphens.");
            }

            var clientFolder = Path.Combine(root, "clients", info.Id);
            partitions[info.Id] = ClientPartition.Load(info, clientFolder, root);
        }

        return new KnowledgeBase(partitions);
    }

    /// <summary>The client guard. Throws unless the ID names exactly one known client.</summary>
    public ClientPartition GetClient(string? clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new ClientAccessException("A client ID is required. Call list_clients to see valid IDs.");
        }

        if (!_clients.TryGetValue(clientId.Trim(), out var partition))
        {
            throw new ClientAccessException(
                $"Unknown client '{clientId}'. Call list_clients to see valid IDs.");
        }

        return partition;
    }

    public IReadOnlyList<RunbookHit> SearchRunbooks(string? clientId, string query, int maxResults = DefaultMaxResults)
    {
        var client = GetClient(clientId);
        return client.RunbookIndex
            .Search(query, Clamp(maxResults))
            .Select(r => new RunbookHit(
                r.Item.Runbook.Id,
                r.Item.Runbook.Title,
                r.Item.Section.Heading,
                Excerpt(r.Item.Section.Text),
                r.Item.Runbook.RelativePath,
                r.Score))
            .ToList();
    }

    public SectionResult GetRunbookSection(string? clientId, string runbookId, string? section = null)
    {
        var client = GetClient(clientId);

        if (string.IsNullOrWhiteSpace(runbookId) || !SafeId().IsMatch(runbookId.Trim().ToLowerInvariant()))
        {
            throw new ClientAccessException(
                $"'{runbookId}' is not a valid runbook ID. Use an ID returned by search_runbooks.");
        }

        if (!client.Runbooks.TryGetValue(runbookId.Trim(), out var runbook))
        {
            throw new ClientAccessException(
                $"Runbook '{runbookId}' was not found for client '{client.Info.Id}'.");
        }

        if (string.IsNullOrWhiteSpace(section))
        {
            var whole = string.Join(
                "\n\n",
                runbook.Sections.Select(s => $"## {s.Heading}\n\n{s.Text}"));
            return new SectionResult(runbook.Id, runbook.Title, null, whole, runbook.RelativePath);
        }

        var wanted = RunbookParser.Slugify(section);
        var match = runbook.Sections.FirstOrDefault(s => s.Slug == wanted)
            ?? runbook.Sections.FirstOrDefault(s => s.Slug.Contains(wanted, StringComparison.Ordinal));

        if (match is null)
        {
            var available = string.Join(", ", runbook.Sections.Select(s => $"\"{s.Heading}\""));
            throw new ClientAccessException(
                $"Section '{section}' not found in '{runbook.Id}'. Available sections: {available}.");
        }

        return new SectionResult(runbook.Id, runbook.Title, match.Heading, match.Text, runbook.RelativePath);
    }

    public IReadOnlyList<TicketHit> FindSimilarTickets(string? clientId, string description, int maxResults = DefaultMaxResults)
    {
        var client = GetClient(clientId);
        return client.TicketIndex
            .Search(description, Clamp(maxResults))
            .Select(r => new TicketHit(
                r.Item.TicketId,
                r.Item.Title,
                r.Item.Opened,
                r.Item.Category,
                r.Item.Description,
                r.Item.Resolution,
                r.Score))
            .ToList();
    }

    private static int Clamp(int maxResults) =>
        maxResults <= 0 ? DefaultMaxResults : Math.Min(maxResults, MaxResultsLimit);

    private static string Excerpt(string text, int maxLength = 240)
    {
        var flat = Regex.Replace(text, @"\s+", " ").Trim();
        return flat.Length <= maxLength ? flat : flat[..maxLength].TrimEnd() + "...";
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex SafeId();
}

/// <summary>One client's documents and search indexes. Nothing in here can see another client.</summary>
public sealed class ClientPartition
{
    private ClientPartition(ClientInfo info)
    {
        Info = info;
    }

    public ClientInfo Info { get; }

    public Dictionary<string, Runbook> Runbooks { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<Ticket> Tickets { get; } = [];

    public ISearchIndex<(Runbook Runbook, RunbookSection Section)> RunbookIndex { get; } =
        new Bm25Index<(Runbook Runbook, RunbookSection Section)>();

    public ISearchIndex<Ticket> TicketIndex { get; } = new Bm25Index<Ticket>();

    public static ClientPartition Load(ClientInfo info, string clientFolder, string dataRoot)
    {
        var partition = new ClientPartition(info);

        var runbookFolder = Path.Combine(clientFolder, "runbooks");
        if (Directory.Exists(runbookFolder))
        {
            foreach (var file in Directory.EnumerateFiles(runbookFolder, "*.md").Order(StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(dataRoot, file);
                var runbook = RunbookParser.Parse(File.ReadAllText(file), info.Id, relative);
                if (!partition.Runbooks.TryAdd(runbook.Id, runbook))
                {
                    throw new FormatException($"Duplicate runbook ID '{runbook.Id}' for client '{info.Id}'.");
                }

                // Title and tags are repeated so matches there count for more than matches in body text.
                var boost = $"{runbook.Title} {runbook.Title} {string.Join(' ', runbook.Tags)} {string.Join(' ', runbook.Tags)}";
                foreach (var section in runbook.Sections)
                {
                    partition.RunbookIndex.Add(
                        (runbook, section),
                        $"{boost} {section.Heading} {section.Heading} {section.Text}");
                }
            }
        }

        var ticketFile = Path.Combine(clientFolder, "tickets.csv");
        if (File.Exists(ticketFile))
        {
            foreach (var ticket in TicketCsvParser.Parse(File.ReadAllText(ticketFile), info.Id))
            {
                partition.Tickets.Add(ticket);
                partition.TicketIndex.Add(
                    ticket,
                    $"{ticket.Title} {ticket.Title} {ticket.Category} {ticket.Description} {ticket.Resolution}");
            }
        }

        return partition;
    }
}
