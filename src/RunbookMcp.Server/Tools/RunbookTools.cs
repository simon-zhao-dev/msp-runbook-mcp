using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using RunbookMcp.Core;

namespace RunbookMcp.Server.Tools;

/// <summary>
/// The MCP tools. Kept thin on purpose: all logic lives in RunbookMcp.Core so the same
/// library can later power the web app and Teams bot.
/// Errors come back as {"error": "..."} so the assistant can read them and recover
/// (for example, by calling list_clients), or tell the user that the embedding service is down.
/// </summary>
[McpServerToolType]
public static class RunbookTools
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    [McpServerTool(Name = "list_clients")]
    [Description("Lists the MSP's clients with their IDs. Call this first when you don't know which client ID to use; every other tool needs one.")]
    public static string ListClients(KnowledgeBase knowledgeBase) =>
        JsonSerializer.Serialize(knowledgeBase.Clients, Json);

    [McpServerTool(Name = "search_runbooks")]
    [Description("Searches one client's runbooks (procedures, setup notes, network details) and returns the best-matching sections with a short excerpt and file path to cite. Use for 'how do we...' or 'what is the setup for...' questions. Follow up with get_runbook_section for full text. Scores only compare results within one search. Results can include weak matches, so check that they fit the question.")]
    public static string SearchRunbooks(
        KnowledgeBase knowledgeBase,
        [Description("Client ID from list_clients, e.g. 'dental-clinic'. Required.")] string client,
        [Description("What the technician is looking for, in plain words.")] string query,
        [Description("Maximum results to return (default 5, max 20).")] int max_results = KnowledgeBase.DefaultMaxResults) =>
        Run(() => knowledgeBase.SearchRunbooks(client, query, max_results));

    [McpServerTool(Name = "get_runbook_section")]
    [Description("Returns the full text of one runbook section, or the whole runbook if no section is given, with its path for citation. Use after search_runbooks when the excerpt isn't enough.")]
    public static string GetRunbookSection(
        KnowledgeBase knowledgeBase,
        [Description("Client ID from list_clients. Required.")] string client,
        [Description("Runbook ID returned by search_runbooks, e.g. 'dental-backup-setup'.")] string runbook_id,
        [Description("Section heading, e.g. 'Restore a single file'. Leave empty for the whole runbook.")] string? section = null) =>
        Run(() => knowledgeBase.GetRunbookSection(client, runbook_id, section));

    [McpServerTool(Name = "find_similar_tickets")]
    [Description("Finds past tickets for one client that look like a new problem, including how each was resolved. Use first when the technician describes a new issue or asks how something was fixed before. Scores only compare results within one search. Results can include weak matches, so check that they fit the question.")]
    public static string FindSimilarTickets(
        KnowledgeBase knowledgeBase,
        [Description("Client ID from list_clients. Required.")] string client,
        [Description("The new problem, in the technician's words.")] string description,
        [Description("Maximum results to return (default 5, max 20).")] int max_results = KnowledgeBase.DefaultMaxResults) =>
        Run(() => knowledgeBase.FindSimilarTickets(client, description, max_results));

    private static string Run<T>(Func<T> action)
    {
        try
        {
            return JsonSerializer.Serialize(action(), Json);
        }
        catch (Exception ex) when (ex is ClientAccessException or SearchUnavailableException)
        {
            if (ex.InnerException is { } cause)
            {
                // The assistant gets the short message; the real cause goes to the log (stderr, never stdout).
                Console.Error.WriteLine($"{ex.Message} Cause: {cause.Message}");
            }

            return JsonSerializer.Serialize(new { error = ex.Message }, Json);
        }
    }
}
