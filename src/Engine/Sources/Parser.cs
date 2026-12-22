using System.Text.Json;
using System.Globalization;
using J = System.Text.Json.JsonElement;

namespace Deck.Sources;

internal static class Fields
{
    public static J Get(this J j, string k) => j.ValueKind == JsonValueKind.Object && j.TryGetProperty(k, out var v) ? v : default;
    public static string? Text(this J j, string k) => j.Get(k) is { ValueKind: JsonValueKind.String } v ? Rules.Name(v.GetString()) : null;
    public static long? Number(this J j, string k) => j.Get(k) switch
    {
        { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
        { ValueKind: JsonValueKind.Number } v when v.TryGetInt64(out var n) && n >= 0 && n < 9007199254740992 => n,
        _ => throw new InvalidDataException()
    };
    public static long Time(this J j, string k = "timestamp")
    {
        if (j.Text(k) is not string s) return j.Number(k) ?? throw new InvalidDataException();
        if (!(s.EndsWith('Z') || s.Length >= 6 && (s[^6] is '+' or '-') && s[^3] == ':') ||
            !DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) throw new InvalidDataException();
        return d.ToUnixTimeMilliseconds();
    }
    public static long? OptionalTime(this J j,string name) =>
        j.Get(name) is { ValueKind:JsonValueKind.Number } v && v.TryGetInt64(out long n) && n is >=0 and <253402214400000 ? n : null;
    static readonly string[] ProviderFields=["provider_id","providerId","model_provider","model_provider_id","modelProvider","provider"];
    public static string? Provider(this J j)
    {
        string? found=null;
        foreach(var name in ProviderFields)
        {
            var value=j.Get(name);
            if(value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)continue;
            string? tag=value.ValueKind switch
            {
                JsonValueKind.String=>ProviderId.Clean(value.GetString()),
                JsonValueKind.Number when value.TryGetInt64(out long n)=>n.ToString(CultureInfo.InvariantCulture),
                _=>ProviderId.Invalid
            };
            if(found!=null && found!=tag)return ProviderId.Invalid;
            found=tag;
        }
        return found;
    }
    public static string? ConsistentProvider(this J j,J other)
    {
        var first=j.Provider();
        var second=other.Provider();
        return first==null?second:second==null || first==second?first:ProviderId.Invalid;
    }
    // Only explicit numeric API-key record IDs. A provider name, requestId or model is never a credential.
    public static CredentialReference? Reference(this J j,string? tag)
    {
        if(tag==null || tag==ProviderId.Invalid || ProviderId.Clean(tag)!=tag)return null;
        var first=j.OptionalTime("api_key_id");var second=j.OptionalTime("apiKeyId");
        if(first!=null && second!=null && first!=second)return null;
        return (first??second) is long n && n>0?new(tag,n):null;
    }
    public static string Id(params object?[] parts) => parts.Any(p => p == null) ? throw new InvalidDataException() : JsonSerializer.Serialize(parts);
}

internal sealed class Parser
{
    public string? Session { get; set; }
    public string? Model { get; set; }
    public string? Turn { get; set; }
    public long? Started { get; set; }
    public string? Provider {get;set;}
    public string? SessionProvider {get;set;}
    public string? NextModel {get;set;}
    public string? NextProvider {get;set;}
    public bool UserSubmitted {get;set;}
    public long? LatestBoundary {get;set;}
    public long? StreamStart {get;set;}
    public long? StreamEnd {get;set;}
    public long? ContentEnd {get;set;}
    public bool Reasoning {get;set;}
    public bool ToolCall {get;set;}
    public bool Uncertain {get;set;}
    public string? LastResponse {get;set;}
    void Begin(long? start,bool uncertain=false)
    {
        Started=start;StreamStart=StreamEnd=ContentEnd=null;Reasoning=ToolCall=false;Uncertain=uncertain;
        if(start!=null)LatestBoundary=start;
    }
    public bool Compact { get; set; }
    public bool Meta { get; set; }
    public bool Native { get; set; }
    public Tokens? Cumulative { get; set; }
    public long? Step { get; set; }

    public record Attempt(long? Turn,long? Step,long First,long Last);
    public Attempt? Timing { get; set; }
    public record Legacy(string Turn,Tokens Counts,string Key);
    public List<Legacy> Snapshots { get; set; } = [];
    public Dictionary<string,string> Aliases { get; set; } = [];

