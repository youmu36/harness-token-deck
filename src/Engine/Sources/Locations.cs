namespace Deck.Sources;

public static class Locations
{
    public static string? Locate(string source,string home,Func<string,string?> environment)
    {
        try
        {
            var spec = SourceCatalog.For(source);
            var path = spec.DefaultPath(home, environment);
            if (path.StartsWith(@"\\") || path.AsSpan(3).Contains(':')) return null;
            if (spec.Database && (!File.Exists(path) || new FileInfo(path).Length < 100)) return null;
            var missing = !spec.Database && !Directory.Exists(path);
            var existing = missing ? Path.GetDirectoryName(path) : path;
            if (existing == null || missing && (source != "Codex" || Path.Exists(path))) return null;
            CheckLocal(existing);
            if (missing && !IsCodexHome(existing)) return null;
            return path;
        }
        catch { return null; }
    }

    internal static void CheckLocal(string path)
    {
        for (string? p = path; p != null; p = Path.GetDirectoryName(p))
            if (File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("不支持链接目录");
    }

    static bool IsCodexHome(string path) =>
        Path.GetFileName(path).Equals(".codex", StringComparison.OrdinalIgnoreCase)
        || File.Exists(Path.Combine(path, "config.toml")) || File.Exists(Path.Combine(path, "auth.json"))
        || Directory.Exists(Path.Combine(path, "archived_sessions"));

    // Never scan an entire Codex profile, which also contains unrelated JSONL files.
    internal static string ReviewRoot(string source, string path)
    {
        if (source == "Codex" && Directory.Exists(path) && IsCodexHome(path)
            && !Path.GetFileName(path).Equals("sessions", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(path, "sessions");
        return path;
    }

    // Explicit setup may precede Codex's first launch. Only the conventional two
    // missing path components are allowed. Auto-discovery still needs a real home.
    internal static string? WaitingParent(string source,string root)
    {
        if(source!="Codex" || !Path.GetFileName(root).Equals("sessions",StringComparison.OrdinalIgnoreCase)
            || Path.Exists(root) || Path.GetDirectoryName(root) is not string profile)return null;
        if(Directory.Exists(profile))return profile;
        if(Path.Exists(profile) || !Path.GetFileName(profile).Equals(".codex",StringComparison.OrdinalIgnoreCase))return null;
        var parent=Path.GetDirectoryName(profile);
        return Directory.Exists(parent)?parent:null;
    }

    internal static bool Waiting(string source,string root)=>WaitingParent(source,root)!=null;

    static string ConfigRoot(Source s)
    {
        if(s.Name!="Zcode")return Directory.GetParent(s.Root)!.FullName;
        var root=Directory.Exists(s.Root)?s.Root:Path.GetDirectoryName(s.Root)!;
        var parent=Directory.GetParent(root)!;
        Rules.Require(Path.GetFileName(root).Equals("db",StringComparison.OrdinalIgnoreCase) && parent.Name.Equals("cli",StringComparison.OrdinalIgnoreCase));
        return parent.Parent!.FullName;
    }
    public static string Stamp(Source source)
    {
        try
        {
            var root=ConfigRoot(source);
            string Mark(string name)
            {
                var file=new FileInfo(Path.Combine(root,name));
                return file.Exists?$"{file.Length}/{file.LastWriteTimeUtc.Ticks}/{file.CreationTimeUtc.Ticks}":"-";
            }
            return source.Name=="Codex"?Mark("config.toml")+":"+Mark("auth.json"):
                Mark("settings.json")+":"+Mark("config.json")+(source.Name=="Zcode"?":"+Mark("v2/provider_config.json"):"");
        }
        catch{return "不可读取";}
    }

    // Read only the requested provider's settings next to the reviewed source. Never execute key helpers.
    public static KeyMatch Identify(Source source,Func<string,string?> env,Func<string,string?,string?> compare,string? provider=null)
    {
        try
        {
            var parent=ConfigRoot(source);
            if(!SourceCatalog.For(source.Name).Automatic || source.Name is "Zcode" or "Claude Code" && provider==null)
                return new(null,0,true,Reason:"缺少可核对的会话配置");
            var config = new ConfigurationSnapshot(parent, env);
            var issue = source.Name == "Codex" ? config.ReadCodex(provider) : config.ReadJson(source,provider);
            return issue == null ? config.Match(compare) : new(null,config.Changed,true,Reason:issue);
        }
        catch(IOException) { return new(null,0,true,Reason:"配置文件暂时不可读，下次扫描重试",Retryable:true); }
        catch(UnauthorizedAccessException) { return new(null,0,true,Reason:"没有权限读取来源配置"); }
        catch { return new(null,0,true,Reason:"来源配置无效或不唯一"); }
    }
}
