using static Deck.Rules;
using static Deck.SyncFormat;
using System.Globalization;
using System.Security.Cryptography;

namespace Deck;

public sealed record CloudAction(string Category,string Operation,string? Month);
public sealed record ActionPreview(string Id,string Device,long Sequence,long Expires,CloudAction Action,int Files);
public sealed record OrphanPart(string Path,string Digest);
public interface IPartCleanup
{
    Task DeleteOrphanAsync(OrphanPart part,CancellationToken ct);
}

public sealed partial class Ledger
{
    sealed record Maintenance(ActionPreview View,string State,OrphanPart[] Files);
    Maintenance? maintenance;
    string WithdrawKey(string category,string month)=>$"sync:stop:{syncSpace}:{category}:{month}";
    bool WithdrawnMonth(string category,string month)=>One("SELECT 1 FROM config WHERE k=$0",WithdrawKey(category,month))!=null;
    internal static string Digest(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));

    void RememberParts(string commit)
    {
        var owner=SyncOwner();
        var parts=Rows("SELECT name,data FROM sync_part WHERE space=$0",owner.Space)
            .Where(r=>((string)r[0]!).EndsWith("-"+commit+".json",StringComparison.Ordinal))
            .Select(r=>new OrphanPart((string)r[0]!,Digest((byte[])r[1]!))).ToArray();
        if(parts.Length>0)Put($"sync:unconfirmed:{owner.Space}:{commit}",parts);
    }
    void FinishParts(SyncIdentity owner,string commit,bool published)
    {
        var key=$"sync:unconfirmed:{owner.Space}:{commit}";
        if(!published && One("SELECT v FROM config WHERE k=$0",key) is string json)
            foreach(var part in Unpack<OrphanPart[]>(json))Put($"sync:orphan:{owner.Space}:{part.Path}",new Abandoned(owner.Sequence+1,part));
        Run("DELETE FROM config WHERE k=$0",key);
    }
    sealed record Abandoned(long Sequence,OrphanPart Part);
    OrphanPart[] Orphans(SyncIdentity owner)=>Rows("SELECT v FROM config WHERE k LIKE $0","sync:orphan:"+owner.Space+":%")
        .Select(r=>Unpack<Abandoned>(r[0])).Where(a=>a.Sequence<=owner.Sequence).Select(a=>a.Part).Where(p=>p.Path.StartsWith($"parts/{owner.Device}/{owner.Lineage}/",StringComparison.Ordinal))
        .OrderBy(p=>p.Path,StringComparer.Ordinal).ToArray();
    internal void Cleaned(SyncIdentity owner,OrphanPart part)=>Write(()=>
    {
        RequireScope(owner);
        Run("DELETE FROM config WHERE k=$0",$"sync:orphan:{owner.Space}:{part.Path}");
    });

    public ActionPreview PreviewAction(CloudAction action)
    {
        lock(gate)
        {
            var owner=SyncOwner();
            Require(Outbox(owner)==null && WithdrawnCommit(owner)==null,"请先核对在途提交并完成合并");
            var prior=LastHead(owner,owner.Device,owner.Lineage);
            var (category,operation,month)=action;
            var files=Orphans(owner);
            if(operation=="clean")
                Require(category=="parts" && files.Length>0,"没有可安全删除的孤立分片。历史清单、钱包版本和仍有引用的文件已保留");
            else
            {
                Require(operation is "replace" or "withdraw","不支持此项操作");
                if(category=="prices")
                    Require(owner.Settings.Pricing && prior?.Pricing!=null,"请先核对计价授权和已发布版本");
                else
                {
                    Require((category=="usage" && owner.Settings.DailyUsage || category=="unassigned" && owner.Settings.Unassigned) &&
                        month?.Length==7 && DateOnly.TryParseExact(month+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _)
                        && prior?.Files.Any(f=>f.WalletId==category && f.Month==month)==true,"请选取已授权且发布过的月份");
                }
            }
            var view=new ActionPreview(Id(),owner.Device,owner.Sequence,Now+300000,action,operation=="clean"?files.Length:0);
            maintenance=new(view,PlanStamp("reports"),files);
            return view;
        }
    }

    internal (SyncIdentity Owner,CloudAction Action,OrphanPart[] Files) StartAction(SyncIdentity owner,string id)
    {
        lock(gate)
        {
            RequireScope(owner);
            var draft=maintenance??throw new InvalidDataException(StaleWallet);
            var view=draft.View;
            Require(view.Id==id && view.Expires>Now && view.Sequence==owner.Sequence && draft.State==PlanStamp("reports") &&
                Outbox(owner)==null && WithdrawnCommit(owner)==null,StaleWallet);
            var action=view.Action;
            if(action.Operation!="clean")Write(()=>
            {
                ClearScope();
                if(action.Category=="prices")
                {
                    if(action.Operation=="withdraw")
                        Run("UPDATE sync_identity SET settings=$0 WHERE space=$1",Pack(owner.Settings with {Pricing=false}),owner.Space);
                    MarkSync("prices","state");
                }
                else
                {
                    var key=WithdrawKey(action.Category,action.Month!);
                    if(action.Operation=="withdraw")Put(key,owner.Sequence+1);
                    else Run("DELETE FROM config WHERE k=$0",key);
                    MarkSync(action.Category,action.Month!);
                }
                Put("sync:action:"+owner.Space,view);
            });
            maintenance=null;
            return (SyncOwner(),action,draft.Files);
        }
    }
}

public sealed partial class SyncCoordinator
{
    async Task<int> CleanupParts(SyncIdentity owner,OrphanPart[] parts,CancellationToken ct)
    {
        var cleaner=store as IPartCleanup??throw new InvalidDataException("此传输方式暂不支持安全清理");
        int removed=0;
        foreach(var part in parts)
        {
            ct.ThrowIfCancellationRequested();
            ledger.RequireScope(owner);
            var path=part.Path;
            Require(path.StartsWith($"parts/{owner.Device}/{owner.Lineage}/",StringComparison.Ordinal) &&
                path.EndsWith(".json",StringComparison.Ordinal) && ValidId(path[^37..^5]),"无法确认文件来源");
            var id=path[^37..^5];
            var head=ledger.LastHead(owner,owner.Device,owner.Lineage);
            Require(head!=null && head.Files.All(f=>f.Path!=path) && head.Pricing?.Id!=id &&
                !await Published(owner,id,ct),"仍有清单依赖分片，已停止清理");
            try{await cleaner.DeleteOrphanAsync(part,ct);}
            catch(FileNotFoundException){ }
            catch(DirectoryNotFoundException){ }
            ledger.Cleaned(owner,part);
            removed++;
        }
        return removed;
    }

    async Task<bool> Published(SyncIdentity owner,string id,CancellationToken ct)
    {
        string? cursor=null;
        var seen=new HashSet<string>();
        do
        {
            var page=await store.ListAsync("commits",cursor,ct);
            foreach(var item in page.Items)
            {
                var name=SyncValidation.ParseName(item.Name);
                if(name.Device==owner.Device && name.Lineage==owner.Lineage && name.Id==id)return true;
            }
            cursor=page.Continuation;
            Require(cursor==null || seen.Count<2000 && seen.Add(cursor),"分页异常");
        }while(cursor!=null);
        return false;
    }
}
