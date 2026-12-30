using static Deck.RemoteJson;
using System.Text.Json;
using System.Net.Http.Headers;
using System.Globalization;
using static Deck.Rules;

namespace Deck;

public sealed partial class RemoteClient
{
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,(decimal Scale,long Until)> units=[];
    async Task<decimal> UnitScale(Binding account,CancellationToken ct)
    {
        if(units.TryGetValue(account.Address,out var cached) && cached.Until>Environment.TickCount64)return cached.Scale;
        var status=await Read(account,"/api/status",false,ct);
        Require(status.GetProperty("success").GetBoolean());
        var scale=status.GetProperty("data").GetProperty("quota_per_unit").GetDecimal();
        Require(scale>0);
        units[account.Address]=(scale,Environment.TickCount64+120000);
        return scale;
    }

    public Task<Reading> QueryCandidate(Binding account,string authorization,CancellationToken cancel)
    {
        Require(!string.IsNullOrWhiteSpace(authorization),"请提供账户授权");
        var isolated=new RemoteClient(http,_=>authorization,_=>account.Id);
        return isolated.Query(account,cancel);
    }

    public async Task<Reading> Query(Binding account,CancellationToken cancel)
    {
        using var timeout=TimeoutFor(cancel);
        var ct=timeout.Token;
        if(account.Kind=="New API")
        {
            var scale=await UnitScale(account,ct);
            var data=await Read(account,"/api/user/self",true,ct);
            var user=Data(data);
            Require(user.GetProperty("id").GetRawText()==account.User,"账户身份不符，请重新登录");
            decimal quota=user.GetProperty("quota").GetDecimal();
            Require(quota==decimal.Truncate(quota));
            decimal? used=user.TryGetProperty("used_quota",out var field) && field.ValueKind==JsonValueKind.Number &&
                field.TryGetDecimal(out var value) && value>=0 && value==decimal.Truncate(value)?value/scale:null;
            return new(0,quota/scale,used,scale);
        }
        if(account.Kind=="sub2api 账户")
        {
            var profile=SubData(await Read(account,"/api/v1/auth/me",true,ct));
            Require(account.Currency=="USD");
            long? id=profile.TryGetProperty("id",out var who) && who.TryGetInt64(out var n) && n>0?n:null;
            Require(account.Last?.AccountId==null || account.Last.AccountId==id,"账户身份已改变，请重新绑定");
            if(Text(profile,"status") is string state)Require(state=="active","账户已停用");
            return new(0,profile.GetProperty("balance").GetDecimal(),AccountId:id);
        }
        if(account.Kind=="sub2api")
        {
            var data=await Read(account,"/v1/usage",true,ct);
            Require(data.GetProperty("isValid").GetBoolean() && data.GetProperty("unit").GetString()==account.Currency);
            return new(0,data.GetProperty("balance").GetDecimal());
        }
        Require(account.Kind=="DeepSeek" && account.Address=="https://api.deepseek.com");
        var result=await Read(account,"/user/balance",true,ct);
        _=result.GetProperty("is_available").GetBoolean();
        var row=result.GetProperty("balance_infos").EnumerateArray().Single(x=>x.GetProperty("currency").GetString()==account.Currency);
        return new(0,decimal.Parse(row.GetProperty("total_balance").GetString()!,NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture));
    }
}
