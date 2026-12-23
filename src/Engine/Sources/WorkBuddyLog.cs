using System.Text.Json;
using J = System.Text.Json.JsonElement;
namespace Deck.Sources;

internal static class WorkBuddyLog
{
    internal static Usage? Parse(J j)
    {
        var provider = j.Get("providerData"); var raw = provider.Get("rawUsage");
        if (!raw.IsObject()) return null;
        var session = j.Text("sessionId") ?? throw new InvalidDataException();
        var hit = raw.Number("prompt_cache_hit_tokens") ?? raw.Get("prompt_tokens_details").Number("cached_tokens") ?? raw.Number("cache_read_input_tokens");
        return new(Fields.Id(session, provider.Text("messageId") ?? j.Text("id")), session,
            j.Text("requestModelId") ?? provider.Text("requestModelId") ?? j.Text("model") ?? throw new InvalidDataException(),
            j.Time(), new(raw.Number("prompt_tokens") ?? throw new InvalidDataException(), hit, raw.Number("cache_creation_input_tokens"),
                raw.Number("completion_tokens") ?? throw new InvalidDataException())) {ProviderTag=provider.ConsistentProvider(j)};
    }
}
