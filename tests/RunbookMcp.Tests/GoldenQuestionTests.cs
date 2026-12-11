using RunbookMcp.Core;
using Xunit.Abstractions;

namespace RunbookMcp.Tests;

/// <summary>
/// Search quality check: each golden question names the runbook or ticket that should come back.
/// Compares keyword search, embeddings only and hybrid search on the same questions, split by how close
/// the question's wording is to the data.
/// </summary>
public class GoldenQuestionTests(ITestOutputHelper output)
{
    // Raise this as search improves. Fails the build if quality drops below it.
    private const double MinimumHitAt3 = 0.85;

    /// <summary>One question's results. Rank is 1 for the first result, or null if the expected ID didn't come back.</summary>
    private sealed record Outcome(GoldenQuestion Golden, IReadOnlyList<string> Ids, IReadOnlyList<double> Scores, int? Rank)
    {
        /// <summary>The first two results have the same score, so the tie-break rule decided which came first.</summary>
        public bool TiedForFirst => Scores.Count > 1 && Scores[0] == Scores[1];
    }

    private sealed record Method(string Name, List<Outcome> Outcomes);

    [Fact]
    public void Golden_questions_find_the_expected_source()
    {
        var keyword = new Method("keyword", Evaluate(TestData.KnowledgeBase));
        var embeddings = new Method("embeddings only", Evaluate(TestData.EmbeddingsOnly));
        var hybrid = new Method("hybrid", Evaluate(TestData.Hybrid));
        Method[] methods = [keyword, embeddings, hybrid];

        foreach (var method in methods)
        {
            WriteQuestions(method);
        }

        WriteScores(methods);
        WriteRankChanges(keyword, embeddings, hybrid);
        WriteResultCounts(methods);

        // Embeddings only is there for comparison and isn't a mode the server offers, so it has no minimum.
        AssertMinimum(keyword);
        AssertMinimum(hybrid);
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

    /// <summary>
    /// Pins the embeddings-only and hybrid hit@1 published in the README. If they change on purpose,
    /// update these numbers and the README table in the same commit.
    /// </summary>
    [Fact]
    public void Embedding_results_match_the_published_results()
    {
        Assert.Equal((27, 11), HitsAt1(TestData.EmbeddingsOnly));
        Assert.Equal((27, 10), HitsAt1(TestData.Hybrid));

        static (int Close, int Reworded) HitsAt1(KnowledgeBase kb)
        {
            var outcomes = Evaluate(kb);
            return (HitsAt(1, WithWording(outcomes, Wording.Close)), HitsAt(1, WithWording(outcomes, Wording.Reworded)));
        }
    }

    private static List<Outcome> Evaluate(KnowledgeBase kb) =>
        GoldenQuestion.LoadAll().Select(golden =>
        {
            // Ask for the maximum, not the default 5, so a question that drops out of the top 5 still gets a rank.
            var hits = golden.Kind == "ticket"
                ? kb.FindSimilarTickets(golden.Client, golden.Question, KnowledgeBase.MaxResultsLimit)
                    .Select(h => (Id: h.TicketId, h.Score)).ToList()
                : kb.SearchRunbooks(golden.Client, golden.Question, KnowledgeBase.MaxResultsLimit)
                    .Select(h => (Id: h.RunbookId, h.Score)).ToList();

            var index = hits.FindIndex(h => h.Id == golden.Expected);
            return new Outcome(
                golden,
                hits.Select(h => h.Id).ToList(),
                hits.Select(h => h.Score).ToList(),
                index < 0 ? null : index + 1);
        }).ToList();

    private static List<Outcome> WithWording(IEnumerable<Outcome> outcomes, Wording wording) =>
        outcomes.Where(o => o.Golden.Wording == wording).ToList();

    private static int HitsAt(int k, IEnumerable<Outcome> outcomes) => outcomes.Count(o => o.Rank <= k);

    private static void AssertMinimum(Method method)
    {
        var scoreAt3 = (double)HitsAt(3, method.Outcomes) / method.Outcomes.Count;
        Assert.True(
            scoreAt3 >= MinimumHitAt3,
            $"{method.Name} hit@3 was {scoreAt3:P0}, below the {MinimumHitAt3:P0} minimum.");
    }

    private void WriteQuestions(Method method)
    {
        output.WriteLine($"--- {method.Name} ---");
        foreach (var outcome in method.Outcomes)
        {
            var label = outcome.Rank <= 3 ? "PASS" : outcome.Rank <= 5 ? "TOP5" : "MISS";
            output.WriteLine(
                $"{label}  [{outcome.Golden.Client}] {outcome.Golden.Question}  ->  {string.Join(", ", outcome.Ids.Take(5))}");
        }

        output.WriteLine("");
    }

    private void WriteScores(Method[] methods)
    {
        output.WriteLine($"{"",-14}" + string.Concat(methods.Select(m => $"   {m.Name,-20}")));
        output.WriteLine($"{"Questions",-10} {"n",3}" + string.Concat(methods.Select(_ => $"   {"hit@1",6} {"hit@3",6} {"hit@5",6}")));
        WriteRow("All", outcomes => outcomes);
        WriteRow("Close", outcomes => WithWording(outcomes, Wording.Close));
        WriteRow("Reworded", outcomes => WithWording(outcomes, Wording.Reworded));
        output.WriteLine("");

        void WriteRow(string name, Func<List<Outcome>, List<Outcome>> select)
        {
            var cells = methods.Select(m => select(m.Outcomes)).Select(o => $"   {Cell(1, o)} {Cell(3, o)} {Cell(5, o)}");
            output.WriteLine($"{name,-10} {select(methods[0].Outcomes).Count,3}" + string.Concat(cells));
        }

        static string Cell(int k, List<Outcome> outcomes) => $"{$"{HitsAt(k, outcomes)}/{outcomes.Count}",6}";
    }

    private void WriteRankChanges(Method before, Method embeddings, Method after)
    {
        output.WriteLine($"Rank changes, {before.Name} -> {after.Name} ({embeddings.Name} rank in brackets)");
        var unchanged = 0;
        for (var i = 0; i < before.Outcomes.Count; i++)
        {
            var (oldRank, newRank) = (before.Outcomes[i].Rank, after.Outcomes[i].Rank);
            if (oldRank == newRank)
            {
                unchanged++;
                continue;
            }

            var label = (newRank ?? int.MaxValue) < (oldRank ?? int.MaxValue) ? "IMPROVED" : "WORSE";
            var golden = after.Outcomes[i].Golden;
            output.WriteLine(
                $"{label,-8}  {Show(oldRank),2} -> {Show(newRank),-2} [{Show(embeddings.Outcomes[i].Rank)}]  " +
                $"{golden.Wording,-8}  {golden.Expected}  {golden.Question}");
        }

        output.WriteLine($"Unchanged: {unchanged}. First place decided by the tie-break: {after.Outcomes.Count(o => o.TiedForFirst)}.");
        output.WriteLine("");

        static string Show(int? rank) => rank?.ToString() ?? "-";
    }

    // Weak matches are a cost: the assistant reads every result it gets.
    private void WriteResultCounts(Method[] methods)
    {
        output.WriteLine($"Results returned, at the default of {KnowledgeBase.DefaultMaxResults}");
        foreach (var method in methods)
        {
            var counts = method.Outcomes.Select(o => Math.Min(o.Ids.Count, KnowledgeBase.DefaultMaxResults)).ToList();
            output.WriteLine(
                $"{method.Name,-16} average {counts.Average():F2}, " +
                $"questions with fewer than {KnowledgeBase.DefaultMaxResults}: {counts.Count(c => c < KnowledgeBase.DefaultMaxResults)}");
        }
    }
}
