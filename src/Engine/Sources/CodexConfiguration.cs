using System.Text.Json;
namespace Deck.Sources;

internal sealed partial class ConfigurationSnapshot
{
    internal string? ReadCodex(Source source,string? provider)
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
        return null;
    }
}
