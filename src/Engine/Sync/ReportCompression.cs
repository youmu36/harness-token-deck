using System.Buffers;
using System.IO.Compression;
using System.Text.Json;
using static Deck.Rules;

namespace Deck;

// Retain JSON object paths and byte limits in both OneDrive transports. All new daily
// parts use this envelope. Old JSON months and frozen wallet commits stay readable.
internal static class ReportCompression
{
    const int ExpandedLimit=16*1024*1024;
    static readonly JsonSerializerOptions Compact=new(SyncFormat.Json){WriteIndented=false};
    sealed record Envelope(byte[] Brotli,int Length);
    internal static ReadOnlySpan<byte> Prefix=>"{\"brotli\":"u8;

    internal static byte[] EncodePart(MonthPart part)
    {
        var raw=JsonSerializer.SerializeToUtf8Bytes(part,Compact);
        Require(raw.Length<=ExpandedLimit,"日分片过大，请减少共享范围");
        using var buffer=new MemoryStream();
        using(var compressor=new BrotliStream(buffer,CompressionLevel.Optimal,true))compressor.Write(raw);
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new Envelope(buffer.ToArray(),raw.Length),Compact);
        Require(bytes.Length<=SyncFormat.MaxPart,"压缩分片超过 2 MiB");
        return bytes;
    }

    internal static byte[] UnpackPart(byte[] bytes)
    {
        var envelope=JsonSerializer.Deserialize<Envelope>(bytes,Compact)!;
        Require(envelope.Length is >0 and <=ExpandedLimit && envelope.Brotli.Length>0,"日分片解压长度异常");
        var buffer=new byte[envelope.Length];
        using var decoder=new BrotliDecoder();
        var status=decoder.Decompress(envelope.Brotli,buffer,out var read,out var written);
        Require(status==OperationStatus.Done && written==buffer.Length && read==envelope.Brotli.Length,"日压缩分片不完整");
        return buffer;
    }
}
