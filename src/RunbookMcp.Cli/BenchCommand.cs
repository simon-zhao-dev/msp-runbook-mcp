using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using RunbookMcp.Core;
using RunbookMcp.Core.Search;
using RunbookMcp.Embeddings;

namespace RunbookMcp.Cli;

/// <summary>Measures what hybrid search costs compared with keyword search, and prints it as a Markdown table.</summary>
public static class BenchCommand
{
    /// <summary>Internal commands: load the data once in a fresh process and print the time and memory used.</summary>
    public const string LoadOnceKeyword = "bench-load-keyword";
    public const string LoadOnceHybrid = "bench-load-hybrid";

    private const int LoadRuns = 10;
    private const int ColdRuns = 5;
    private const int QueryRounds = 20;

    private static readonly EmbeddingModel Model = EmbeddingModel.NomicEmbedText;

    /// <summary>Adds up the time spent embedding, to show how much of a search it is.</summary>
    private sealed class TimedEmbedder(IQueryEmbedder inner) : IQueryEmbedder
    {
        public TimeSpan Total { get; set; }

        public float[] EmbedQuery(string text)
        {
            var start = Stopwatch.GetTimestamp();
            var vector = inner.EmbedQuery(text);
            Total += Stopwatch.GetElapsedTime(start);
            return vector;
        }
    }

    private sealed class NoEmbedder : IQueryEmbedder
    {
        public float[] EmbedQuery(string text) => throw new NotSupportedException();
    }

    public static async Task RunAsync(string dataRoot)
    {
#if DEBUG
        Console.Error.WriteLine("Warning: this is a Debug build. Use 'dotnet run -c Release' for numbers worth publishing.");
#endif
        var questions = GoldenQuestionsFile.Read(GoldenQuestionsFile.PathFor(dataRoot));
        using var http = new HttpClient { BaseAddress = EmbeddingService.DefaultOllamaEndpoint };
        using var service = await ConnectAsync();

        Console.Error.WriteLine("Measuring startup...");
        var keywordLoad = MeasureLoad(dataRoot, LoadOnceKeyword);
        var hybridLoad = MeasureLoad(dataRoot, LoadOnceHybrid);

        var coldCheck = new List<double>();
        var warmCheck = new List<double>();
        for (var i = 0; i < ColdRuns; i++)
        {
            await UnloadModelAsync(http);
            coldCheck.Add(await MeasureStartupCheckAsync());
            warmCheck.Add(await MeasureStartupCheckAsync());
        }

        Console.Error.WriteLine("Measuring queries...");
        var keyword = KnowledgeBase.Load(dataRoot);
        var keywordTimes = MeasureQueries(keyword, questions);

        var embedder = new TimedEmbedder(service);
        var hybrid = KnowledgeBase.Load(
            dataRoot, new HybridSearchOptions(embedder, Model) { ModelDigest = service.ModelDigest });
        MeasureQueries(hybrid, questions, rounds: 1); // warm-up, not counted
        embedder.Total = TimeSpan.Zero;
        var hybridTimes = MeasureQueries(hybrid, questions);
        var embeddingShare = embedder.Total.TotalMilliseconds / hybridTimes.Sum();

        var coldQueries = new List<double>();
        for (var i = 0; i < ColdRuns; i++)
        {
            await UnloadModelAsync(http);
            var start = Stopwatch.GetTimestamp();
            Search(hybrid, questions[0]);
            coldQueries.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }

        var vectors = hybrid.Clients.Sum(c => hybrid.GetClient(c.Id).EmbeddingItems.Count);
        var vectorKilobytes = vectors * Model.Dimensions * sizeof(float) / 1024.0;

        Console.WriteLine($"{RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.FrameworkDescription}");
        Console.WriteLine($"{questions.Count} questions x {QueryRounds} rounds, {vectors} vectors, {Model.Name}");
        Console.WriteLine();
        Console.WriteLine("| Measure | Keyword | Hybrid |");
        Console.WriteLine("| --- | --- | --- |");
        Row($"Load data, median of {LoadRuns} new processes", Ms(keywordLoad.Milliseconds), Ms(hybridLoad.Milliseconds));
        Row("Startup check, model already in memory", "n/a", Ms(Percentile(warmCheck, 50)));
        Row("Startup check, model not in memory", "n/a", Ms(Percentile(coldCheck, 50)));
        Row("Memory for vectors (calculated)", "0 KB", Number($"{vectorKilobytes:F0} KB"));
        Row("Managed memory for all loaded data", Number($"{keywordLoad.Kilobytes:F0} KB"), Number($"{hybridLoad.Kilobytes:F0} KB"));
        Row("Memory used by Ollama for the model", "0 MB", Number($"{await GetModelMegabytesAsync(http):F0} MB"));
        Row("Query latency, p50", Ms(Percentile(keywordTimes, 50)), Ms(Percentile(hybridTimes, 50)));
        Row("Query latency, p95", Ms(Percentile(keywordTimes, 95)), Ms(Percentile(hybridTimes, 95)));
        Row("First query after Ollama unloaded the model", "n/a", Ms(Percentile(coldQueries, 50)));
        Row("Share of latency spent embedding", "n/a", Number($"{embeddingShare * 100:F1}%"));
    }

