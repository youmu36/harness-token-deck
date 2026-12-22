using System.Text.Json;
namespace Deck.Sources;

public static class Locations
{
    public static string? Locate(string source,string home,Func<string,string?> environment)
    {
        try
        {
            string Base(string name,string fallback) => environment(name) is { Length:>0 } path ? path : Path.Combine(home,fallback);
            var path=source switch
            {
                "Claude Code"=>Path.Combine(Base("CLAUDE_CONFIG_DIR",".claude"),"projects"),
                "Codex"=>Path.Combine(Base("CODEX_HOME",".codex"),"sessions"),
                "DeepSeek Harness"=>Path.Combine(home,".dsh","sessions"),
                "WorkBuddy"=>Path.Combine(home,".workbuddy","projects"),
                "Zcode"=>Path.Combine(home,".zcode","cli","db","db.sqlite"),
                _=>throw new InvalidDataException()
            };
            if(!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//")) return null;
            path=Path.GetFullPath(path);
            if(source=="Zcode" ? !File.Exists(path) : !Directory.Exists(path)) return null;
            if(source=="Zcode" && new FileInfo(path).Length<100) return null;
            for(string? p=path;p!=null;p=Path.GetDirectoryName(p))
                if(File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)) return null;
            return path;
        }
        catch { return null; }
    }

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
            if(source.Name=="WorkBuddy" || source.Name is "Zcode" or "Claude Code" && provider==null)
                return new(null,0,true,Reason:"缺少可核对的会话配置");
            long changed=0;
            var files=new List<(string Path,long Length,long Ticks)>();
            KeyMatch Issue(string reason)=>new(null,changed,true,Reason:reason);
            bool Stable()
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
            string? key=null,api=null;
            if(source.Name=="Codex")
            {
                var entries=new Dictionary<(string,string),string>();
                string section="";
                var sections=new HashSet<string>();
                var keys=new HashSet<(string,string)>();
                bool relevant=false;
                foreach(var raw in Text("config.toml").Split('\n'))
                {
                    var line=raw.Trim();
                    if(line.Length==0 || line.StartsWith('#'))continue;
                    if(line.StartsWith('['))
                    {
                        section=line.Split('#')[0].Trim().Trim('[',']').Replace("\"","").Replace("'","");
                        relevant=section.StartsWith("model_providers.") || section.StartsWith("profiles.");
                        if(relevant && !sections.Add(section))return Issue("来源配置名重复");
                        continue;
                    }
                    if(section!="" && !relevant)continue;
                    var pair=line.Split('=',2);
                    if(pair.Length!=2) continue;
                    var field=pair[0].Trim().Trim('"','\'');
                    if(field is not ("profile" or "model_provider" or "openai_base_url" or "base_url" or "env_key" or
                        "experimental_bearer_token" or "api_key_helper" or "auth" or "auth_mode" or "forced_login_method"))continue;
                    if(!keys.Add((section,field)))return Issue("来源配置字段重复");
                    string v=pair[1].Trim();
                    if(v.Length<2 || v[0] is not ('"' or '\''))return Issue("来源使用不支持的授权配置");
                    int end=v.IndexOf(v[0],1);
                    if(end<=1 || v[1..end].Contains('\\') || v[(end+1)..].Trim() is {Length:>0} tail && !tail.StartsWith('#'))
                        return Issue("无法确认来源配置");
                    entries[(section,field)]=v[1..end];
                }
                string? Read(string scope,string k)=>entries.GetValueOrDefault((scope,k));
                var profile=Read("","profile");
                if(profile!=null && !sections.Contains("profiles."+profile))return Issue("找不到活动配置");
                var active=(profile==null?null:Read("profiles."+profile,"model_provider"))??Read("","model_provider")??"openai";
                if(ProviderId.Clean(active)!=active || active==ProviderId.Invalid)return Issue("活动配置不明确");
                var scope="model_providers."+(provider??active);
                if(provider!=null && provider!=active && !sections.Contains(scope))return Issue("找不到请求对应的配置");
                if(sections.Contains(scope+".auth") || Read(scope,"api_key_helper")!=null || Read(scope,"auth")!=null ||
                    Read("","forced_login_method")=="chatgpt" || Read("","auth_mode") is string mode && mode!="apikey")
                    return Issue("来源使用登录授权或密钥助手");
                api=Read(scope,"base_url")??(provider==null || provider==active?Read("","openai_base_url"):null);
                var variable=Read(scope,"env_key");
                if(variable!=null && Read(scope,"experimental_bearer_token")!=null)return Issue("配置中有多种调用密钥");
                if(variable!=null)
                {
                    Rules.Require(variable.Length<=128 && variable.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_'));
                    key=env(variable);
                }
                else if(Read(scope,"experimental_bearer_token") is string token)key=token;
                else if(provider==null || provider==active)
                {
                    var auth=Json("auth.json");
                    if(auth.Get("tokens").IsObject() || Value(auth,"auth_mode") is string login && login!="apikey")
                        return Issue("来源使用登录授权，无法核对调用密钥");
                    var local=Value(auth,"OPENAI_API_KEY");
                    var environment=env("OPENAI_API_KEY");
                    if(!string.IsNullOrWhiteSpace(local) && !string.IsNullOrWhiteSpace(environment) && local!=environment)
                        return Issue("本机配置与环境密钥冲突");
                    key=local??environment;
                }
            }
            else
            {
                var settings=source.Name=="Zcode"?Json("v2/provider_config.json"):default;
                var native=settings.Get("providerConfigRules").Get("providerRules");
                if(!settings.IsObject())settings=Json("settings.json");
                if(!settings.IsObject()) settings=Json("config.json");
                static bool External(JsonElement config)=>config.Get("apiKeyHelper").ValueKind!=JsonValueKind.Undefined ||
                    config.Get("api_key_helper").ValueKind!=JsonValueKind.Undefined || config.Get("oauth").IsObject() ||
                    Value(config,"authType") is "oauth" or "login";
                if(External(settings))return Issue("来源使用登录授权或密钥助手");
                if(provider==null && settings.Provider() is string active)
                {
                    if(active==ProviderId.Invalid)return Issue("活动配置不明确");
                    provider=active;
                }
                if(provider!=null)
                {
                    var list=native.ValueKind==JsonValueKind.Undefined?settings.Get("providers"):native;
                    JsonElement item=default;
                    if(list.IsObject())
                    {
                        var candidates=list.EnumerateObject().Where(x=>x.NameEquals(provider)).Take(2).ToArray();
                        if(candidates.Length>1)return Issue("来源配置存在冲突");
                        if(candidates.Length==1)item=candidates[0].Value;
                    }
                    if(list.ValueKind==JsonValueKind.Array)
                    {
                        var rows=list.EnumerateArray().Where(x=>(x.Provider()??Value(x,"id"))==provider).Take(2).ToArray();
                        if(rows.Length>1)return Issue("来源配置存在冲突");
                        item=rows.FirstOrDefault();
                    }
                    if(item.IsObject())
                    {
                        if(item.Provider() is string selected && selected!=provider)return Issue("命名配置与请求不一致");
                        settings=item;
                    }
                    else if(settings.Provider()!=provider)return Issue("找不到请求对应的配置");
                }
                if(External(settings))return Issue("来源使用登录授权或密钥助手");
                if(source.Name=="Zcode" && Value(settings,"authType") is {} authType &&
                    authType.ToLowerInvariant() is not ("apikey" or "api_key" or "api-key"))return Issue("非 API Key 授权");
                if(source.Name=="Claude Code" && (settings.Get("apiKeyHelper").ValueKind!=JsonValueKind.Undefined ||
                    File.Exists(Path.Combine(parent,".credentials.json")) || File.Exists(Path.Combine(parent,"settings.local.json"))))return Issue("会话授权不明确");
                var variable=Value(settings,"apiKeyEnv");
                if(variable!=null && (variable.Length is 0 or >128 || !variable.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_')))
                    return Issue("无效的凭据引用");
                var vars=settings.Get("env");
                string? Variable(string k)=>Value(vars,k)??(provider==null?env(k):null);
                var prefix=source.Name switch {"Claude Code"=>"ANTHROPIC","DeepSeek Harness"=>"DEEPSEEK","Zcode"=>"ZCODE",_=>"WORKBUDDY"};
                var token=Variable(prefix+"_AUTH_TOKEN");
                var keys=new[]{variable==null?null:env(variable),token,Variable(prefix+"_API_KEY"),Value(settings,"apiKey"),Value(settings,"api_key")}
                    .Where(v=>!string.IsNullOrWhiteSpace(v)).Distinct().ToArray();
                var addresses=new[]{Variable(prefix+"_BASE_URL"),Value(settings,"baseUrl"),Value(settings,"base_url")}
                    .Where(v=>!string.IsNullOrWhiteSpace(v)).Distinct().ToArray();
                if(keys.Length>1 || variable!=null && string.IsNullOrWhiteSpace(env(variable)))return Issue("来源配置存在冲突");
                key=keys.FirstOrDefault();api=addresses.FirstOrDefault();
            }
            if(api!=null && (!Uri.TryCreate(api,UriKind.Absolute,out var uri) || uri.UserInfo!="" || uri.Query!="" || uri.Fragment!=""))api=null;
            if(string.IsNullOrWhiteSpace(key))return new(null,changed,false,api,"找不到可用的调用密钥");
            if(key.Contains("...",StringComparison.Ordinal) || key.Contains('…') || key.Contains('*') || key.Contains('•'))return Issue("来源仅提供了密钥掩码");
            var matched=compare(key.Trim(),api);
            if(!Stable())return Issue("读取期间配置已改变");
            return new(matched,changed,matched==null,api,matched==null?"没有唯一匹配的分组密钥":null);
        }
        catch { return new(null,0,true,Reason:"无法读取配置或配置不唯一"); }
    }
}
