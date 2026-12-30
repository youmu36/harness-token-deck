using static Deck.Rules;
using static Deck.SyncFormat;

namespace Deck;

public sealed partial class Ledger
{
    // Inactive ledgers have no sync timer, network work or per-fact bookkeeping.
    string? syncSpace;
    readonly Dictionary<string,(SyncLinkPreview View,long Scope,string Space,CloudWallet? Shared)> linkDrafts=[];
    internal SyncIdentity SyncOwner()
    {
        var row=Rows("""
            SELECT device,lineage,sequence,head,scope,settings,lastSuccess FROM sync_identity WHERE space=$0
            """,syncSpace).SingleOrDefault()??throw new InvalidDataException("尚未连接同步空间");
        return new(syncSpace!, (string)row[0]!, (string)row[1]!, (long)row[2]!, (string?)row[3],
            (long)row[4]!,Unpack<SyncSettings>(row[5]),(long)row[6]!);
    }
    public SyncIdentity? Identity {get{lock(gate)return syncSpace==null?null:SyncOwner();}}
    public SyncLink[] SyncLinks()
    {
        lock(gate)return syncSpace==null?[]:Rows("SELECT data FROM sync_link WHERE space=$0",syncSpace)
            .Select(r=>Unpack<SyncLink>(r[0])).ToArray();
    }
    SyncDevice[] Devices(SyncIdentity owner)=>Rows("""
            SELECT h.device,h.lineage,json_extract(h.manifest,'$.alias'),h.stamp,r.through FROM sync_heads h
            LEFT JOIN sync_retired r USING(space,device,lineage)
            WHERE h.space=$0 AND h.device<>$1 ORDER BY h.stamp DESC
            """,owner.Space,owner.Device)
            .Select(r=>new SyncDevice((string)r[0]!, (string)r[1]!,(string)r[2]!,(long)r[3]!,r[4]!=null,(string?)r[4])).ToArray();
    public object ReportDevices()
    {
        lock(gate)
        {
            var owner=Identity;
            return new {identity=owner==null?null:new {owner.Space,owner.LastSuccess},
                devices=owner==null?[]:Devices(owner)};
        }
    }
    public SyncPreferences SyncStatus()
    {
        lock(gate)
        {
            var owner=Identity;
            if(owner==null)return new(null,[],0,[],false);
            var devices=Devices(owner);
            return new(owner,SyncLinks(),(int)(long)One("SELECT count(*) FROM sync_dirty WHERE space=$0",syncSpace)!+SyncLinks().Count(PendingBook),devices,true);
        }
    }
    public SyncExclusion[] Exclusions()
    {
        lock(gate)return syncSpace==null?[]:Rows("SELECT device,lineage,source,first,last FROM sync_exclusion WHERE space=$0",syncSpace)
            .Select(r=>new SyncExclusion((string)r[0]!, (string)r[1]!, (string)r[2]!, (string)r[3]!, (string)r[4]!)).ToArray();
    }
    public void ConnectSync(string space,SyncSettings settings)
    {
        Require(settings.IntervalHours is 4 or 8 or 24,"请选择 4、8 或 24 小时");
        Require(ValidId(space) && ValidAlias(settings.Alias) && settings.Transport is "folder" or "graph" &&
            settings.Environment is "test" or "production","请填写设备别名并核对空间");
        lock(gate)
        {
            Write(()=>
            {
                Require(syncSpace==null,"请先断开上一个账户");
                if(One("SELECT settings FROM sync_identity WHERE space=$0",space) is string json)
                {
                    var prior=Unpack<SyncSettings>(json);
                    Require(prior.Environment==settings.Environment && prior.Transport==settings.Transport,
                        "另一环境或传输方式已使用同一空间标识，请检查同步目录");
                }
                Run("INSERT OR IGNORE INTO sync_identity VALUES($0,$1,$2,0,NULL,1,$3,0)",space,Id(),Id(),Pack(settings));
                Run("UPDATE sync_identity SET settings=$0 WHERE space=$1",Pack(settings),space);
                Put("active-sync",space);
                if(settings.Unassigned)MarkAll(UnassignedLink(),space);
                if(settings.DailyUsage)MarkAll(UsageLink(),space);
                if(settings.Pricing)Run("INSERT OR REPLACE INTO sync_dirty(space,wallet,month) VALUES($0,'prices','state')",space);
            });
            syncSpace=space;
        }
    }
    public void DisconnectSync()
    {
        lock(gate)
        {
            Write(()=>
            {
                foreach(var link in SyncLinks())PreserveRemote(link.Provider);
                ClearScope();
                Run("DELETE FROM config WHERE k='active-sync'");
                Run("DELETE FROM sync_link WHERE space=$0; DELETE FROM sync_dirty WHERE space=$0",syncSpace);
                if(syncSpace!=null)
                {
                    var settings=SyncOwner().Settings;
                    Run("UPDATE sync_identity SET settings=$0 WHERE space=$1",Pack(new SyncSettings(settings.Alias,Transport:settings.Transport,Environment:settings.Environment)),syncSpace);
                }
            });
            linkDrafts.Clear();balanceDrafts.Clear();
            syncSpace=null;
        }
    }

