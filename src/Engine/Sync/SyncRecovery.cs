using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    // Retain only dates that may need a deletion marker. Never export a private wallet's activity calendar.
    void StageExportDates(SyncIdentity owner,string commit)
    {
        Run("""
            INSERT OR IGNORE INTO sync_sent_day(space,wallet,day,commitId)
            SELECT d.space,d.wallet,p.day,$1 FROM sync_dirty d
            LEFT JOIN sync_link l USING(space,wallet)
            JOIN published p ON p.day BETWEEN d.month||'-01' AND d.month||'-31'
                AND (CASE WHEN d.wallet='usage' THEN p.provider<>'' ELSE p.provider=coalesce(l.provider,'') END) AND p.hour=-1
            WHERE d.space=$0 AND d.month<>'state' AND (l.provider IS NOT NULL OR d.wallet IN ('unassigned','usage'))
            UNION SELECT d.space,d.wallet,s.day,$1 FROM sync_dirty d JOIN speed_daily s
                ON s.day BETWEEN d.month||'-01' AND d.month||'-31' AND (s.provider<>'')=(d.wallet='usage')
            WHERE d.space=$0 AND d.wallet IN ('unassigned','usage')
            """,owner.Space,commit);
    }

    void ConfirmPublication(SyncManifest manifest,string json)
    {
        SaveHead(manifest,json);
        foreach(var link in SyncLinks().Where(l=>manifest.Wallets.Any(w=>w.WalletId==l.WalletId)))
            Put(PublisherKey(link.WalletId),link.LocalPeriod);
        Run("""
            UPDATE sync_identity SET sequence=$0,head=$1,lastSuccess=$2 WHERE space=$3;
            UPDATE sync_sent_day SET commitId=NULL WHERE space=$3 AND commitId=$1;
            """,manifest.Sequence,manifest.CommitId,Now,manifest.Space);
    }

    // A scope change discards all private payloads. An immutable manifest may already be visible
    // even when its create response never arrived, so remember just its random identifier.
    void RememberWithdrawnCommit()
    {
        if(One("SELECT commitId FROM sync_outbox WHERE space=$0",syncSpace) is string id)
        {
            RememberParts(id);
            Put("sync:withdrawn:"+syncSpace,id);
        }
    }
    internal string? WithdrawnCommit(SyncIdentity owner)
    {
        lock(gate)
        {
            RequireScope(owner);
            var value=One("SELECT v FROM config WHERE k=$0","sync:withdrawn:"+owner.Space);
            return value==null?null:Unpack<string>(value);
        }
    }
    internal SyncIdentity ReconcilePublication(SyncIdentity owner,string commit,SyncManifest? found)
    {
        var header=found==null?null:Pack(found);
        Write(()=>
        {
            Require(WithdrawnCommit(owner)==commit && SyncOwner().Sequence==owner.Sequence,"同步进度已改变，请重试");
            if(found!=null)
            {
                Require(found.Device==owner.Device && found.Lineage==owner.Lineage && found.Sequence==owner.Sequence+1 &&
                    found.CommitId==commit && found.Parent==owner.Head,"已撤销提交与本机世代不匹配");
                ConfirmPublication(found,header!);
            }
            else Run("DELETE FROM sync_sent_day WHERE space=$0 AND commitId=$1",owner.Space,commit);
            FinishParts(owner,commit,found!=null);
            Run("DELETE FROM config WHERE k=$0","sync:withdrawn:"+owner.Space);
        });
        return owner with {Head=found?.CommitId??owner.Head,Sequence=found?.Sequence??owner.Sequence};
    }
}
