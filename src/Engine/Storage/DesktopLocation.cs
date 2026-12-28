using System.Buffers.Binary;
using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    const string LegacyHelp="这是旧版试用账本，原文件已保留。请用原版本查阅，或移除 --data 参数后从新版独立目录开始。";

    // Check before opening the writer lock, WebView profile or any credentials.
    public static void CheckDesktopLocation(string folder,string trial,string? oneDrive=null,string? otherEdition=null)
    {
        void CheckFolder(string path)
        {
            Require(Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") && !path.StartsWith("//"),
                "账本需要本机绝对路径");
            path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            Require(path.Length>3 && !path.AsSpan(3).Contains(':'),"请选择独立的数据文件夹");
            Require(!Under(path,trial),LegacyHelp);
            Require(otherEdition==null || !Under(path,otherEdition),"本地试用版与安装版需使用不同的账本目录");
            Require(string.IsNullOrWhiteSpace(oneDrive) || !Under(path,oneDrive),
                "请将账本放在 OneDrive 目录之外。请通过「跨设备汇总」同步钱包、用量和计价设置。");
            // The final component or its parents may not exist yet on first use.
            for(var dir=new DirectoryInfo(path);dir!=null;dir=dir.Parent)
                Require(!dir.Exists || !dir.Attributes.HasFlag(FileAttributes.ReparsePoint),"账本目录不能是链接");
        }
        CheckFolder(folder);
        var pointer=Path.Combine(folder,"database.path");
        if(File.Exists(pointer))
        {
            Require(new FileInfo(pointer).Length is >0 and <=32768,"数据库指向文件无效");
            folder=File.ReadAllText(LocalPath(pointer));
            CheckFolder(folder);
        }
        var database=Path.Combine(folder,"deck.sqlite");
        if(!File.Exists(database))return;
        using var input=new FileStream(LocalPath(database),FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        Span<byte> header=stackalloc byte[64];
        if(input.Length==0)return;
        Require(input.Length>=header.Length,"账本文件不完整，请保留原件后检查备份");
        input.ReadExactly(header);
        Require(header[..16].SequenceEqual("SQLite format 3\0"u8),"无法识别此账本");
        var version=BinaryPrimitives.ReadInt32BigEndian(header[60..]);
        // Newly created WAL databases may not have checkpointed their first page.
        // The live value is checked again by the desktop constructor, before any migration.
        Require(version==0 || version>=110,LegacyHelp);
    }
}
