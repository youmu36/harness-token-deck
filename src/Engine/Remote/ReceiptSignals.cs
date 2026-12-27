using static Deck.Rules;

namespace Deck;

public record ReceiptRun(string Id,string Period,Binding Binding,Reading Through,long From,string Mode);
public record ReceiptStatus(string State,string? Issue,long Through,int Count);

public sealed partial class Ledger
{
    bool SignalReceipt(WalletPeriod state,Binding b,Evidence receipt,decimal gross)
    {
        var supported=b.Kind=="New API" || b.Kind=="sub2api 账户" && state.Data.Last?.AccountId!=null;
        var run=One("SELECT id FROM receipt_run WHERE period=$0 AND binding=$1 AND state='queued'",state.Id,b.Id) as string;
        if(run==null)
        {
            run=Id();
            Run("""
                INSERT INTO receipt_run VALUES($0,$1,$2,$3,$4,'recent',$5,$6,$7,$8,NULL,$9)
                """,run,b.Provider,state.Id,state.Account,b.Id,supported?"queued":"review",Now+30000,
                receipt.From,receipt.At,supported?null:"该授权仅支持余额，请手动核对到账");
        }
        else Run("UPDATE receipt_run SET through=$0 WHERE id=$1",receipt.At,run);
        Run("INSERT INTO receipt_signal VALUES($0,$1,$2,$3,$4)",state.Id,state.ReadingRevision+1,receipt.Id,run,AmountText(gross));
        return supported;
    }

    public ReceiptStatus? RecentStatus(string provider)
    {
        lock(gate)
        {
            var row=Rows("""
                SELECT r.state,r.issue,r.through,(SELECT count(*) FROM receipt_signal WHERE attempt=r.id)
                FROM receipt_run r JOIN wallet_state s ON s.activePeriod=r.period
                WHERE s.provider=$0 ORDER BY r.rowid DESC LIMIT 1
                """,provider).FirstOrDefault();
            return row==null?null:new((string)row[0]!, (string?)row[1],(long)row[2]!, (int)(long)row[3]!);
        }
    }

    public void ReviewRecent(string provider)
    {
        Write(()=>
        {
            var state=Period(provider);
            var b=Remote(provider)??throw new InvalidDataException("请先登录此钱包");
            Require(state.Remote && b.Last!=null && b.Kind is "New API" or "sub2api 账户","当前授权仅支持余额，请直接核对到账分类");
            Require(One("SELECT 1 FROM receipt_run WHERE account=$0 AND state='running'",state.Account)==null,"正在核对到账");
            if(Run("UPDATE receipt_run SET due=$0,mode='manual' WHERE period=$1 AND state='queued'",Now,state.Id)>0)return;
            Run("""
                INSERT INTO receipt_run VALUES($0,$1,$2,$3,$4,'manual','queued',$5,$6,$7,NULL,NULL)
                """,Id(),provider,state.Id,state.Account,b.Id,Now,Math.Max(state.Start,Now-7*86400000L),b.Last!.At);
        });
        ReceiptsQueued?.Invoke();
    }

    internal long? NextReceipt()
    {
        lock(gate)return (long?)One("SELECT min(due) FROM receipt_run WHERE state='queued'");
    }
    internal ReceiptRun? ClaimReceipt()
    {
        ReceiptRun? run=null;
        Write(()=>
        {
            var row=Rows("""
                SELECT id,period,provider,binding,firstAt,through,mode FROM receipt_run
                WHERE state='queued' AND due<=$0 ORDER BY due,rowid LIMIT 1
                """,Now).FirstOrDefault();
            if(row==null)return;
            var b=Remote((string)row[2]!);
            var p=Period((string)row[2]!);
            if(b?.Last==null || b.Id!=(string)row[3]! || p.Id!=(string)row[1]!)
            {
                Run("UPDATE receipt_run SET state='superseded' WHERE id=$0",row[0]);return;
            }
            Run("UPDATE receipt_run SET state='running',started=$0 WHERE id=$1",Now,row[0]);
            run=new((string)row[0]!,p.Id,b,b.Last with {At=(long)row[5]!},
                Math.Max(p.Start,(long)row[4]!-600000L),(string)row[6]!);
        });
        return run;
    }

    internal bool ReceiptCurrent(ReceiptRun run)
    {
        lock(gate)return Remote(run.Binding.Provider)?.Id==run.Binding.Id &&
            One("SELECT 1 FROM receipt_run WHERE id=$0 AND state='running' AND period=$1",run.Id,run.Period)!=null;
    }
    internal void FinishReceipt(ReceiptRun run,ReceiptBatch? batch,string? issue=null)=>Write(()=>
    {
        if(!ReceiptCurrent(run))return;
        var applied=batch!=null && ApplyReceiptBatch(run,batch);
        var message=applied?null:issue??"暂未找到完整凭据，请手动核对到账";
        Run("UPDATE receipt_run SET state=$0,issue=$1 WHERE id=$2",applied?"applied":"review",message,run.Id);
        var b=Remote(run.Binding.Provider)!;
        Put("binding:"+b.Provider,b with {DetailState=message??"已核对近期到账"});
    });
}
