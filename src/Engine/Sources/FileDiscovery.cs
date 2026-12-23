using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace Deck.Sources;

internal static class FileDiscovery
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Info info);
    [StructLayout(LayoutKind.Sequential)]
    struct Info { public uint Attributes, CreatedLo, CreatedHi, AccessLo, AccessHi, WriteLo, WriteHi, Volume, SizeHi, SizeLo, Links, IndexHi, IndexLo; }
    internal static string Identity(FileStream stream)
    {
        if (!GetFileInformationByHandle(stream.SafeFileHandle, out var i)) throw new IOException();
        return $"{i.Volume}:{i.IndexHi}:{i.IndexLo}:{i.CreatedHi}:{i.CreatedLo}";
    }
    internal static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    internal static List<string> Roots(string source,string root)
    {
        var missing=Locations.Waiting(source,root);
        Locations.CheckLocal(missing ? Path.GetDirectoryName(root)! : root);
        List<string> dirs=missing ? [] : [root];
        if(source=="Codex" && new DirectoryInfo(root).Name.Equals("sessions",StringComparison.OrdinalIgnoreCase) && Directory.GetParent(root) is {} parent)
        {
            var archive=Path.Combine(parent.FullName,"archived_sessions");
            if(Directory.Exists(archive) && !File.GetAttributes(archive).HasFlag(FileAttributes.ReparsePoint))dirs.Add(archive);
        }
        return dirs;
    }
    internal static bool Accepts(string source,string path)=>SourceCatalog.For(source).Accepts(path);

    internal static Boundary Freeze(string path)
    {
        using var f=Open(path);
        return new(path,Identity(f),f.Length,File.GetLastWriteTimeUtc(path).Ticks);
    }
    public static List<Boundary> Discover(string source, string root, CancellationToken cancel)
    {
        var files=Enumerate(source,root,cancel).ToList();
        files.Sort((a,b)=>b.Modified.CompareTo(a.Modified));
        return files;
    }
    internal static IEnumerable<Boundary> Enumerate(string source,string root,CancellationToken cancel)
    {
        var dirs=Roots(source,root);
        if(source=="Zcode")
        {
            yield return Zcode.Freeze(Directory.Exists(root)?Path.Combine(root,"db.sqlite"):root);
            yield break;
        }
        var opt=new EnumerationOptions { AttributesToSkip=FileAttributes.ReparsePoint, RecurseSubdirectories=true, IgnoreInaccessible=false, MaxRecursionDepth=32 };
        foreach(var dir in dirs)
        foreach(var path in Directory.EnumerateFiles(dir,"*.jsonl*",opt))
        {
            cancel.ThrowIfCancellationRequested();
            if(Accepts(source,path))yield return Freeze(path);
        }
    }
}
