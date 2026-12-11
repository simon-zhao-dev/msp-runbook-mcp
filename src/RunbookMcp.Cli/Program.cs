using RunbookMcp.Cli;
using RunbookMcp.Core;

const string Usage = """
    Usage: dotnet run --project src/RunbookMcp.Cli -- embed [--force] [--DataPath <folder>]

      embed      Updates the stored embeddings after the data or the golden questions change. Needs Ollama.
      --force    Embeds everything again, even if nothing changed.
      --DataPath The data folder. Default: the nearest data/ folder.
    """;

if (args is not ["embed", .. var options])
{
    Console.Error.WriteLine(Usage);
    return 1;
}

var force = false;
string? dataPath = null;
for (var i = 0; i < options.Length; i++)
{
    if (options[i] == "--force")
    {
        force = true;
    }
    else if (options[i] == "--DataPath" && i + 1 < options.Length)
    {
        dataPath = options[++i];
    }
    else
    {
        Console.Error.WriteLine(Usage);
        return 1;
    }
}

try
{
    await EmbedCommand.RunAsync(DataFolder.Resolve(dataPath), force);
    return 0;
}
catch (Exception ex) when (ex is SearchUnavailableException or IOException or FormatException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
