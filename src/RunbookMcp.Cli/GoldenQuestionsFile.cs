using System.Text.Json;

namespace RunbookMcp.Cli;

/// <summary>
/// The search-quality question sets (golden-questions*.json). They belong to this repo's data folder; other data
/// folders don't have them.
/// </summary>
public static class GoldenQuestionsFile
{
    public sealed record Entry(string Client, string Kind, string Question);

    /// <summary>The original 39 questions, which bench uses so its numbers stay comparable.</summary>
    public static string PathFor(string dataRoot) => Path.Combine(FolderFor(dataRoot), "golden-questions.json");

    public static IReadOnlyList<string> AllPathsFor(string dataRoot) =>
        Directory.Exists(FolderFor(dataRoot))
            ? Directory.GetFiles(FolderFor(dataRoot), "golden-questions*.json").Order(StringComparer.Ordinal).ToList()
            : [];

    public static string EmbeddingsPathFor(string questionsPath) =>
        Path.ChangeExtension(questionsPath, ".embeddings.jsonl");

    private static string FolderFor(string dataRoot) => Path.Combine(dataRoot, "..", "tests", "RunbookMcp.Tests");

    public static List<Entry> Read(string path) =>
        JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path), JsonSerializerOptions.Web)!;
}
