using static Deck.Rules;
namespace Deck;

// These are provider aliases, never arbitrary log fields, URLs or access tokens.
public static class ProviderId
{
    public const string Invalid="!";
    public static string? Clean(string? value)
    {
        if(value==null)return null;
        var tag=value.Trim();
        return tag.Length is >0 and <=96 && !tag.StartsWith("sk-",StringComparison.OrdinalIgnoreCase)
            && tag.All(c=>char.IsLetterOrDigit(c)||c is '-' or '_' or '.' or ' ')?tag:Invalid;
    }
}

public record CredentialReference(string Tag,long Number);
public record ProviderRoute(string Tag,string? GroupId,long Since,string? Matched=null,string? Notice=null,
    long Modified=0,long? Until=null,string? EvidenceGroup=null,ConfigPeriod? Previous=null,bool Pending=false,long? Reference=null,bool Retryable=false);
public record ConfigPeriod(string Group,long Modified,long Since,long Until);
public sealed partial class Ledger
{
    public static bool SameApi(string a,string b)
    {
        static string Normalize(Uri uri)
        {
            var path=uri.AbsolutePath.TrimEnd('/');
            return path.EndsWith("/v1",StringComparison.Ordinal)?path[..^3]:path;
        }
        return Uri.TryCreate(a,UriKind.Absolute,out var first) && Uri.TryCreate(b,UriKind.Absolute,out var second) &&
            first.Scheme==second.Scheme && first.IdnHost==second.IdnHost && first.Port==second.Port &&
            Normalize(first)==Normalize(second);
    }
    public Func<Source,string,KeyMatch>? IdentifyProvider {get;set;}
    record ModeChange(long At,bool Auto);
    ModeChange[] Modes(Source s)=>One("SELECT v FROM config WHERE k=$0","group-modes:"+s.Name) is string data
        ?Unpack<ModeChange[]>(data):[new(s.Since,s.AutoGroup)];
    void ModeChanged(Source s,bool auto)=>Put("group-modes:"+s.Name,Modes(s).Append(new ModeChange(Now,auto)).ToArray());
    static string RouteKey(string source)=>"provider-routes:"+source;
    public ProviderRoute[] Routes(string source)
    {
        lock(gate)
        {
            Get(source);
            return One("SELECT v FROM config WHERE k=$0",RouteKey(source)) is string data?Unpack<ProviderRoute[]>(data):[];
        }
    }
    public void BindRoute(string source,string tag,string? group,string? expected)
    {
        Write(()=>
        {
            var s=Get(source);
            Require(s.Reviewed && s.AutoGroup && !s.Paused,"请先启用来源和自动选组");
            Require(ProviderId.Clean(tag)==tag && tag!=ProviderId.Invalid,"请填写来源中的供应商标识，请勿填写密钥或网址");
            if(group!=null)Require(Candidate(group),"价格组尚未核实远程密钥");
            var routes=Routes(source).ToDictionary(r=>r.Tag);
            Require(routes.GetValueOrDefault(tag)?.GroupId==expected,"绑定已变化，请重新选择");
            Require(routes.ContainsKey(tag)||routes.Count<256,"此来源的供应商标识已达上限");
            matchRevision++;
            matchers?.GetValueOrDefault(source)?.Cache.Remove(tag);
            routes[tag]=new(tag,group,Now);
            Put(RouteKey(source),routes.Values.ToArray());
            Put(source,s with {Revision=s.Revision+1});
        });
    }
    // Intervals are forward-only. Neither a display mask nor an old alias binding can create a match.
    ProviderRoute Evidence(Source source,string tag,KeyMatch match,ProviderRoute? old,long floor,long now)
    {
        var group=match.GroupId;
        string? reason=match.Reason;
        if(match.Conflict)reason??="来源配置不唯一";
        else if(source.Name=="Zcode" && tag=="")reason="请求未提供配置名";
        else if(tag==ProviderId.Invalid)reason="请求中的配置名冲突或不可用";
        else if(match.Modified>now)reason="配置修改时间晚于本次检查";
        else if(old?.GroupId!=null && group!=null && group!=old.GroupId)reason="旧绑定与当前密钥冲突";
        else if(group!=null)
        {
            if(One("SELECT data FROM price_groups WHERE id=$0",group) is not string json ||
                Unpack<PriceGroup>(json) is not {State:"active"} g || Find<Provider>("providers",g.Provider).State!="active")
                reason="价格组已停用";
            else if(!Candidate(group))reason="价格组尚未核实远程密钥";
        }
        else reason??="未找到匹配的分组密钥";
        if(reason!=null)group=null;
        var since=Math.Max(source.Since,Math.Max(match.Modified<=now?match.Modified:now,old?.Since??floor));
        if(old?.EvidenceGroup==null && old?.Until==null)since=Math.Max(since,floor);
        if(old!=null && !old.Pending && (old.EvidenceGroup!=null || old.Until!=null) && (old.EvidenceGroup!=group || old.Modified!=match.Modified) &&
            (match.Modified<=floor || old.Modified>=match.Modified))since=now;
        // A fresh match to the same version after an IO failure establishes the next observed
        // interval. Never price the unreadable interval or bridge a switch, late entry or pause.
        if(old is {Retryable:true,Previous:{} confirmed} && group==confirmed.Group &&
            match.Modified==confirmed.Modified && match.Modified<=floor && old.Since<=floor)since=floor;
        if(floor>now || now-floor>90000)since=now;
        // Close only the last observed interval. No keys, URLs, or unbounded sequence of observations.
        var prior=old?.Previous;
        if(old?.EvidenceGroup is string previous && (previous!=group || old.Since!=since))
        {
            var end=match.Modified>floor && match.Modified<=now?match.Modified:floor;
            prior=new(previous,old.Modified,old.Since,Math.Max(old.Since,end));
        }
        var until=reason==null?(long?)null:old?.Until??now;
        return new(tag,old?.GroupId,since,group,reason,match.Modified,until,group,prior,
            Retryable:match.Retryable && (old?.EvidenceGroup!=null || old?.Retryable==true));
    }
    string? RouteVersion(Source source,Usage usage,Dictionary<string,ProviderRoute> routes,Dictionary<string,KeyMatch> matches,
        long floor,long observed,long modeAt,Dictionary<string,Edition> editions,Dictionary<string,ProviderRoute> resolved)
    {
        var tag=usage.ProviderTag??"";
        if(!matches.TryGetValue(tag,out var match))match=new(null,0,Reason:"未取得唯一配置");
        var prior=routes.GetValueOrDefault(tag);
        if(prior==null && routes.Count>=257)return null;
        if(!resolved.TryGetValue(tag,out var route))
            resolved[tag]=route=Evidence(source,tag,match,prior,floor,observed);
        var reason=route.Notice;
        if(usage.Credential is {} credential)
        {
            if(route.EvidenceGroup!=null)
            {
                var verified=Links().SingleOrDefault(x=>x.GroupId==route.EvidenceGroup && Eligible(x));
                if(verified?.TokenId!=credential.Number)reason="请求密钥编号与关联不符";
                else route=route with {Reference=credential.Number};
            }
            else if(!match.Conflict && ConfirmedReference(source,credential,usage) is {} confirmed)
            {
                route=route with {Since=confirmed.Since,EvidenceGroup=confirmed.Group,Reference=credential.Number,Until=null,Notice=null};
                reason=null;
            }
        }
        var since=Math.Max(route.Since,modeAt);
        if(usage.Started==null && since>floor && usage.At>=since)reason??="配置刚刚变更，缺少请求起点";
        if(usage.At<since || usage.Started<since)reason??="请求早于配置生效或跨越变更";
        else if(usage.At>observed || usage.Started>usage.At)reason??="请求时间超出配置观察范围";
        else if(usage.At<floor || usage.RoutingUncertain)reason??="迟到或归属不明确，需手动重算";
        if(reason==null && usage.Credential==null && route.Previous is {} previous && previous.Group!=route.EvidenceGroup &&
            usage.At-since<480000 && One("""
                SELECT 1 FROM branches b JOIN facts f ON f.branch=b.id JOIN price_history h ON h.version=f.version
                WHERE b.source=$0 AND b.raw=$1 AND f.at<$2 AND f.at>$3 AND h.group_id=$4 LIMIT 1
                """,source.Name,usage.Session,since,usage.At-480000,previous.Group)!=null)
            reason="同一会话跨越换钥，无法确认实际使用的密钥";
        Edition? selected=null;
        if(reason==null && route.EvidenceGroup is string group)
        {
            if(!editions.TryGetValue(group,out var latest))
            {
                if(LatestId(group) is string id)editions[group]=latest=Version(id);
            }
            if(latest!=null && latest.At<=usage.At)selected=latest;
            else
            {
                foreach(var row in StreamRows("""
                    SELECT v.data FROM price_history h JOIN versions v ON v.id=h.version
                    WHERE h.group_id=$0 ORDER BY h.seq DESC
                    """,default,group))
                {
                    var edition=Unpack<Edition>(row[0]);
                    if(edition.At<=usage.At){selected=edition;break;}
                }
            }
            if(selected==null)reason="当时无报价版本";
            else if(usage.Started<selected.At){reason="请求跨越调价";selected=null;}
        }
        routes[tag]=route with {Matched=selected?.GroupId,Notice=reason,Reference=reason==null?route.Reference:null};
        return selected?.Id;
    }
}
