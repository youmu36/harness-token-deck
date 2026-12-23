namespace Deck.Sources;

internal sealed record SourceSpec(string Name, string DefaultHome, string RelativePath,
    string? HomeVariable = null, bool Automatic = true, bool Compressed = false, bool Database = false)
{
    internal string DefaultPath(string home, Func<string,string?> environment)
    {
        var configured = HomeVariable == null ? null : environment(HomeVariable);
        var path = Path.Combine(string.IsNullOrEmpty(configured)
            ? Path.Combine(home, DefaultHome) : configured, RelativePath);
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException();
        return Path.GetFullPath(path);
    }

    internal bool Accepts(string path) => !Database && (path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)
        || Compressed && path.EndsWith(".jsonl.zstd", StringComparison.OrdinalIgnoreCase));
}

internal static class SourceCatalog
{
    internal static readonly SourceSpec[] All = [
        new("Claude Code", ".claude", "projects", "CLAUDE_CONFIG_DIR"),
        new("Codex", ".codex", "sessions", "CODEX_HOME"),
        new("WorkBuddy", ".workbuddy", "projects", Automatic:false),
        new("DeepSeek Harness", ".dsh", "sessions", Compressed:true),
        new("Zcode", ".zcode", "cli/db/db.sqlite", Database:true)
    ];
    static readonly Dictionary<string,SourceSpec> ByName = All.ToDictionary(s => s.Name);
    internal static SourceSpec For(string name) => ByName[name];
}
