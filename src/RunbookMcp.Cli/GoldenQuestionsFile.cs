using System.Text.Json;

namespace RunbookMcp.Cli;

/// <summary>The search-quality questions. They belong to this repo's data folder; other data folders don't have them.</summary>
public static class GoldenQuestionsFile
{
    public sealed record Entry(string Client, string Kind, string Question);

    public static string PathFor(string dataRoot) =>
        Path.Combine(dataRoot, "..", "tests", "RunbookMcp.Tests", "golden-questions.json");

    public static List<Entry> Read(string path) =>
        JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path), JsonSerializerOptions.Web)!;
}
