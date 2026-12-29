using System.Globalization;
using System.Net;
using System.Text.Json;
using static Deck.RemoteJson;
using static Deck.Rules;

namespace Deck;

public sealed partial class RemoteClient
{
    internal const string VerificationRequired="站点要求网页验证，请在原站点手动完成验证后重试";
    internal const string AccessDenied="站点拒绝此请求（HTTP 403），请检查访问权限或网页验证";
    internal const string PublicDenied="站点公共接口暂不可用，已保留账户授权";
    internal const string RenewalUnavailable="站点暂未完成授权续期，已保留原授权";
    readonly SemaphoreSlim renewal=new(1,1);

    static void CheckVerification(HttpResponseMessage response)
    {
        if(response.Headers.TryGetValues("cf-mitigated",out var kind) &&
            kind.Any(v=>v.Equals("challenge",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(VerificationRequired);
        if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden &&
            response.Content.Headers.ContentType?.MediaType?.Equals("text/html",StringComparison.OrdinalIgnoreCase)==true)
            throw new InvalidDataException(VerificationRequired);
    }

    static long GrantExpiry(JsonElement data)
    {
        static long Seconds(JsonElement data,string key)
        {
            if(!data.TryGetProperty(key,out var value) || value.ValueKind is not (JsonValueKind.Number or JsonValueKind.String) ||
                !long.TryParse(value.ToString(),NumberStyles.None,CultureInfo.InvariantCulture,out var n))return 0;
            return n;
        }
        var absolute=Seconds(data,"access_expires_at");
        if(absolute==0)absolute=Seconds(data,"expires_at");
        if(absolute>0)return absolute>=1_000_000_000_000?absolute/1000:absolute;
        var lifetime=Seconds(data,"expires_in");
        return lifetime is >0 and <=31536000?DateTimeOffset.UtcNow.ToUnixTimeSeconds()+lifetime:0;
    }

    // Missing expiry is common. In that case wait for an explicit rejection.
    static bool ValidExpiry(long until)=>until==0 || until>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    static bool ExpiredResponse(JsonElement result)
    {
        if(result.ValueKind!=JsonValueKind.Object)return false;
        if(result.TryGetProperty("code",out var code) && code.ToString() is "401" or "TOKEN_EXPIRED" or "UNAUTHORIZED" ||
            Text(result,"error") is "invalid_grant" or "invalid_token")
            return true;
        if(!result.TryGetProperty("success",out var ok) || ok.ValueKind!=JsonValueKind.False)return false;
        var message=Text(result,"message")??"";
        return message.Contains("未登录",StringComparison.Ordinal) || message.Contains("登录已过期",StringComparison.Ordinal) ||
            message.Contains("登录已失效",StringComparison.Ordinal) || message.Contains("令牌已过期",StringComparison.Ordinal) ||
            message.Contains("access token 无效",StringComparison.OrdinalIgnoreCase) ||
            message.Contains("token expired",StringComparison.OrdinalIgnoreCase) ||
            message.Contains("token has expired",StringComparison.OrdinalIgnoreCase) ||
            message.Contains("not logged in",StringComparison.OrdinalIgnoreCase);
    }

    // Only retry idempotent authenticated reads. A single call can use the
    // provider's refresh endpoint once, either before the read or after a 401.
    async Task<JsonElement> ReadWebAccount(Binding account,string file,string raw,Uri uri,CancellationToken cancel,int limit)
    {
        var isNew=account.Kind=="New API";
        var expired=isNew?NewLoginRequired:SubLoginRequired;
        var renewed=false;
        while(true)
        {
            cancel.ThrowIfCancellationRequested();
            var api=isNew?Decode(account,raw):null;
            var sub=isNew?null:DecodeSub(account,raw);
            var until=api?.Expires??sub!.Expires;
            var canRenew=!renewed && saveGrant!=null && !string.IsNullOrEmpty(api?.Refresh??sub?.Refresh);
            if(!canRenew || until<=0 || until>DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30)
            {
                using var request=new HttpRequestMessage(HttpMethod.Get,uri);
                if(api!=null)AuthorizeNew(request,api);
                else SetBearer(request,sub!.Access);
                try
                {
                    var result=await SendJson(request,cancel,limit);
                    if(!ExpiredResponse(result))return result;
                }
                catch(HttpRequestException ex) when(Unauthorized(ex)) { }
                Require(canRenew,expired);
            }
            await renewal.WaitAsync(cancel);
            try
            {
                // A parallel read might already have renewed the same authorization.
                // Re-read the protected store under the lock before rotating anything.
                var current=credential(file);
                if(current==raw)
                {
                    var next=isNew?await RenewNew(account,raw,cancel):await RenewSub(account,raw,cancel);
                    cancel.ThrowIfCancellationRequested();
                    saveGrant!(account,next);
                    raw=next;
                }
                else raw=current;
                renewed=true;
            }
            catch(HttpRequestException ex) when(Unauthorized(ex))
            {
                throw new InvalidDataException(expired);
            }
            finally{renewal.Release();}
        }
    }
}
