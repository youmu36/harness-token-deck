using System.Text.Json;
using J = System.Text.Json.JsonElement;
namespace Deck.Sources;

internal static class ClaudeLog
{
    internal static Usage? Parse(J j,string? type)
    {
        var m = j.Get("message"); var u = m.Get("usage"); var model = m.Text("model");
        if (type != "assistant" || !u.IsObject() || model is null or "<synthetic>" or "synthetic" or "local") return null;
        var r = u.Number("cache_read_input_tokens"); var w = u.Number("cache_creation_input_tokens");
        var i = u.Number("input_tokens") ?? throw new InvalidDataException();
        return new(Fields.Id(m.Text("id")), j.Text("sessionId") ?? throw new InvalidDataException(), model, j.Time(),
            new(i + (r ?? 0) + (w ?? 0), r, w, u.Number("output_tokens") ?? throw new InvalidDataException())) {Credential=m.Reference(m.ConsistentProvider(j)),ProviderTag=m.ConsistentProvider(j)};
    }
}
