using System.Text.Json;
using J = System.Text.Json.JsonElement;
namespace Deck.Sources;

internal sealed partial class Parser
{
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

    Usage? DeepSeek(J j,string? type,J d)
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
}
