using Deck;
using System.Globalization;
using System.Text.Json;

static class WalletCases
{
    public static (JsonElement Input,JsonElement Expected) Case(string id)
    {
        using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"fixtures","wallet-sync","cases.json")));
        var item=doc.RootElement.GetProperty("cases").EnumerateArray().Single(x=>x.GetProperty("id").GetString()==id);
        return (item.GetProperty("input").Clone(),item.GetProperty("expected").Clone());
    }
    public static decimal Money(this JsonElement row,string name)=>decimal.Parse(row.GetProperty(name).GetString()!,CultureInfo.InvariantCulture);
    public static long Number(this JsonElement row,string name)=>row.GetProperty(name).GetInt64();
    public static WalletCandidate Stage(this Ledger db,string provider,decimal balance=80,decimal? used=0,string user="42")=>
        db.StageWallet(db.PrepareBinding(provider,"New API","https://example.invalid",user),new(db.Now,balance,used,500000));
    public static WalletCommit Upgrade(this Ledger db,string provider,decimal balance=80,decimal? used=0,string user="42",decimal? credit=null,decimal? spend=null)
    {
        var c=db.Stage(provider,balance,used,user);
        HistoryInput Choice(decimal? value)=>value==null?new("skip"):new("manual",value);
        var draft=db.PreviewUpgrade(new(provider,c.Revision,c.CandidateId,Choice(credit),Choice(spend)));
        return db.ConfirmWallet(new(draft.PreviewId,Ledger.Id()));
    }
}