    // A quiet branch may still be waiting for the next settlement batch.
    public bool ReadyForPeriodicSync()
    {
        lock(gate)
        {
            if(One("SELECT 1 FROM branches WHERE last>$0 LIMIT 1",Now-480000)!=null)return false;
            foreach(var source in All.Where(s=>s.Reviewed && !s.Paused))
                if(source.Behind || One("""
                    SELECT 1 FROM facts WHERE source=$0 AND branch IS NOT NULL AND settled=0 AND amount IS NOT NULL
                    UNION ALL SELECT 1 FROM frozen_pending WHERE source=$0 LIMIT 1
                    """,source.Name)!=null)return false;
            return true;
        }
    }

    public void ChangeSync(SyncSettings next)
    {
        Write(()=>
        {
            var current=SyncOwner();
            Require(next.Environment==current.Settings.Environment && next.Transport==current.Settings.Transport,"请先断开再切换传输方式");
            Require(next.IntervalHours is 4 or 8 or 24,"请选择 4、8 或 24 小时");
            Require(ValidAlias(next.Alias),"设备别名限 1 至 48 字");
            if(current.Settings==next)return;
            Run("UPDATE sync_identity SET settings=$0 WHERE space=$1",Pack(next),syncSpace);
            var before=current.Settings;
            if(next.Alias==before.Alias && next.Models==before.Models && next.Unassigned==before.Unassigned &&
                next.MatchAccounts==before.MatchAccounts && next.DailyUsage==before.DailyUsage && next.ReportGroups==before.ReportGroups && next.Pricing==before.Pricing)return;
            ClearScope();
            if(next.Pricing!=before.Pricing)MarkSync("prices","state");
            if(next.DailyUsage && (!before.DailyUsage || next.Models!=before.Models || next.ReportGroups!=before.ReportGroups || next.Unassigned!=before.Unassigned))MarkAll(UsageLink());
            if(!next.DailyUsage)Run("DELETE FROM sync_dirty WHERE space=$0 AND wallet='usage'",syncSpace);
            if(next.Models!=current.Settings.Models)
                foreach(var link in SyncLinks().Where(l=>!l.Modern))MarkAll(link);
            if(next.Models!=current.Settings.Models && current.Settings.Unassigned && next.Unassigned)MarkAll(UnassignedLink());
            if(next.Unassigned!=current.Settings.Unassigned)
            {
                if(next.Unassigned)MarkAll(UnassignedLink());
                else Run("DELETE FROM sync_dirty WHERE space=$0 AND wallet='unassigned'",syncSpace);
            }
            MarkSync("","state");
        });
    }
    void ClearScope()
    {
        remoteViews.Clear();reportDays.Clear();
        balanceDrafts.Clear();priceDraft=null;
        RememberWithdrawnCommit();
        Run("""
            UPDATE sync_identity SET scope=scope+1 WHERE space=$0;
            DELETE FROM sync_part WHERE space=$0; DELETE FROM sync_outbox WHERE space=$0;
            DELETE FROM sync_inbox WHERE space=$0;
            """,syncSpace);
    }
    SyncLink UsageLink()=>new("","usage","all","","已归属用量","usage","",Settings.Offset);
    SyncLink UnassignedLink()=>new("","unassigned","all","","未归属","usage","",Settings.Offset);
    bool NeedsMappingReview(string wallet)=>One("SELECT 1 FROM config WHERE k=$0","sync:review:"+syncSpace+":"+wallet)!=null;
    void MarkSync(string wallet,string month)=>Run("INSERT OR REPLACE INTO sync_dirty(space,wallet,month) VALUES($0,$1,$2)",syncSpace,wallet,month);
    void MarkAll(SyncLink link,string? space=null)
    {
        space??=syncSpace;
        Run("""
            INSERT OR REPLACE INTO sync_dirty(space,wallet,month)
            SELECT $0,$1,month FROM (
                SELECT DISTINCT substr(day,1,7) AS month FROM published WHERE hour=-1
                    AND (CASE WHEN $1='usage' THEN provider<>'' ELSE provider=$2 END)
                UNION SELECT DISTINCT substr(day,1,7) FROM speed_daily WHERE $1 IN ('usage','unassigned') AND (provider<>'')=($1='usage')
                UNION SELECT DISTINCT substr(day,1,7) FROM wallet_day WHERE period=$3
                UNION SELECT DISTINCT substr(day,1,7) FROM wallet_entry WHERE period=$3 AND kind='movement'
                UNION SELECT DISTINCT substr(day,1,7) FROM sync_sent_day WHERE space=$0 AND wallet=$1)
            """,space,link.WalletId,link.Provider,link.LocalPeriod);
        Run("INSERT OR REPLACE INTO sync_dirty(space,wallet,month) VALUES($0,'','state')",space);
    }

