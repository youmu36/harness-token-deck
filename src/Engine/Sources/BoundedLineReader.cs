using ZstdSharp;

namespace Deck.Sources;

internal static class BoundedLineReader
{
    // The callback consumes a borrowed slice before the next read. Only split records need a copy.
    internal static bool ReadLines(LimitedStream bounded,bool compressed,long start,
        Func<ReadOnlyMemory<byte>,long,bool,bool,bool> consume,CancellationToken cancel,
        long until=long.MaxValue,Action<long>? truncated=null)
    {
        const int max=8*1024*1024;
        using var decoder=compressed?new DecompressionStream(bounded,leaveOpen:true):null;
        Stream input=decoder??(Stream)bounded;
        using var rented=System.Buffers.MemoryPool<byte>.Shared.Rent(65536);
        var buffer=rented.Memory[..65536];
        for(long skip=compressed?start:0;skip>0;)
        {
            cancel.ThrowIfCancellationRequested();
            int count=input.Read(buffer.Span[..(int)Math.Min(skip,buffer.Length)]);
            if(count==0)throw new IOException();
            skip-=count;
        }
        using var line=new MemoryStream();
        bool overflow=false;
        bool Finish(ReadOnlyMemory<byte> part,long end,bool complete)
        {
            if(line.Length+part.Length>max)overflow=true;
            if(overflow)part=default;
            else if(line.Length!=0)
            {
                line.Write(part.Span);
                part=line.GetBuffer().AsMemory(0,(int)line.Length);
            }
            if(part.Span.StartsWith("\uFEFF"u8))part=part[3..];
            bool stop=consume(part,end,complete,overflow);
            line.SetLength(0);overflow=false;
            return stop;
        }
        long pos=start;
        while(true)
        {
            cancel.ThrowIfCancellationRequested();
            var count=input.Read(buffer.Span);
            if(count==0)break;
            var remaining=buffer[..count];
            while(!remaining.IsEmpty)
            {
                int index=remaining.Span.IndexOf((byte)10);
                if(index<0)
                {
                    if(line.Length+remaining.Length>max)overflow=true;
                    if(!overflow)line.Write(remaining.Span);
                    pos+=remaining.Length;
                    break;
                }
                pos+=index+1;
                if(Finish(remaining[..index],pos,true))return true;
                remaining=remaining[(index+1)..];
            }
            if(pos>until){truncated?.Invoke(pos);return true;}
        }
        if(line.Length!=0 || overflow)Finish(default,pos,false);
        return false;
    }
    internal sealed class LimitedStream(Stream source, long size) : Stream
    {
        public long Remaining = size;
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = source.Read(buffer, offset, (int)Math.Min(count, Remaining)); Remaining -= n; return n;
        }
        public override int Read(Span<byte> buffer)
        {
            int n=source.Read(buffer[..(int)Math.Min(buffer.Length,Remaining)]);
            Remaining-=n;
            return n;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length { get; } = size;
        public override long Position { get => Length - Remaining; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long n, SeekOrigin o) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int offset, int count) => throw new NotSupportedException();
    }
}
