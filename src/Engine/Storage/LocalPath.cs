using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    static string LocalPath(string path)
    {
        Require(Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") && !path.StartsWith("//"), "请选择本机绝对路径");
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        Require(path.Length > 3 && !path.AsSpan(3).Contains(':'));
        for (var parent = Directory.GetParent(path); parent != null; parent = parent.Parent)
            Require(parent.Exists && !parent.Attributes.HasFlag(FileAttributes.ReparsePoint), "目录不存在或包含链接");
        if (Path.Exists(path)) Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "不支持链接");
        return path;
    }
}
