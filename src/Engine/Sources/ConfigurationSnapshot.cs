using System.Text.Json;
namespace Deck.Sources;

internal sealed partial class ConfigurationSnapshot(string parent, Func<string,string?> env)
{
    long changed;
    string? key,api;
    internal long Changed => changed;
    readonly List<(string Path,long Length,long Ticks)> files=[];
    string Issue(string reason) => reason;
    internal bool Stable()
    {
        foreach(var (path,size,ticks) in files)
        {
            var f=new FileInfo(path);
            if(size<0?!f.Exists:f.Exists && f.Length==size && f.LastWriteTimeUtc.Ticks==ticks)continue;
            return false;
        }
        return true;
    }
    string Text(string name)
    {
        var file=new FileInfo(Path.Combine(parent,name));
        if(!file.Exists){files.Add((file.FullName,-1,0));return "";}
        files.Add((file.FullName,file.Length,file.LastWriteTimeUtc.Ticks));
        Rules.Require(!file.Directory!.Attributes.HasFlag(FileAttributes.ReparsePoint) && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) && file.Length<=1024*1024);
        changed=Math.Max(changed,new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds());
        return File.ReadAllText(file.FullName);
    }
    JsonElement Json(string name)
    {
        string text=Text(name);
        if(text=="") return default;
        using var doc=JsonDocument.Parse(text,new JsonDocumentOptions{AllowDuplicateProperties=false});
        return doc.RootElement.Clone();
    }
    static string? Value(JsonElement j,string k) => j.Get(k).ValueKind==JsonValueKind.String?j.Get(k).GetString():null;

    internal KeyMatch Match(Func<string,string?,string?> compare)
    {
        KeyMatch Issue(string reason)=>new(null,changed,true,Reason:reason);
        if(api!=null && (!Uri.TryCreate(api,UriKind.Absolute,out var uri) || uri.UserInfo!="" || uri.Query!="" || uri.Fragment!=""))api=null;
        if(string.IsNullOrWhiteSpace(key))return new(null,changed,false,api,"找不到可用的调用密钥");
        if(key.Contains("...",StringComparison.Ordinal) || key.Contains('…') || key.Contains('*') || key.Contains('•'))return Issue("来源仅提供了密钥掩码");
        var matched=compare(key.Trim(),api);
        if(!Stable())return Issue("读取期间配置已改变");
        return new(matched,changed,matched==null,api,matched==null?"没有唯一匹配的分组密钥":null);
    }
}