    static Attempt? StreamTimes(J d)
    {
        if (d.Get("stream") is not { ValueKind:JsonValueKind.Array } rows) return null;
        long first=long.MaxValue, last=0;
        static bool TextDelta(J value) => value.ValueKind==JsonValueKind.String && value.GetString()!.Length>0;
        void Add(long at) { first=Math.Min(first,at); last=Math.Max(last,at); }
        try
        {
            foreach(var r in rows.EnumerateArray())
            {
                var type=r.Text("type");
                if(type=="chunk")
                {
                    var part=r.Get("chunk");
                    var valid=part.Text("type") switch
                    {
                        "text-delta" or "reasoning-delta"=>TextDelta(part.Get("text")),
                        "tool-call-delta"=>TextDelta(part.Get("argumentsDelta")) || TextDelta(part.Get("name")),
                        _=>false
                    };
                    if(valid && r.Number("time") is long at) Add(at);
                }
                else if(type is "text-chunks" or "reasoning-chunks" or "tool-call-chunks" && r.Number("time0") is long start)
                {
                    bool tool=type=="tool-call-chunks";
                    if(tool && TextDelta(r.Get("name"))) Add(start);
                    var gaps=r.Get("dt"); var fragments=r.Get(tool?"args":"texts");
                    if(fragments.ValueKind!=JsonValueKind.Array) continue;
                    int i=0;
                    foreach(var part in fragments.EnumerateArray())
                    {
                        if(i>0)
                        {
                            if(gaps.ValueKind!=JsonValueKind.Array || gaps.GetArrayLength()<i || gaps[i-1].ValueKind!=JsonValueKind.Number
                                || !gaps[i-1].TryGetInt64(out var delta) || delta<0) break;
                            start=checked(start+delta);
                        }
                        if(TextDelta(part)) Add(start);
                        i++;
                    }
                }
            }
        }
        catch(Exception ex) when(ex is OverflowException or InvalidDataException) { return null; }
        return last==0?null:new(d.Number("turn"),d.Number("step"),first,last);
    }

    public Usage? Parse(string source, J j)
    {
        var type = j.Text("type");
        var p = j.Get("payload");
        var d = j.Get("data");
        if (source == "Codex") return Codex(j, type, p);
        if (source == "DeepSeek Harness")
        {
            if (type == "session") { Session = j.Text("id"); NextModel=NextProvider=null; SessionProvider=Provider=j.Provider(); Model = null; Timing = null; Turn = null; Step = Started = null; }
            if (type == "request/header")
            {
                var settings=d.Get("header").Get("config");
                Model=settings.Text("model")??NextModel??Model;
                Provider=settings.ConsistentProvider(d)??NextProvider??Provider??SessionProvider;
                NextModel=NextProvider=null;
            }
            if (type == "model/selection")
            {
                NextModel=d.Text("model")??d.Get("config").Text("model");
                NextProvider=d.ConsistentProvider(d.Get("config"));
            }
            if (type == "step/turn") { Turn = d.Number("turn")?.ToString(); Step = d.Number("step"); Started = j.Time("time"); }
            if (type == "assistant/attempt" && StreamTimes(d) is Attempt timing) Timing=timing;
            if (type != "assistant/message" || !d.Get("usage").IsObject()) return null;
            var turn = d.Number("turn"); var step = d.Number("step");
            var usage = d.Get("usage"); var input = usage.Number("inputTokens") ?? throw new InvalidDataException();
            var output = usage.Number("outputTokens") ?? throw new InvalidDataException();
            var read = usage.Number("cacheReadTokens") ?? (usage.Number("totalTokens") - input - output);
            var at = j.Time("time"); var timingStart=turn?.ToString()==Turn && step==Step?Started:null;
            var span=StreamTimes(d);
            if (Timing is Attempt a && a.Turn==turn && a.Step==step)
            {
                span=span==null?a:a with {First=Math.Min(span.First,a.First),Last=Math.Max(span.Last,a.Last)};
                Timing=null;
            }
            long? duration=null;
            if(span!=null && span.Last<=at && !(span.First<timingStart) && span.First<at)
                duration=span.Last-span.First;
            var origin=d.Get("message").Get("source");
            var model=origin.Text("model")??d.Get("message").Text("model")??Model??NextModel;
            var tag=origin.Provider()??d.Provider()??Provider??NextProvider;
            Model=model;Provider=tag;
            return new(Fields.Id(Session, turn, step), Session!, model ?? throw new InvalidDataException(), at,
                new(input + (read ?? 0), read, 0, output), duration, Started: timingStart) {Credential=origin.Reference(tag),ProviderTag=tag,OutputEnd=duration>0?span?.Last:null};
        }
        if (source == "Claude Code")
        {
            var m = j.Get("message"); var u = m.Get("usage"); var model = m.Text("model");
            if (type != "assistant" || !u.IsObject() || model is null or "<synthetic>" or "synthetic" or "local") return null;
            var r = u.Number("cache_read_input_tokens"); var w = u.Number("cache_creation_input_tokens");
            var i = u.Number("input_tokens") ?? throw new InvalidDataException();
            return new(Fields.Id(m.Text("id")), j.Text("sessionId") ?? throw new InvalidDataException(), model, j.Time(),
                new(i + (r ?? 0) + (w ?? 0), r, w, u.Number("output_tokens") ?? throw new InvalidDataException())) {Credential=m.Reference(m.ConsistentProvider(j)),ProviderTag=m.ConsistentProvider(j)};
        }
        var provider = j.Get("providerData"); var raw = provider.Get("rawUsage");
        if (!raw.IsObject()) return null;
        var session = j.Text("sessionId") ?? throw new InvalidDataException();
        var hit = raw.Number("prompt_cache_hit_tokens") ?? raw.Get("prompt_tokens_details").Number("cached_tokens") ?? raw.Number("cache_read_input_tokens");
        return new(Fields.Id(session, provider.Text("messageId") ?? j.Text("id")), session,
            j.Text("requestModelId") ?? provider.Text("requestModelId") ?? j.Text("model") ?? throw new InvalidDataException(),
            j.Time(), new(raw.Number("prompt_tokens") ?? throw new InvalidDataException(), hit, raw.Number("cache_creation_input_tokens"),
                raw.Number("completion_tokens") ?? throw new InvalidDataException())) {ProviderTag=provider.ConsistentProvider(j)};
    }

