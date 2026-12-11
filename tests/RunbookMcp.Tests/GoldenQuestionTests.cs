using RunbookMcp.Core;
using Xunit.Abstractions;
using static RunbookMcp.Tests.QuestionSetReport;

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

    private static readonly Row<GoldenQuestion>[] Rows =
    [
        new("All", _ => true),
        new("Close", q => q.Wording == Wording.Close),
        new("Reworded", q => q.Wording == Wording.Reworded)
    ];

    [Fact]
    public void Golden_questions_find_the_expected_source()
    {
        var questions = GoldenQuestion.LoadAll();
        var keyword = Run("keyword", TestData.KnowledgeBase, questions);
        var embeddings = Run("embeddings only", TestData.EmbeddingsOnly, questions);
        var hybrid = Run("hybrid", TestData.Hybrid, questions);

        Write(output, keyword, embeddings, hybrid, Rows, q => q.Wording.ToString());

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
        var outcomes = Evaluate(TestData.KnowledgeBase, GoldenQuestion.LoadAll());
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
            var outcomes = Evaluate(kb, GoldenQuestion.LoadAll());
            return (HitsAt(1, WithWording(outcomes, Wording.Close)), HitsAt(1, WithWording(outcomes, Wording.Reworded)));
        }
    }

    private static List<Outcome<GoldenQuestion>> WithWording(
        IEnumerable<Outcome<GoldenQuestion>> outcomes, Wording wording) =>
        outcomes.Where(o => o.Question.Wording == wording).ToList();

    private static void AssertMinimum(Method<GoldenQuestion> method)
    {
        var scoreAt3 = (double)HitsAt(3, method.Outcomes) / method.Outcomes.Count;
        Assert.True(
            scoreAt3 >= MinimumHitAt3,
            $"{method.Name} hit@3 was {scoreAt3:P0}, below the {MinimumHitAt3:P0} minimum.");
    }
}
