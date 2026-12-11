using System.Text.Json;
using System.Text.Json.Serialization;
using RunbookMcp.Core;
using Xunit.Abstractions;

namespace RunbookMcp.Tests;

/// <summary>
/// Search quality check: each golden question names the runbook or ticket that should come back.
/// Prints hit@1, hit@3 and hit@5, split by how close the question's wording is to the data,
/// so you can compare v1 keyword search against later versions.
/// </summary>
public class GoldenQuestionTests(ITestOutputHelper output)
{
    // Raise this as search improves. Fails the build if quality drops below it.
    private const double MinimumHitAt3 = 0.85;

    /// <summary>Whether a question uses the data's own words or was deliberately reworded.</summary>
    private enum Wording
    {
        Close,
        Reworded
    }

    // "required" makes a missing label fail to load instead of silently counting as Close.
    private sealed record Golden
    {
        public required string Client { get; init; }
        public required string Kind { get; init; }
        public required Wording Wording { get; init; }
        public required string Question { get; init; }
        public required string Expected { get; init; }
    }

    /// <summary>One question's results. Rank is 1 for the first result, or null if the expected ID didn't come back.</summary>
    private sealed record Outcome(Golden Golden, IReadOnlyList<string> Ids, int? Rank);

    [Fact]
    public void Golden_questions_find_the_expected_source()
    {
        var outcomes = Evaluate(TestData.KnowledgeBase);

        foreach (var (golden, ids, rank) in outcomes)
        {
            var label = rank <= 3 ? "PASS" : rank <= 5 ? "TOP5" : "MISS";
            output.WriteLine($"{label}  [{golden.Client}] {golden.Question}  ->  {string.Join(", ", ids.Take(5))}");
        }

        output.WriteLine("");
        output.WriteLine($"{"Questions",-10} {"n",3}  {"hit@1",6} {"hit@3",6} {"hit@5",6}");
        WriteScores("All", outcomes);
        WriteScores("Close", WithWording(outcomes, Wording.Close));
        WriteScores("Reworded", WithWording(outcomes, Wording.Reworded));

        var scoreAt3 = (double)HitsAt(3, outcomes) / outcomes.Count;
        Assert.True(scoreAt3 >= MinimumHitAt3, $"hit@3 was {scoreAt3:P0}, below the {MinimumHitAt3:P0} minimum.");
    }

    /// <summary>
    /// Pins the v0.1.0 keyword results published in the README. If you change the tokenizer, the ranking
    /// or the questions on purpose, update these numbers and the README table in the same commit.
    /// </summary>
    [Fact]
    public void Keyword_baseline_matches_the_published_results()
    {
        var outcomes = Evaluate(TestData.KnowledgeBase);
        var close = WithWording(outcomes, Wording.Close);
        var reworded = WithWording(outcomes, Wording.Reworded);

        Assert.Equal(27, close.Count);
        Assert.Equal(27, HitsAt(1, close));
        Assert.Equal(27, HitsAt(3, close));

        Assert.Equal(12, reworded.Count);
        Assert.Equal(6, HitsAt(1, reworded));
        Assert.Equal(12, HitsAt(3, reworded));
    }

    private static List<Outcome> Evaluate(KnowledgeBase kb) =>
        LoadQuestions().Select(golden =>
        {
            // Ask for the maximum, not the default 5, so a question that drops out of the top 5 still gets a rank.
            var ids = golden.Kind == "ticket"
                ? kb.FindSimilarTickets(golden.Client, golden.Question, KnowledgeBase.MaxResultsLimit)
                    .Select(h => h.TicketId).ToList()
                : kb.SearchRunbooks(golden.Client, golden.Question, KnowledgeBase.MaxResultsLimit)
                    .Select(h => h.RunbookId).ToList();

            var index = ids.IndexOf(golden.Expected);
            return new Outcome(golden, ids, index < 0 ? null : index + 1);
        }).ToList();

    private static List<Golden> LoadQuestions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) }
        };
        var path = Path.Combine(AppContext.BaseDirectory, "golden-questions.json");
        return JsonSerializer.Deserialize<List<Golden>>(File.ReadAllText(path), options)!;
    }

    private static List<Outcome> WithWording(IEnumerable<Outcome> outcomes, Wording wording) =>
        outcomes.Where(o => o.Golden.Wording == wording).ToList();

    private static int HitsAt(int k, IEnumerable<Outcome> outcomes) => outcomes.Count(o => o.Rank <= k);

    private void WriteScores(string name, IReadOnlyCollection<Outcome> outcomes)
    {
        string Cell(int k) => $"{HitsAt(k, outcomes)}/{outcomes.Count}";
        output.WriteLine($"{name,-10} {outcomes.Count,3}  {Cell(1),6} {Cell(3),6} {Cell(5),6}");
    }
}