    Usage? Codex(J j, string? type, J p)
    {
        if (type == "session_meta" && !Meta)
        {
            Meta = true; SessionProvider=Provider=p.Provider();
            if (p.Text("originator")?.Replace(' ', '_').ToLowerInvariant() is "codex_desktop" or "codex_work_desktop" &&
                (p.Text("source") == "vscode" || p.Get("source").Get("subagent").Get("thread_spawn").ValueKind != JsonValueKind.Undefined)) Session = p.Text("id");
        }
        if (Session == null || p.Text("thread_id") is string thread && thread != Session) return null;
        var ev = type == "event_msg" ? p.Text("type") : null;
        var turn = p.Text("turn_id");
        if(type=="thread_settings" || ev is "thread_settings" or "thread_settings_changed" || p.Get("thread_settings").IsObject())
        {
            var change=p.Get("thread_settings").Provider()??p.Provider();
            if(change!=null && !(j.Time()<LatestBoundary))SessionProvider=Provider=change;
            if(type=="thread_settings" || ev is "thread_settings" or "thread_settings_changed")return null;
        }
        if (type == "compacted" || ev == "context_compacted") Compact = true;
        if (type == "turn_context" || ev == "task_started")
        {
            var boundary=j.Time();
            if(boundary<LatestBoundary)return null;
            if(turn!=Turn || Turn==null)
            {
                Model=null;Begin(boundary);Turn=turn;UserSubmitted=false;Provider=SessionProvider;
            }
            Provider=p.Provider()??Provider;
            if (type == "turn_context") Model = p.Text("model");
            return null;
        }
        if(turn!=null && turn!=Turn)return null;
        if(ev=="user_message" && Model==null && Started!=null && !UserSubmitted)
        {
            if(j.Time()>=Started){Begin(j.Time());UserSubmitted=true;}
            return null;
        }
        if(Model==null)return null;
        var at = j.Time();
        var item=p.Get("item");
        if(at<LatestBoundary && type!="token_usage_record" && ev!="token_count")return null;
        if(ev=="turn_aborted"){Begin(null,true);LatestBoundary=at;return null;}
        if(ev=="user_message"){Uncertain=true;return null;}
        if(type=="response_item" && p.Text("type") is "function_call_output" or "custom_tool_call_output")
        {
            Begin(at,ContentEnd!=null || StreamEnd!=null);
            return null;
        }
        if(ev=="item_completed" && item.Text("type") is "Reasoning" or "AgentMessage")
        {
            var first=item.OptionalTime("started_at_ms")??p.OptionalTime("started_at_ms");
            var last=item.OptionalTime("completed_at_ms")??p.OptionalTime("completed_at_ms");
            if(first>0 && first<last && last<=at && first>=Started)
            {
                StreamStart=Math.Min(StreamStart??long.MaxValue,first.Value);
                StreamEnd=Math.Max(StreamEnd??0,last.Value);
                Reasoning|=item.Text("type")=="Reasoning";
            }
            return null;
        }
        if(ev=="agent_message" || type=="response_item" && (p.Text("type") is "function_call" or "custom_tool_call" || p.Text("role")=="assistant"))
        {
            if(type=="response_item" && p.Text("type") is "function_call" or "custom_tool_call")ToolCall=true;
            if(at>=Started)ContentEnd=Math.Max(ContentEnd??0,at);
            return null;
        }
        string id; string? response=null; Tokens t;
        if (type == "token_usage_record")
        {
            id = response = Fields.Id(Session, p.Text("response_id"));
            t = Counts(p.Get("usage"));
            if (!t.Valid) return null;
            Native = true;
            if(Aliases.TryGetValue(id,out var known)) id=known;
            else if(Snapshots.FirstOrDefault(s=>s.Turn==Turn && s.Counts==t) is Legacy prior)
            {
                if(Aliases.Count>=500) Aliases.Remove(Aliases.Keys.First());
                Aliases[id]=prior.Key;
                Snapshots.Remove(prior);
                id=prior.Key;
            }
        }
        else if (!Native && ev == "token_count")
        {
            var info = p.Get("info"); var total = info.Get("total_token_usage");
            if (!total.IsObject()) return null;
            var now = Counts(total); var prev = Cumulative; Cumulative = now;
            // Legacy snapshots are evidence only when a matching per-request delta is present.
            if (!info.Get("last_token_usage").IsObject() || prev == now) return null;
            t = Counts(info.Get("last_token_usage"));
            if (now.Input - (prev?.Input ?? 0) != t.Input || now.Output - (prev?.Output ?? 0) != t.Output) return null;
            if (!t.Valid || !now.Valid || now.Read != null && t.Read != null && now.Read - (prev?.Read??0) != t.Read) return null;
            id = Fields.Id(Session, Turn, now.Input, now.Output);
            Snapshots.Add(new(Turn!,t,id));
            if(Snapshots.Count>500) Snapshots.RemoveAt(0);
        }
        else return null;
        var usage=type=="token_usage_record"?p.Get("usage"):p.Get("info").Get("last_token_usage");
        // Item timestamps do not cover generation of tool arguments. Billing includes them.
        // Use the request boundary through the last output, excluding the later usage report.
        bool stream=!ToolCall && StreamStart!=null && StreamEnd<=at && (Reasoning || usage.OptionalTime("reasoning_output_tokens")==0);
        var finish=stream?Math.Max(StreamEnd!.Value,ContentEnd<=at?ContentEnd.Value:0):
            ContentEnd>Started && ContentEnd<=at?ContentEnd.Value:at;
        bool late=at<LatestBoundary || response!=null && response==LastResponse;
        long? duration=Uncertain || late?0:stream?finish-StreamStart:null;
        var result = new Usage(id, Session, Model, at, t,duration,Compact,late?null:Started)
            { Turn=Turn,Response=response,Credential=late?null:p.Reference(p.Provider()??Provider),ProviderTag=p.Provider()??Provider,RoutingUncertain=late,OutputEnd=finish==at?null:finish,
              HasToolCall=ToolCall };
        if(!late){LastResponse=response;LatestBoundary=at;Compact=false;Begin(null,Uncertain);}
        return result;
    }
    static Tokens Counts(J u) => new(u.Number("input_tokens") ?? throw new InvalidDataException(),
        u.Number("cached_input_tokens"), u.Number("cache_write_input_tokens") ?? 0, u.Number("output_tokens") ?? throw new InvalidDataException());
}
internal static class JsonKind { public static bool IsObject(this J j) => j.ValueKind == JsonValueKind.Object; }