    void SyncWalletChanged(string provider)
    {
        if(syncSpace!=null && One("SELECT 1 FROM sync_link WHERE space=$0 AND provider=$1 AND NOT coalesce(json_extract(data,'$.modern'),0)",syncSpace,provider)!=null)
            MarkSync("","state");
    }
    void SyncDayChanged(string period,string day)
    {
        remoteViews.Remove(period);
        if(syncSpace==null)return;
        Run("""
            INSERT OR REPLACE INTO sync_dirty(space,wallet,month)
            SELECT space,wallet,$2 FROM sync_link WHERE space=$0 AND localPeriod=$1 AND NOT coalesce(json_extract(data,'$.modern'),0)
            """,syncSpace,period,day[..7]);
    }
    void SyncPublication(string today,bool complete)
    {
        if(syncSpace==null)return;
        if(remoteViews.Count>0)
            foreach(var row in Rows("""
                SELECT l.localPeriod FROM sync_link l WHERE l.space=$0 AND
                    (EXISTS(SELECT 1 FROM staged s WHERE s.provider=l.provider AND s.hour=-1)
                    OR ($2 AND EXISTS(SELECT 1 FROM progress p JOIN published u USING(day)
                        WHERE u.provider=l.provider AND p.official=0 AND p.day<$1 AND u.hour=-1)))
                """,syncSpace,today,complete))remoteViews.Remove((string)row[0]!);
        Run("""
            INSERT OR REPLACE INTO sync_dirty(space,wallet,month)
            SELECT DISTINCT l.space,l.wallet,substr(s.day,1,7) FROM staged s JOIN sync_link l ON l.provider=s.provider
            WHERE s.hour=-1 AND l.space=$0 AND NOT coalesce(json_extract(l.data,'$.modern'),0)
            """,syncSpace);
        if(complete)Run("""
            INSERT OR REPLACE INTO sync_dirty(space,wallet,month)
            SELECT DISTINCT l.space,l.wallet,substr(p.day,1,7) FROM progress p JOIN published u USING(day)
            JOIN sync_link l ON l.provider=u.provider
            WHERE l.space=$0 AND NOT coalesce(json_extract(l.data,'$.modern'),0) AND p.official=0 AND p.day<$1 AND u.hour=-1
            """,syncSpace,today);
        var settings=SyncOwner().Settings;
        if(settings.DailyUsage || settings.Unassigned)Run("""
            INSERT OR REPLACE INTO sync_dirty(space,wallet,month)
            SELECT DISTINCT $0,CASE WHEN provider='' THEN 'unassigned' ELSE 'usage' END,substr(day,1,7)
            FROM (SELECT day,provider FROM speed_stage
                  UNION SELECT day,provider FROM speed_daily WHERE session IN (SELECT session FROM staged_sessions)
                  UNION SELECT s.day,s.provider FROM speed_daily s JOIN progress p USING(day) WHERE $3 AND p.official=0 AND s.day<$4)
            WHERE (provider='' AND $1) OR (provider<>'' AND $2)
            """,syncSpace,settings.Unassigned,settings.DailyUsage,complete,today);
        if(settings.DailyUsage && settings.Unassigned)Run("""
            INSERT OR REPLACE INTO sync_dirty(space,wallet,month)
            SELECT DISTINCT $0,'usage',substr(day,1,7)
            FROM (SELECT day FROM speed_stage WHERE provider=''
                  UNION SELECT day FROM speed_daily WHERE provider='' AND session IN (SELECT session FROM staged_sessions))
            """,syncSpace);
        if(settings.DailyUsage)Run("""
            INSERT OR REPLACE INTO sync_dirty(space,wallet,month)
            SELECT DISTINCT $0,'usage',substr(day,1,7) FROM staged WHERE provider<>'' AND hour=-1
            UNION SELECT DISTINCT $0,'usage',substr(p.day,1,7) FROM progress p JOIN published u USING(day)
            WHERE $2 AND p.official=0 AND p.day<$1 AND u.hour=-1 AND u.provider<>''
            """,syncSpace,today,complete);
        if(settings.Unassigned)Run("""
            INSERT OR REPLACE INTO sync_dirty(space,wallet,month)
            SELECT DISTINCT $0,'unassigned',substr(day,1,7) FROM staged WHERE provider='' AND hour=-1
            UNION SELECT DISTINCT $0,'unassigned',substr(p.day,1,7) FROM progress p JOIN published u USING(day)
            WHERE $2 AND p.official=0 AND p.day<$1 AND u.hour=-1 AND u.provider=''
            """,syncSpace,today,complete);
    }
}
