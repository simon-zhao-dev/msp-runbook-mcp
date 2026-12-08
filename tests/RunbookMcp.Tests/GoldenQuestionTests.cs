using System.Text.Json;
using Xunit.Abstractions;

namespace RunbookMcp.Tests;

/// <summary>
/// Search quality check: each golden question names the runbook or ticket that should come back.
/// Prints hit@1, hit@3 and hit@5 so you can compare v1 keyword search against later versions.
/// </summary>
public class GoldenQuestionTests(ITestOutputHelper output)
{
    // Raise this as search improves. Fails the build if quality drops below it.
    private const double MinimumHitAt3 = 0.85;

    private sealed record Golden(string Client, string Kind, string Question, string Expected);

    [Fact]
    public void Golden_questions_find_the_expected_source()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "golden-questions.json");
        var questions = JsonSerializer.Deserialize<List<Golden>>(
            File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        var kb = TestData.KnowledgeBase;
        int hitAt1 = 0, hitAt3 = 0, hitAt5 = 0;

        foreach (var q in questions)
        {
            var ids = q.Kind == "ticket"
                ? kb.FindSimilarTickets(q.Client, q.Question, 5).Select(h => h.TicketId).ToList()
                : kb.SearchRunbooks(q.Client, q.Question, 5).Select(h => h.RunbookId).ToList();

            var rank = ids.IndexOf(q.Expected);
            if (rank == 0) hitAt1++;
            if (rank is >= 0 and < 3) hitAt3++;
            if (rank >= 0) hitAt5++;

            output.WriteLine($"{(rank is >= 0 and < 3 ? "PASS" : rank >= 0 ? "TOP5" : "MISS")}  [{q.Client}] {q.Question}  ->  {string.Join(", ", ids)}");
        }

        var scoreAt1 = (double)hitAt1 / questions.Count;
        var scoreAt3 = (double)hitAt3 / questions.Count;
        var scoreAt5 = (double)hitAt5 / questions.Count;
        output.WriteLine($"hit@1 = {scoreAt1:P0}, hit@3 = {scoreAt3:P0}, hit@5 = {scoreAt5:P0} ({questions.Count} questions)");

        Assert.True(scoreAt3 >= MinimumHitAt3, $"hit@3 was {scoreAt3:P0}, below the {MinimumHitAt3:P0} minimum.");
    }
}
