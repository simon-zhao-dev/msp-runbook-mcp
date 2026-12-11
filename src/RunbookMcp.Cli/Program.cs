using RunbookMcp.Cli;
using RunbookMcp.Core;

const string Usage = """
    Usage: dotnet run --project src/RunbookMcp.Cli -- <command> [--DataPath <folder>]

      embed [--force]  Updates the stored embeddings after the data or the golden questions change.
                       --force embeds everything again, even if nothing changed.
      bench            Measures startup time, memory and query latency for both search modes.
                       Use a Release build: dotnet run -c Release --project src/RunbookMcp.Cli -- bench

    Both commands need Ollama. Default data folder: the nearest data/ folder.
    """;

var command = args.FirstOrDefault();
var force = false;
string? dataPath = null;
var valid = command is "embed" or "bench" or BenchCommand.LoadOnceKeyword or BenchCommand.LoadOnceHybrid;
for (var i = 1; i < args.Length; i++)
{
    if (args[i] == "--force" && command == "embed")
    {
        force = true;
    }
    else if (args[i] == "--DataPath" && i + 1 < args.Length)
    {
        dataPath = args[++i];
    }
    else
    {
        valid = false;
    }
}

if (!valid)
{
    Console.Error.WriteLine(Usage);
    return 1;
}

try
{
    var dataRoot = DataFolder.Resolve(dataPath);
    switch (command)
    {
        case "embed":
            await EmbedCommand.RunAsync(dataRoot, force);
            break;
        case "bench":
            await BenchCommand.RunAsync(dataRoot);
            break;
        default:
            BenchCommand.LoadOnce(dataRoot, hybrid: command == BenchCommand.LoadOnceHybrid);
            break;
    }

    return 0;
}
catch (Exception ex) when (
    ex is SearchUnavailableException or EmbeddingCacheException or IOException or FormatException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
