using static Deck.Rules;
using System.Globalization;
using System.Text.Json;

namespace Deck;

public sealed partial class Ledger
{
    Evidence Receipt(string id)
    {
        var e=Find<Evidence>("remote_reports",id);
        Require(e.Kind is "远程到账" or "历史净增加","只有到账记录可以分类");
        return e;
    }

    Marker? MarkOf(string id) => One("SELECT v FROM config WHERE k=$0","mark:"+id) is string data?Unpack<Marker>(data):null;
    public Funds[] Observations(string provider,int page=0,CancellationToken cancel=default)
    {
        lock(gate) return StreamRows("SELECT data FROM remote_reports WHERE provider=$0 ORDER BY rowid DESC LIMIT 100 OFFSET $1",cancel,provider,Math.Max(page,0)*100L).ToArray()
            .Select(r=>Unpack<Evidence>(r[0])).Select(e=>RemoteRow(e,MarkOf(e.Id),cancel)).ToArray();
    }
    Movement[] Candidates(Evidence e) => Rows("SELECT data FROM movements WHERE provider=$0 AND day BETWEEN $1 AND $2 ORDER BY rowid DESC",
        e.Provider,Day(e.From,Settings.Offset),Day(e.ObservedAt??e.At,Settings.Offset)).Select(row=>Unpack<Movement>(row[0]))
        .Where(m=>m.Kind=="入账" && m.Amount==e.Net && (m.At==0 || m.At>=e.From && m.At<=(e.ObservedAt??e.At)) &&
            One("SELECT 1 FROM config WHERE k=$0","link:"+m.Id)==null).ToArray();
    public object MarkDetail(string id)
    {
        lock(gate)
        {
            var observation=Receipt(id);
            var mark=MarkOf(id);
            Require(CurrentEntry("report",id,observation.Provider),"该期间已封存");
            var candidates=Period(observation.Provider).Remote?[]:Candidates(observation);
            if(mark?.Link is string linked)candidates=[Find<Movement>("movements",linked),..candidates];
            return new { observation,mark,candidates };
        }
    }
    public Funds[] PendingFunds(string provider,int page,CancellationToken cancel=default)
    {
        lock(gate) return StreamRows("""
            SELECT c.k FROM config c JOIN wallet_entry e ON e.kind='report' AND e.id=substr(c.k,9)
            JOIN wallet_state s ON s.activePeriod=e.period WHERE c.k LIKE 'pending:%' AND c.v=$0
            ORDER BY c.rowid DESC LIMIT 100 OFFSET $1
            """,cancel,Pack(provider),Math.Max(page,0)*100L).ToArray()
            .Select(r=>new Funds(Receipt(((string)r[0]!)[8..]),null)).ToArray();
    }
}
