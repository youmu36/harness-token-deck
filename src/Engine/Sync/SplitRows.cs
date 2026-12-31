using static Deck.Rules;
using static Deck.SyncFormat;
using System.Security.Cryptography;
using System.Text;

namespace Deck;

// At is the order completion time or the end of an accounting interval.
// Spend carries a wallet-scoped opaque request key, never a prompt, file or session ID.
public sealed record BookRow(string Id,long At,decimal Amount,long Revision,string Kind,
    string? Reference=null,long? From=null,decimal Gross=0,string? Owner=null,decimal? Balance=null,
    decimal? Paid=null,string? Unit=null,decimal Bonus=0,bool Shared=false);

internal static class SplitRows
{
    internal static string Key(params object?[] parts)=>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Ledger.Pack(parts))),0,16).ToLowerInvariant();

    internal static void Validate(BookPacket p,long now)
    {
        Require(p.Stream is "open" or "credit" or "spend" or "balance" && p.Rows is {Length:<=4000} &&
            p.Changes.Length==0 && p.Wallet.Cutoff>=0 && p.Wallet.Cutoff<=now+300000,"独立钱包版本不完整");
        Require(p.Stream=="open"?p.Sequence==1 && p.Targets.Length==2 && p.Rows!.Length==0:
            p.Targets.All(t=>t.Axis==p.Stream && t.Kind=="manual"),"操作与收支类型不符");
        Require(p.Stream=="balance"?p.Rows!.Length==0 && p.Wallet.Balance!=null:p.Wallet.Balance==null,
            "余额读数必须单独提交");
        Require(p.Rows!.All(r=>r!=null && r.At>p.Wallet.Cutoff && (r.From==null || p.Stream is "credit" or "spend")) &&
            p.Rows!.DistinctBy(r=>r.Id).Count()==p.Rows!.Length && p.Rows.All(r=>
            ValidId(r.Id) && r.At>0 && r.At<=now+300000 && r.Amount>=0 && r.Revision>=0 &&
            r.Gross>=0 && r.Bonus>=0 && r.Paid is not <0 && r.Unit is null or "USD" or "CNY" &&
            (r.Reference==null || r.Reference.Length is >0 and <=512 && !r.Reference.Any(char.IsControl)) &&
            (r.Owner==null || ValidAlias(r.Owner)) &&
            (r.From==null ? p.Stream=="credit" && r.Kind is "fund" or "order" ||
                p.Stream=="spend" && r.Kind=="usage":
                r.From>=0 && r.From<r.At && r.Gross>0 && r.Kind is
                "pending" or "local" or "other" or "known" or "gift" or "refund" or "adjust" or "matched") &&
            (r.Kind is "local" or "other" ? r.Amount<=r.Gross : r.From==null || r.Amount==0)),
            "收支数据或核对范围无效");
    }

    internal static IEnumerable<BookChange> Diary(BookPacket[] packets)
    {
        foreach(var axis in new[]{"credit","spend"})
            foreach(var row in Project(packets,axis))
                if(row.Amount!=0)yield return new(row.Id,axis,row.Amount,row.At,0,row.Kind);
    }

    internal static BookRow[] Project(IEnumerable<BookPacket> packets,string axis)=>
        Resolve(packets.Where(p=>p.Stream==axis).SelectMany(p=>p.Rows!));

    // Revisions are absolute replacements. Compare the same business identity across
    // device lineages before computing a day or a total, including when offline.
    internal static BookRow[] Resolve(IEnumerable<BookRow> input)
    {
        var rows=new List<BookRow>();
        foreach(var group in input.GroupBy(r=>r.Id))
        {
            if(group.Count()==1){rows.Add(group.First());continue;}
            var revision=group.Max(r=>r.Revision);
            var heads=group.Where(r=>r.Revision==revision).OrderBy(r=>r.At)
                .ThenBy(r=>r.Owner,StringComparer.Ordinal).ThenBy(Ledger.Pack,StringComparer.Ordinal).ToArray();
            var first=heads[0];
            if(heads.Any(r=>r.Amount!=first.Amount || r.Kind!=first.Kind ||
                r.From!=null && r.Owner!=first.Owner && first.Kind is "local" or "other"))
            {
                var previous=group.Where(r=>r.Revision<revision).GroupBy(r=>r.Revision)
                    .OrderByDescending(g=>g.Key).FirstOrDefault(g=>g.Select(r=>r.Amount).Distinct().Count()==1)?.First();
                first=first with {Kind="conflict",Amount=previous?.Amount??0,Gross=Math.Max(first.Gross,heads.Max(x=>x.Amount))};
            }
            rows.Add(first);
        }
        var actual=rows.Where(r=>r.From==null).OrderBy(r=>r.At).ToArray();
        var result=new List<BookRow>(actual);
        // Multiple monitors may sample the same account a few seconds apart.
        // Distinct non-overlapping windows, even of equal value, are separate.
        var windows=new List<BookRow>();
        var matches=new Dictionary<(decimal? Balance,decimal Gross),List<int>>();
        foreach(var candidate in rows.Where(r=>r.From!=null).OrderByDescending(r=>r.Revision)
            .ThenBy(r=>r.Id,StringComparer.Ordinal))
        {
            var key=(candidate.Balance,candidate.Gross);
            if(!matches.TryGetValue(key,out var indices))matches[key]=indices=[];
            int i=candidate.Balance==null?-1:indices.FirstOrDefault(index=>
                windows[index].From<candidate.At && candidate.From<windows[index].At,-1);
            if(i<0){indices.Add(windows.Count);windows.Add(candidate);}
            else if(windows[i].Revision==candidate.Revision && candidate.Revision>0 &&
                (windows[i].Kind!=candidate.Kind || windows[i].Amount!=candidate.Amount))
                windows[i]=windows[i] with {Kind="conflict",Amount=0};
        }
        // Prefix totals let late local samples reconcile old checks without a full scan
        // of the entire usage history for each observation.
        if(windows.Count==0)return actual;
        var prefix=new decimal[actual.Length+1];
        for(int i=0;i<actual.Length;i++)prefix[i+1]=prefix[i]+actual[i].Amount+actual[i].Bonus;
        decimal Through(long at)
        {
            int lo=0,hi=actual.Length;
            while(lo<hi)
            {
                var mid=(lo+hi)/2;
                if(actual[mid].At<=at)lo=mid+1;
                else hi=mid;
            }
            return prefix[lo];
        }
        foreach(var check in windows)
        {
            var accounted=Through(check.At)-Through(check.From!.Value);
            var left=Math.Max(0,check.Gross-accounted);
            if(left==0 && check.Kind!="conflict")continue;
            result.Add(check with {Amount=Math.Min(check.Amount,left),Gross=left});
        }
        return result.ToArray();
    }
}
