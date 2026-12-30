using System.Net;
using System.Text.Json;

namespace Deck;

internal sealed class RateLimitException(TimeSpan? delay):HttpRequestException("HTTP 429",null,HttpStatusCode.TooManyRequests)
{
    public TimeSpan? Delay=>delay;
}

public sealed record BalanceWarning(string Provider,string Name,string Reason,bool NeedsLogin,long? LastSuccess,bool CanRetry=false);

public sealed partial class Ledger
{
    readonly Dictionary<string,Dictionary<string,long>> polls=[];
    internal void PollCount(Binding b,string key)
    {
        lock(gate)
        {
            if(!polls.TryGetValue(b.Id,out var counts))polls[b.Id]=counts=[];
            counts[key]=counts.GetValueOrDefault(key)+1;
        }
    }
    public Dictionary<string,long> PollStats(string provider,bool clear=false)
    {
        lock(gate)
        {
            if(Remote(provider) is not {} b)return [];
            if(clear)polls.Remove(b.Id);
            return new(polls.GetValueOrDefault(b.Id)??[]);
        }
    }
    internal void BeginPollTracking()=>Write(()=>
    {
        if(One("SELECT 1 FROM config WHERE k='poll-v2'")!=null)return;
        foreach(var b in Bindings().Where(b=>!b.NeedsLogin))
            Put("binding:"+b.Provider,b with {Failures=0,LoginFailures=0,LastFailure=null});
        Put("poll-v2",true);
    });
    const string ExpiredReason="站点拒绝了本机授权，请重新登录";
    static string SafeReason(Exception ex)=>ex switch
    {
        TimeoutException or OperationCanceledException=>"余额查询超时",
        HttpRequestException {StatusCode:HttpStatusCode.TooManyRequests}=>"站点限制请求频率（HTTP 429）",
        HttpRequestException {StatusCode:HttpStatusCode.Unauthorized}=>ExpiredReason,
        HttpRequestException {StatusCode:HttpStatusCode.Forbidden}=>RemoteClient.AccessDenied,
        InvalidDataException {Message:RemoteClient.VerificationRequired or RemoteClient.PublicDenied or RemoteClient.RenewalUnavailable} site=>site.Message,
        HttpRequestException {StatusCode:{} code}=>$"站点返回 HTTP {(int)code}",
        HttpRequestException {HttpRequestError:HttpRequestError.NameResolutionError}=>"无法解析站点地址",
        HttpRequestException {HttpRequestError:HttpRequestError.SecureConnectionError}=>"无法建立安全连接",
        HttpRequestException=>"网络连接失败",
        InvalidDataException {Message:RemoteClient.NewLoginRequired or RemoteClient.SubLoginRequired} expired=>expired.Message,
        InvalidDataException {Message:"账户身份已改变，请重新绑定" or "账户身份不符，请重新登录"}=>"账户身份已变化，请重新登录",
        InvalidDataException or JsonException or KeyNotFoundException or FormatException or InvalidOperationException=>
            "站点返回的账户、币种或余额格式未通过核对",
        System.Security.Cryptography.CryptographicException or FileNotFoundException=>"本机授权不可用，请重新登录",
        Microsoft.Data.Sqlite.SqliteException=>"本地账本写入失败，请检查可用磁盘空间",
        _=>"余额读取失败，请核对站点设置"
    };

    BalanceWarning WarningFor(Binding b)=>new(b.Provider,Find<Provider>("providers",b.Provider).Name,b.LastFailure!,b.NeedsLogin,b.Last?.At);

    public BalanceWarning[] BalanceWarnings()
    {
        lock(gate)
        {
            var failed=Bindings().Where(b=>(b.Failures>=2 || b.Paused || b.NeedsLogin) && b.LastFailure!=null).Select(b=>WarningFor(b) with {CanRetry=true});
            var expired=Rows("""
                SELECT p.data,json_extract(w.data,'$.last.at') FROM wallet_state s
                JOIN providers p ON p.id=s.provider JOIN wallet_period w ON w.id=s.activePeriod WHERE s.status='expired'
                """).Select(row=>(Provider:Unpack<Provider>(row[0]),Last:(long?)row[1])).Where(x=>x.Provider.State=="active")
                .Select(x=>new BalanceWarning(x.Provider.Id,x.Provider.Name,ExpiredReason,true,x.Last));
            return [..failed,..expired];
        }
    }

    internal BalanceWarning? RecordBalanceFailure(Binding b,Exception error,bool retry,bool scheduled=true)
    {
        if(RemoteClient.Unauthorized(error))return RevokeIfCurrent(b);
        BalanceWarning? warning=null;
        Write(()=>
        {
            if(Remote(b.Provider) is not {} current || current.Id!=b.Id || current.Last!=b.Last)return;
            var reason=SafeReason(error);
            var authorizationFailure=error is FileNotFoundException or System.Security.Cryptography.CryptographicException or
                InvalidDataException {Message:RemoteClient.NewLoginRequired or RemoteClient.SubLoginRequired or "账户身份已改变，请重新绑定" or "账户身份不符，请重新登录"};
            bool pause=error is HttpRequestException {StatusCode:HttpStatusCode.Forbidden} ||
                error is InvalidDataException {Message:RemoteClient.VerificationRequired};
            var next=current with {Failures=Math.Min(3,current.Failures+(scheduled?1:0)),LastFailure=reason,
                LoginFailures=pause?0:scheduled?(authorizationFailure?Math.Min(2,current.LoginFailures+1):0):current.LoginFailures,
                NeedsLogin=authorizationFailure,Paused=pause || current.Paused && !authorizationFailure,
                State=retry?reason+" · 60 秒后重试":reason,Stale=true};
            Put("binding:"+b.Provider,next);
            if(next.Failures==2 && current.Failures<2 || next.NeedsLogin && !current.NeedsLogin || pause && !current.Paused)
                warning=WarningFor(next) with {CanRetry=true};
        });
        return warning;
    }
}
