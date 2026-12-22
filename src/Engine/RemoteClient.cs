using System.Text.Json;
using System.Net.Http.Headers;
using System.Globalization;
using static Deck.Rules;

namespace Deck;

public record SiteRatio(string Group,decimal Factor,long? Id=null);
public record SiteToken(long Id,string Alias,string Mask,string Group);
public sealed partial class RemoteClient(HttpClient http,Func<string,string> credential,Func<Binding,string>? resolveFile=null,Action<Binding,string>? saveGrant=null)
{
    async Task<JsonElement> Read(Binding account,string path,bool authenticate,CancellationToken cancel,int limit=1024*1024)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,new Uri(new Uri(account.Address),path));
        if(authenticate)
        {
            var file=resolveFile!=null?resolveFile(account):account.KeyGroup==null?account.Id:throw new InvalidDataException("未确认分组授权");
            var token=await Access(account,file,cancel);
            if(token.StartsWith("Bearer ",StringComparison.OrdinalIgnoreCase)) token=token[7..].Trim();
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
            if(account.Kind=="New API" && account.User!=null) request.Headers.Add("New-Api-User",account.User);
        }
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
    static JsonElement Data(JsonElement result)
    {
        Require(result.TryGetProperty("success",out var success) && success.ValueKind==JsonValueKind.True,
            "站点拒绝查询，请检查账户授权或接口支持");
        return result.GetProperty("data");
    }
    static CancellationTokenSource TimeoutFor(CancellationToken cancel)
    {
        var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        return timeout;
    }
    static JsonElement SubData(JsonElement response)
    {
        Require(response.GetProperty("code").GetInt32()==0,"请核对 sub2api 账户访问令牌");
        return response.GetProperty("data");
    }
    async Task<SiteRatio[]> SubGroups(Binding account,CancellationToken ct)
    {
        var rows=SubData(await Read(account,"/api/v1/groups/available",true,ct));
        var rates=SubData(await Read(account,"/api/v1/groups/rates",true,ct));
        return ParseSubGroups(rows,rates);
    }
    static bool FixedRate(JsonElement field,out decimal ratio)
    {
        ratio=0;
        return (field.ValueKind==JsonValueKind.Number ? field.TryGetDecimal(out ratio) :
            field.ValueKind==JsonValueKind.String && decimal.TryParse(field.GetString(),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out ratio))
            && ratio is >0 and <=10000;
    }
    internal static SiteRatio[] ParseSubGroups(JsonElement rows,JsonElement rates)
    {
        Require(rates.ValueKind is JsonValueKind.Null or JsonValueKind.Object);
        if(rates.ValueKind==JsonValueKind.Object)
        {
            var seen=new HashSet<string>();
            foreach(var rate in rates.EnumerateObject())Require(seen.Add(rate.Name),"站点返回重复倍率");
        }
        var result=new List<SiteRatio>();
        foreach(var row in rows.EnumerateArray())
        {
            if(row.TryGetProperty("peak_rate_enabled",out var peak) && peak.GetBoolean() ||
                Text(row,"subscription_type")=="subscription" || Text(row,"status") is string status && status!="active")continue;
            var id=row.GetProperty("id").GetInt64();
            var value=rates.ValueKind==JsonValueKind.Object && rates.TryGetProperty(id.ToString(CultureInfo.InvariantCulture),out var custom) &&
                custom.ValueKind!=JsonValueKind.Null ?custom:row.GetProperty("rate_multiplier");
            if(id>0 && FixedRate(value,out var ratio))
                result.Add(new(Name(row.GetProperty("name").GetString()),ratio,id));
        }
        Require(result.Count>0 && result.DistinctBy(r=>r.Group).Count()==result.Count && result.DistinctBy(r=>r.Id).Count()==result.Count,
            "没有唯一的固定分组倍率，峰谷价请手动填写");
        return result.ToArray();
    }
    public async Task<SiteRatio[]> Groups(Binding account,CancellationToken cancel)
    {
        using var timeout=TimeoutFor(cancel);
        if(account.Kind=="sub2api 账户")return await SubGroups(account,timeout.Token);
        Require(account.Kind=="New API");
        var data=Data(await Read(account,"/api/user/self/groups",true,timeout.Token));
        var groups=new List<SiteRatio>();
        var seen=new HashSet<string>();
        foreach(var entry in data.EnumerateObject())
        {
            Require(seen.Add(entry.Name),"站点返回重复分组");
            if(entry.Name=="auto" || entry.Value.ValueKind!=JsonValueKind.Object || !entry.Value.TryGetProperty("ratio",out var field)) continue;
            if(FixedRate(field,out var ratio))groups.Add(new(entry.Name,ratio));
        }
        Require(groups.Count>0,"没有可用的固定倍率");
        return groups.ToArray();
    }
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
    internal static long? SubGroupId(JsonElement item)
    {
        if(Text(item,"status")!="active")return null;
        var nested=item.TryGetProperty("group",out var obj) && obj.ValueKind==JsonValueKind.Object;
        var gid=item.TryGetProperty("group_id",out var field) && field.ValueKind==JsonValueKind.Number?
            field.GetInt64():nested?obj.GetProperty("id").GetInt64():0;
        if(nested && (obj.GetProperty("id").GetInt64()!=gid || Text(obj,"subscription_type")=="subscription" ||
            obj.TryGetProperty("peak_rate_enabled",out var peak) && peak.GetBoolean()))return null;
        return gid>0?gid:null;
    }
    static SiteToken? Token(JsonElement item,SiteRatio[]? sub)
    {
        string? group;
        if(sub!=null)
        {
            if(SubGroupId(item) is not long gid)return null;
            group=sub.SingleOrDefault(g=>g.Id==gid)?.Group;
        }
        else
        {
            if(item.TryGetProperty("status",out var status) && status.GetInt32()!=1)return null;
            group=item.GetProperty("group").GetString();
        }
        if(string.IsNullOrWhiteSpace(group) || group=="auto")return null;
        return MaskedToken(item,group);
    }
    internal static SiteToken MaskedToken(JsonElement item,string group)
    {
        var number=item.GetProperty("id").GetInt64();
        Require(number is >0 and <=9007199254740991,"密钥编号无效");
        var name=Text(item,"name");
        var key=Text(item,"key")??Text(item,"masked_key")??Text(item,"key_masked");
        var mask=MaskKey(key);
        if(!string.IsNullOrEmpty(key))name=name?.Replace(key,mask,StringComparison.Ordinal);
        return new(number,string.IsNullOrWhiteSpace(name)?"未命名":Name(name),mask,group);
    }
    public async Task<SiteToken[]> Tokens(Binding account,SiteRatio[] groups,CancellationToken cancel)
    {
        bool sub=account.Kind=="sub2api 账户";
        Require((sub || account.Kind=="New API"),"请先绑定远程账户");
        using var timeout=TimeoutFor(cancel);
        var tokens=new List<SiteToken>();
        var count=0;
        for(int page=1;page<=20;page++)
        {
            var data=sub ? SubData(await Read(account,$"/api/v1/keys?page={page}&page_size=100",true,timeout.Token)):
                Data(await Read(account,$"/api/token/?p={page}&page_size=100",true,timeout.Token));
            var items=data.ValueKind==JsonValueKind.Array?data:data.GetProperty("items");
            foreach(var item in items.EnumerateArray())
                if(Token(item,sub?groups:null) is { } token)tokens.Add(token);
            count+=items.GetArrayLength();
            if(data.ValueKind==JsonValueKind.Array || !data.TryGetProperty("total",out var total) || count>=total.GetInt32())break;
            Require(items.GetArrayLength()>0 && page<20,"密钥列表不完整，请缩小范围后重试");
        }
        Require(tokens.DistinctBy(t=>t.Id).Count()==tokens.Count,"密钥列表发生变化，请重新读取");
        return tokens.ToArray();
    }
    public async Task<SiteRatio> Ratio(Binding account,FactorLink link,CancellationToken cancel)
    {
        using var timeout=TimeoutFor(cancel);
        var id=link.TokenId??throw new InvalidDataException("请重新关联远程密钥");
        Require(id>0 && link.Binding==account.Id && link.Provider==account.Provider && account.Kind is "New API" or "sub2api 账户");
        bool sub=account.Kind=="sub2api 账户";
        var raw=sub?SubData(await Read(account,$"/api/v1/keys/{id}",true,timeout.Token)):
            Data(await Read(account,$"/api/token/{id}",true,timeout.Token));
        var groups=await Groups(account,timeout.Token);
        var token=Token(raw,sub?groups:null);
        return VerifyRatio(link,token,groups);
    }
    internal static SiteRatio VerifyRatio(FactorLink link,SiteToken? token,SiteRatio[] groups)
    {
        Require(token!=null && token.Id==link.TokenId,"密钥已失效或不再使用固定分组");
        if(link.TokenMask?.Contains('…')==true)Require(link.TokenMask==token!.Mask,"密钥掩码已变化，请重新关联");
        return groups.SingleOrDefault(x=>x.Group==token!.Group)
            ?? throw new InvalidDataException("未找到对应的固定倍率分组");
    }
    public static bool Unauthorized(Exception ex)=>ex is HttpRequestException {StatusCode:System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized};
    public async Task<Reading> Query(Binding account,CancellationToken cancel)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var ct=timeout.Token;
        if(account.Kind=="New API")
        {
            var status=await Read(account,"/api/status",false,ct);
            Require(status.GetProperty("success").GetBoolean());
            var scale=status.GetProperty("data").GetProperty("quota_per_unit").GetDecimal();
            Require(scale>0);
            var data=await Read(account,"/api/user/self",true,ct);
            Require(data.GetProperty("success").GetBoolean());
            var user=data.GetProperty("data");
            Require(user.GetProperty("id").GetRawText()==account.User);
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

public sealed class BalanceClock(Ledger ledger,TimeProvider time,Func<Binding,CancellationToken,Task<Reading>> query,
    Func<Binding,Reading,long,CancellationToken,Task<ReceiptBatch>>? receipts=null) : IAsyncDisposable
{
    sealed class Slot
    {
        public long Due;
        public long? Retry;
        public int Attempts;
        public long? Silence;
        public bool Active=>Silence!=null;
        public bool Running;
        public bool AwaitSilence;
        public int Interval;
        public Task Job=Task.CompletedTask;
        public CancellationTokenSource? Request;
    }
    readonly object sync=new();
    readonly Dictionary<string,Slot> slots=[];
    readonly CancellationTokenSource stop=new();
    ITimer? timer;
    long Now=>time.GetTimestamp();
    long Seconds(int n)=>n*time.TimestampFrequency;
    public event Action? Changed;
    public void Start()
    {
        lock(sync)
        {
            started=true;
            ledger.ScheduleChanged+=Recalculate;
            ledger.ActivityChanged+=Activity;
            int delay=3;
            foreach(var b in ledger.Bindings())
            {
                ledger.RemoteState(b,"等待启动同步");
                var silence=Silence(b);
                slots[b.Id]=new(){Due=Now+Seconds(delay++),Silence=silence,Interval=silence!=null?ledger.Settings.Interval:5};
            }
            Arm();
        }
    }
    long? Silence(Binding b)=>ledger.ActiveUntil(b.Provider) is long at?
        Now+Math.Max(0,at-ledger.Now)*time.TimestampFrequency/1000:null;
    bool started;
    void Arm()
    {
        if(!started || stop.IsCancellationRequested)return;
        if(slots.Count==0){timer?.Dispose();timer=null;return;}
        timer??=time.CreateTimer(_=>Tick(),null,Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan);
        long next=long.MaxValue;
        foreach(var slot in slots.Values)
        {
            if(slot.Running)continue;
            next=Math.Min(next,Math.Min(slot.Due,Math.Min(slot.Retry??long.MaxValue,slot.Silence??long.MaxValue)));
        }
        timer.Change(next==long.MaxValue?Timeout.InfiniteTimeSpan:
            TimeSpan.FromMilliseconds(Math.Max(1,Math.Ceiling((next-Now)*1000d/time.TimestampFrequency))),Timeout.InfiniteTimeSpan);
    }
    public Task Refresh(string provider,bool verify=false)
    {
        lock(sync)
        {
            if(stop.IsCancellationRequested || ledger.Remote(provider) is not Binding b)return Task.CompletedTask;
            var task=Schedule(b,true,verify);
            Arm();
            return task;
        }
    }
    void Activity()
    {
        lock(sync)if(slots.Count>0)Recalculate();
    }
    public void Tick()
    {
        lock(sync)
        {
            if(stop.IsCancellationRequested)return;
            if((slots.Count==0 && !started) || slots.Values.Any(s=>!s.Running && (s.Due<=Now || s.Silence<=Now || s.Retry<=Now)))Recalculate();
            else Arm();
        }
    }
    void Recalculate()
    {
        lock(sync)
        {
            if(stop.IsCancellationRequested)return;
            var bindings=ledger.Bindings();
            foreach(var (key,slot) in slots.ToArray())
                if(bindings.All(b=>b.Id!=key))
                {
                    slot.Request?.Cancel();
                    if(!slot.Running)slots.Remove(key);
                }
            foreach(var b in bindings)_=Schedule(b,false);
            Arm();
        }
    }
    Task Schedule(Binding b,bool force,bool verify=false)
    {
        if(!slots.TryGetValue(b.Id,out var s))slots[b.Id]=s=new();
        var silence=Silence(b);
        bool active=silence!=null;
        int interval=active?ledger.Settings.Interval:5;
        if(s.Active && !active){s.AwaitSilence=true;s.Due=Now+Seconds(300);}
        if(active)s.AwaitSilence=false;
        if(s.Interval!=interval && active && s.Interval!=0)s.Due=Math.Min(s.Due,Now+Seconds(interval*60));
        s.Silence=silence;s.Interval=interval;
        if(s.Running)
        {
            if(verify)throw new InvalidDataException("余额同步正在进行，请完成后再核对到账");
            return s.Job;
        }
        if(s.AwaitSilence && ledger.CaughtUp(b.Provider)){force=true;s.AwaitSilence=false;}
        if(force || Now>=s.Due)
        {
            s.Due=Now+Seconds(interval*60);
            s.Attempts=0;
        }
        else if(s.Retry==null || Now<s.Retry)return Task.CompletedTask;
        s.Retry=null;
        s.Attempts++;
        s.Running=true;
        var request=s.Request=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        s.Job=Task.Run(async ()=>
        {
            bool retry=false;
            try
            {
                var reading=(await query(b,request.Token)) with {At=ledger.Now};
                ReceiptBatch? details=null;
                string? issue=null;
                if(receipts!=null && ledger.DetailWindow(b,reading,verify) is long from)
                {
                    try{details=await receipts(b,reading,from,request.Token);}
                    catch(Exception ex) when(!request.IsCancellationRequested)
                    {
                        issue="明细不可用，保留余额观测 · "+RemoteClient.Failure(ex);
                    }
                }
                if(!request.IsCancellationRequested)
                {
                    try{ledger.Observe(b,reading,details,issue);}
                    catch(Exception ex) when(details!=null && ex is InvalidDataException or OverflowException or JsonException)
                    {
                        ledger.Observe(b,reading,detailFailure:"明细未通过核对，已保留余额观测");
                    }
                }
            }
            catch(Exception ex) when(!stop.IsCancellationRequested)
            {
                if(RemoteClient.Unauthorized(ex))ledger.RevokeIfCurrent(b);
                bool transient=ex is OperationCanceledException or TimeoutException ||
                    ex is HttpRequestException h && (h.StatusCode==null || (int)h.StatusCode>=500 || (int)h.StatusCode is 408 or 429);
                retry=transient && interval>=3 && s.Attempts<3;
                ledger.RemoteState(b,retry?"15 秒后重试":transient?"同步失败":"请检查绑定或站点格式",!retry);
            }
            catch(OperationCanceledException){ }
            finally
            {
                lock(sync)
                {
                    s.Request=null;request.Dispose();s.Running=false;
                    if(!stop.IsCancellationRequested)
                    {
                        if(ledger.Remote(b.Provider)?.Id!=b.Id)slots.Remove(b.Id);
                        else if(s.AwaitSilence && ledger.CaughtUp(b.Provider))s.Due=Now;
                        else if(retry && s.Interval>=3)s.Retry=Now+Seconds(15);
                        Arm();
                    }
                }
            }
            if(!stop.IsCancellationRequested)Changed?.Invoke();
        });
        var job=s.Job;
        _=job.ContinueWith(done=>{
            lock(sync)if(s.Job==done)s.Job=Task.CompletedTask;
        },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        return job;
    }
    internal Task Wait() { lock(sync) return Task.WhenAll(slots.Values.Select(s=>s.Job)); }
    public async ValueTask DisposeAsync()
    {
        ledger.ScheduleChanged-=Recalculate;
        ledger.ActivityChanged-=Activity;
        lock(sync){stop.Cancel();timer?.Dispose();}
        try {await Wait();} catch(Exception) when(stop.IsCancellationRequested) { }
        stop.Dispose();
    }
}
