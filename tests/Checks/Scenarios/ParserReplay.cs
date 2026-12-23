using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using ZstdSharp;
using static System.IO.Path;

sealed partial class CheckSuite
{
    void ParserReplay()
    {
        var parserLab=Make("parser");
        var streamPath=Combine(parserLab,"frames.jsonl.zstd");
        using(var codec = new Compressor())
        {
            var frames=System.Text.Encoding.UTF8.GetBytes("""
                {"type":"session","id":"d"}
                {"type":"request/header","data":{"header":{"config":{"model":"m"}}}}
                {"type":"step/turn","data":{"turn":1,"step":2},"time":500}
                {"type":"assistant/attempt","data":{"turn":1,"step":2,"stream":[{"type":"chunk","chunk":{"type":"reasoning-delta","text":"a"},"time":1000}]}}
                """+"\n");
            var end=System.Text.Encoding.UTF8.GetBytes("""
                {"type":"assistant/message","time":6000,"data":{"turn":1,"step":2,"stream":[{"type":"text-chunks","time0":2000,"dt":[500],"texts":["a","b"]}],"usage":{"inputTokens":10,"outputTokens":30}}}
                """);
            File.WriteAllBytes(streamPath,[..codec.Wrap(frames),..codec.Wrap(end)]);
        }
        var dshFile=Reader.Discover("DeepSeek Harness",parserLab,default).Single();
        Assert(Reader.Read("DeepSeek Harness",dshFile,new(),default).Items.Single().Duration==1500,"DSH consecutive frames, latest attempt and packed stream timing");
        var mixed=Combine(parserLab,"mixed.jsonl");
        var lines=File.ReadAllLines(Fixture("codex/desktop.jsonl"));
        File.WriteAllLines(mixed,[lines[0],lines[1],lines[3].Replace("\"info\":{","\"info\":{\"last_token_usage\":{\"input_tokens\":100,\"cached_input_tokens\":40,\"output_tokens\":10},"),lines[2],lines[2].Replace("turn-1","mismatch")]);
        var mixedBatch=Reader.Read("Codex",Reader.Discover("Codex",parserLab,default).Single(),new(),default);
        Assert(mixedBatch.Items.Select(x=>x.Key).Distinct().Count()==1,"Codex legacy followed by native, unrelated turn ignored");
    }
}
