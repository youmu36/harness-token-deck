using Deck;
using System.IO.Compression;
using System.Text.Json;

static partial class SyncChecks
{
    // Estimate the extra wire bytes of optional session pages. Use the real session and
    // branch DTOs, with 30 synthetic days and no machine data, paths or raw identifiers.
    static void ReportSizes(Action<bool,string> check)
    {
        WalletSizes(check);
        var compact=new JsonSerializerOptions(SyncFormat.Json){WriteIndented=false};
        static int Size(byte[] raw)
        {
            using var buffer=new MemoryStream();
            using(var compressor=new BrotliStream(buffer,CompressionLevel.Optimal,true))compressor.Write(raw);
            return JsonSerializer.SerializeToUtf8Bytes(new {brotli=buffer.ToArray(),length=raw.Length}).Length;
        }
        foreach(int count in new[]{10,100,500})
        {
            var random=new Random(7);
            var sessions=new List<SessionCost>();
            var days=new List<UsageNumbers[]>();
            int branches=0;
            for(int d=1;d<=30;d++)
            {
                var start=1796083200000L+(d-1)*86400000L;
                var totals=new Totals[5];
                for(int i=0;i<count;i++)
                {
                    var at=start+random.Next(82000000);
                    var session=new SessionCost("Codex",$"2026-12-{d:D2}",i+1,at,start+86400000);
                    var model="model-"+i%5;
                    var t=totals[i%5]??=new();
                    int n=random.Next(1,6);
                    for(int b=1;b<=n;b++)
                    {
                        var input=random.Next(5000,90000);
                        var read=random.Next(input);
                        var tokens=new Tokens(input,read,0,random.Next(50,5000));
                        var cost=(2m*(input-read)+.2m*read+10m*tokens.Output)/1000000;
                        var duration=random.Next(2000,60000);
                        at+=random.Next(480001,750000);
                        session.IncludeFact(b,model,at,tokens,duration,null,null,null,cost,"USD");
                        t.Add(tokens,duration,"USD",cost);
                    }
                    branches+=session.Branches.Count;
                    sessions.Add(session);
                }
                days.Add(totals.Select((t,i)=>UsageNumbers.From("Codex","model-"+i,false,t) with
                {
                    Report=new("供应商","默认","USD",t.Total,t.Components,t.Rate,t.Tps,t.Total/t.Cost["USD"])
                }).ToArray());
            }
            var daily=JsonSerializer.SerializeToUtf8Bytes(days,compact);
            var extra=JsonSerializer.SerializeToUtf8Bytes(sessions,compact);
            var zipped=Size(extra);
            Console.WriteLine($"30 days, {sessions.Count} sessions, {branches} branches: daily {daily.Length} -> {Size(daily)} bytes, extra {extra.Length} -> {zipped} bytes");
            check(zipped>0 && zipped<extra.Length && sessions.Count==count*30,"synthetic session and branch compression measured");
        }
    }

    static void WalletSizes(Action<bool,string> check)
    {
        foreach(int count in new[]{10,100,500})
        foreach(int frequency in new[]{1,3})
        {
            var days=new List<CloudDay>();
            var month=new MonthPart(3,Ledger.Id(),Ledger.Id(),Ledger.Id(),Ledger.Id(),"2026-12",[]);
            string period=Ledger.Id();
            int latest=0,history=0;
            for(int d=1;d<=30;d++)
            for(int tick=1;tick<=frequency;tick++)
            {
                var day=$"2026-12-{d:D2}";
                int n=count*tick/frequency;
                var entries=Ledger.CompactPostings(Enumerable.Range(1,n).Select(i=>
                    new Movement(i.ToString(),"p",day,"本地消费",-i*.000123m,At:1796083200000L+i)));
                var cost=n*(n+1)*.000123m/2;
                if(entries is not [{At:0}] || entries[0].Amount!=-cost)throw new Exception("posting sum");
                var money=new DayMoney("USD",0,0,cost,0,0,0,0,[],null,0,0,"本地消费",false,cost,Entries:entries);
                if(tick>1)days.RemoveAt(days.Count-1);
                days.Add(new(month.WalletId,period,day,"localDay",d*frequency+tick,0,480,true,false,[],money));
                var bytes=ReportCompression.EncodePart(month with {Days=days.ToArray()});
                latest=bytes.Length;history+=latest;
                if(SyncFormat.Decode<MonthPart>(bytes).Days.Last().Money!.Spent!=cost)throw new Exception("wallet precision");
            }
            Console.WriteLine($"Wallet 30d x {count} x {frequency}: latest {latest}, cumulative {history} bytes");
            check(latest<8192 && history<frequency*200000,"compressed wallet totals bounded for "+count+" postings");
        }
    }
}
