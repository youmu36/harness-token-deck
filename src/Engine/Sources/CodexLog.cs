using System.Text.Json;
using J = System.Text.Json.JsonElement;
namespace Deck.Sources;

internal sealed partial class Parser
{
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
