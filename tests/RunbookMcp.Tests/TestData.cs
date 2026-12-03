using RunbookMcp.Core;

namespace RunbookMcp.Tests;

/// <summary>Loads the repo's demo data once for all tests.</summary>
public static class TestData
{
    private static readonly Lazy<KnowledgeBase> Instance =
        new(() => KnowledgeBase.Load(DataFolder.Resolve(null)));

    public static KnowledgeBase KnowledgeBase => Instance.Value;
}
