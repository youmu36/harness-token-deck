using Microsoft.Data.Sqlite;
using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    void MigrateDiscovery()
    {
        Run(Upgrade106);
        foreach(var row in Rows("SELECT source,data FROM imports"))
        {
            var legacy=Unpack<LegacyJob>(row[1]);
            SaveBoundaries(legacy.Plan.Id,legacy.Files,start:legacy.Plan.Index);
            Run("UPDATE imports SET data=$0 WHERE source=$1",Pack(new ImportJob(legacy.Plan,legacy.Source,legacy.Cursor)),row[0]);
        }
        foreach(var row in StreamRows("SELECT source,path,data FROM checkpoints WHERE source!='Zcode'",default))
        {
            var stamp=Unpack<FileStamp>(row[2]);
            StoreStamp((string)row[0]!, (string)row[1]!,stamp);
        }
    }

    void MigrateWallets()
    {
        Run(Upgrade105);
        // Old remote receipts were counted separately and did not affect the local opening balance.
        foreach(var row in Rows("SELECT data FROM movements WHERE id LIKE 'remote:%'"))
        {
            var m=Unpack<Movement>(row[0]);
            if(m.Synced)continue;
            var w=WalletOf(m.Provider);
            Run("UPDATE wallets SET data=$0 WHERE id=$1",Pack(w with {Credit=w.Credit+m.Credit,Gift=w.Gift+m.Gift,Adjust=w.Adjust-m.Credit-m.Gift}),m.Provider);
        }
        Run("DELETE FROM movements WHERE id LIKE 'period:%'");
        foreach(var row in Rows("SELECT k,v FROM config WHERE k LIKE 'mark:%'"))
            if(Unpack<Marker>(row[1]).Kind=="观测偏差")
            {
                Run("DELETE FROM remote_reports WHERE id=$0",((string)row[0]!)[5..]);
                Run("DELETE FROM config WHERE k=$0",row[0]);
            }
        // No legacy category for a residual balance fluctuation survives on the statement.
        foreach(var row in Rows("SELECT data FROM remote_reports"))
        {
            var e=Unpack<Evidence>(row[0]);
            if(e.Kind!="静默汇总")continue;
            if(e.Debit>0)Run("UPDATE remote_reports SET data=$0 WHERE id=$1",Pack(e with {Net=null}),e.Id);
            else if(e.Debit!=null || e.Net is not <0)Run("DELETE FROM remote_reports WHERE id=$0",e.Id);
        }
    }

    void MigrateReports()
    {
        Run(Upgrade104);
        // Retain all raw endpoints. Surface old baselines and classified receipts separately.
        foreach(var row in StreamRows("SELECT data FROM evidence ORDER BY rowid",default))
        {
            var e=Unpack<Evidence>(row[0]);
            if(e.Net is >0 and <1 && MarkOf(e.Id) is { Kind:"充值",Paid:null,Note:null,Link:null } &&
                One("SELECT data FROM movements WHERE id=$0","remote:"+e.Id) is string json &&
                Unpack<Movement>(json) is { Kind:"远程充值",Paid:null,Note:null } m && m.Credit==e.Net)
                Put("small:"+e.Id,e.Provider);
            if(e.From==e.At || e.Net>0)
                ReportObservation(e,e.From==e.At?"初始基线":"历史净增加");
        }
        foreach(var row in StreamRows("SELECT id,data FROM versions ORDER BY rowid",default))
            Run("INSERT INTO price_history(version,group_id) VALUES($0,$1)",row[0],Unpack<Edition>(row[1]).GroupId);
        foreach(var source in All.Where(s=>s.Version!=null))
        {
            var v=Version(source.Version!);
            var latest=LatestId(v.GroupId);
            if(latest!=null && latest!=v.Id) SelectVersion(source,latest,Now);
        }
        foreach(var row in Rows("SELECT k,v FROM config WHERE k LIKE 'ratio:%'"))
            if(Unpack<FactorLink>(row[1]).Binding=="public") Run("DELETE FROM config WHERE k=$0",row[0]);
    }

    void MigrateGroups()
    {
        Run(Upgrade103);
        foreach (var family in Editions().GroupBy(e => (e.Provider, e.Group)))
        {
            var group = new PriceGroup(Id(), family.Key.Provider, family.Key.Group);
            SaveGroup(group);
            foreach (var v in family) Run("UPDATE versions SET data=$0 WHERE id=$1", Pack(v with { GroupId=group.Id,ProviderName=Find<Provider>("providers",v.Provider).Name }), v.Id);
        }
        foreach (var row in Rows("SELECT v FROM config WHERE k LIKE 'actual:%'"))
            StoreActual(Unpack<Reconciliation>(row[0]));
        Run("DELETE FROM config WHERE k LIKE 'actual:%'");
    }

    void MigrateBuckets()
    {
        long cursor = 0;
        while (true)
        {
            var rows = Rows("SELECT rowid,day,hour,source,model,version,history,data FROM buckets WHERE rowid>$0 ORDER BY rowid LIMIT 256", cursor);
            if (rows.Count == 0) return;
            foreach (var r in rows)
            {
                cursor = (long)r[0]!;
                var t = Unpack<Totals>(r[7]);
                if (t.Unknown == t.Count) t.Cost.Clear();
                else if (t.Unknown == 0) t.Priced = Unpack<Totals>(r[7]);
                else
                {
                    // A compressed mixed bucket cannot supply priced-only timings by inference.
                    var subset = new Totals();
                    foreach (var item in Rows("""
                        SELECT data FROM facts WHERE day=$0 AND source=$1 AND model=$2 AND version=$3
                        AND (branch IS NULL)=$4 AND amount IS NOT NULL
                        """, r[1], r[3], r[4], r[5], r[6]))
                    {
                        var f = Unpack<Fact>(item[0]);
                        if ((long)r[2]! == -1 || Local(f.U.At,f.Offset).Hour == (long)r[2]!) subset.Merge(Single(f));
                    }
                    if (subset.Count == t.Count - t.Unknown) t.Priced = subset;
                }
                Run("UPDATE buckets SET data=$0 WHERE rowid=$1",Pack(t),cursor);
            }
        }
    }
}
