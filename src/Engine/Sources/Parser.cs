using System.Text.Json;
using J = System.Text.Json.JsonElement;
namespace Deck.Sources;

internal sealed partial class Parser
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
    // Timing evidence must not move the request boundary used for pricing and routing.
    public long? EstimateStart {get;set;}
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
        EstimateStart=null;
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

    public Usage? Parse(string source, J j) => source switch
    {
        "Codex" => Codex(j,j.Text("type"),j.Get("payload")),
        "DeepSeek Harness" => DeepSeek(j,j.Text("type"),j.Get("data")),
        "Claude Code" => ClaudeLog.Parse(j,j.Text("type")),
        "WorkBuddy" => WorkBuddyLog.Parse(j),
        _ => throw new InvalidDataException("未知日志来源")
    };
}
