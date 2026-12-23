using static Deck.RemoteJson;
using System.Text.Json;
using System.Net.Http.Headers;
using System.Globalization;
using static Deck.Rules;

namespace Deck;

public sealed partial class RemoteClient(HttpClient http,Func<string,string> credential,Func<Binding,string>? resolveFile=null,Action<Binding,string>? saveGrant=null)
{
    async Task<JsonElement> Read(Binding account,string path,bool authenticate,CancellationToken cancel,int limit=1024*1024)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,new Uri(new Uri(account.Address),path));
        if(authenticate)
        {
            var file=resolveFile!=null?resolveFile(account):account.KeyGroup==null?account.Id:throw new InvalidDataException("未确认分组授权");
            var raw=credential(file);
            if(raw.StartsWith(NewEnvelope,StringComparison.Ordinal))
            {
                try
                {
                    var grant=await CurrentNewGrant(account,file,raw,cancel);
                    AuthorizeNew(request,grant);
                    var result=await SendJson(request,cancel,limit);
                    if(path=="/api/user/self" && result.TryGetProperty("success",out var ok) && ok.ValueKind==JsonValueKind.False)
                        throw new InvalidDataException(NewLoginRequired);
                    return result;
                }
                catch(HttpRequestException ex) when(Unauthorized(ex))
                {
                    // Keep the binding available for an explicit, same-origin re-login.
                    throw new InvalidDataException(NewLoginRequired);
                }
            }
            var token=await Access(account,file,raw,cancel);
            if(token.StartsWith("Bearer ",StringComparison.OrdinalIgnoreCase)) token=token[7..].Trim();
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
            if(account.Kind=="New API" && account.User!=null) request.Headers.Add("New-Api-User",account.User);
        }
        return await SendJson(request,cancel,limit);
    }

    async Task<JsonElement> SendJson(HttpRequestMessage request,CancellationToken cancel,int limit)
    {
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(limit,cancel);
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancel));
        return doc.RootElement.Clone();
    }
    public static string Failure(Exception error)=>error switch
    {
        HttpRequestException {StatusCode:System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized}=>"请检查访问令牌及用户 ID",
        HttpRequestException {StatusCode:var code} when code!=null=>$"站点返回 HTTP {(int)code}",
        HttpRequestException=>"站点连接失败",
        OperationCanceledException=>"查询超时",
        InvalidDataException ex=>ex.Message,
        _=>"无法读取站点数据，请检查绑定或站点格式"
    };
    static CancellationTokenSource TimeoutFor(CancellationToken cancel)
    {
        var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        return timeout;
    }
    public static bool Unauthorized(Exception ex)=>ex is HttpRequestException {StatusCode:System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized};
    public static string MaskKey(string? raw)
    {
        var value=raw?.StartsWith("sk-",StringComparison.Ordinal)==true?raw[3..]:raw;
        return value is {Length:>=10}?value[..4]+"…"+value[^4..]:"••••";
    }
    public static long? MatchToken(IEnumerable<SiteToken> tokens,string alias,string? mask)
    {
        var candidates=tokens.Where(t=>t.Alias==alias).ToArray();
        if(mask?.Contains('…')==true)
        {
            var matches=tokens.Where(t=>t.Mask==mask).ToArray();
            if(matches.Length==1 && (candidates.Length==0 || candidates.Contains(matches[0])))return matches[0].Id;
            if(matches.Length!=0 || candidates.Any(t=>t.Mask.Contains('…')))return null;
        }
        return candidates.Length==1?candidates[0].Id:null;
    }
}