    public static void LoadOnce(string dataRoot, bool hybrid)
    {
        var options = hybrid ? new HybridSearchOptions(new NoEmbedder(), Model) : null;

        var start = Stopwatch.GetTimestamp();
        KnowledgeBase.Load(dataRoot, options);
        var elapsed = Stopwatch.GetElapsedTime(start);

        // Memory is measured on a second load, because the first one also fills .NET's reusable buffers.
        var memoryBefore = MeasureMemory();
        var knowledgeBase = KnowledgeBase.Load(dataRoot, options);
        var memory = MeasureMemory() - memoryBefore;
        GC.KeepAlive(knowledgeBase);

        Console.WriteLine(Number($"{elapsed.TotalMilliseconds} {memory / 1024.0}"));
    }

    // Not GC.GetTotalMemory: for a known 483 KB it returned anything from 436 to 970 KB, depending on how often
    // the collector had run. Heap size minus fragmentation gave 485 KB every time.
    private static long MeasureMemory()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        var info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        return info.HeapSizeBytes - info.FragmentedBytes;
    }

    private static (double Milliseconds, double Kilobytes) MeasureLoad(string dataRoot, string command)
    {
        var times = new List<double>();
        var memory = new List<double>();
        for (var i = 0; i < LoadRuns; i++)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!, [command, "--DataPath", dataRoot])
            {
                RedirectStandardOutput = true
            };
            using var process = Process.Start(start)!;
            var values = process.StandardOutput.ReadToEnd().Split(' ');
            process.WaitForExit();
            times.Add(double.Parse(values[0], CultureInfo.InvariantCulture));
            memory.Add(double.Parse(values[1], CultureInfo.InvariantCulture));
        }

        return (Percentile(times, 50), Percentile(memory, 50));
    }

    private static List<double> MeasureQueries(
        KnowledgeBase knowledgeBase, List<GoldenQuestionsFile.Entry> questions, int rounds = QueryRounds)
    {
        Search(knowledgeBase, questions[0]); // compiles the code before timing starts
        var times = new List<double>();
        for (var round = 0; round < rounds; round++)
        {
            foreach (var question in questions)
            {
                var start = Stopwatch.GetTimestamp();
                Search(knowledgeBase, question);
                times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
        }

        return times;
    }

    private static void Search(KnowledgeBase knowledgeBase, GoldenQuestionsFile.Entry question)
    {
        if (question.Kind == "ticket")
        {
            knowledgeBase.FindSimilarTickets(question.Client, question.Question);
        }
        else
        {
            knowledgeBase.SearchRunbooks(question.Client, question.Question);
        }
    }

    /// <summary>What the server does in hybrid mode besides loading data: connect, check the model, embed one text.</summary>
    private static async Task<double> MeasureStartupCheckAsync()
    {
        var start = Stopwatch.GetTimestamp();
        using var service = await ConnectAsync();
        service.EmbedQuery("warm-up");
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private static Task<EmbeddingService> ConnectAsync() =>
        EmbeddingService.ConnectAsync("ollama", EmbeddingService.DefaultOllamaEndpoint, Model);

    // An embed request with keep_alive 0 makes Ollama drop the model from memory.
    private static async Task UnloadModelAsync(HttpClient http)
    {
        using var response = await http.PostAsJsonAsync(
            "/api/embed", new { model = Model.Name, input = "unload", keep_alive = 0 });
        response.EnsureSuccessStatusCode();
        while (await GetModelMegabytesAsync(http) > 0)
        {
            await Task.Delay(100);
        }
    }

    private static async Task<double> GetModelMegabytesAsync(HttpClient http)
    {
        var running = await http.GetFromJsonAsync<JsonElement>("/api/ps");
        return running.GetProperty("models").EnumerateArray()
            .Where(m => m.GetProperty("name").GetString() == Model.Name)
            .Sum(m => m.GetProperty("size").GetInt64()) / (1024.0 * 1024.0);
    }

    private static double Percentile(List<double> values, int percentile)
    {
        var sorted = values.Order().ToList();
        return sorted[(int)Math.Ceiling(percentile / 100.0 * sorted.Count) - 1];
    }

    private static string Ms(double value) => value < 1 ? Number($"{value:F3} ms") : Number($"{value:F1} ms");

    private static string Number(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

    private static void Row(string measure, string keyword, string hybrid) =>
        Console.WriteLine($"| {measure} | {keyword} | {hybrid} |");
}
