using System.Text.Json;
namespace Deck.Sources;

internal sealed partial class ConfigurationSnapshot
{
    internal string? ReadJson(Source source,string? provider)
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
        return null;
    }
}
