using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    internal long? DetailWindow(Binding b,Reading next,bool manual)
    {
        lock(gate)
        {
            if(b.Last is not {} old || b.Kind is not ("New API" or "sub2api 账户") ||
                old.Scale!=next.Scale || next.Used<old.Used || next.Recharged<old.Recharged || next.At<=old.At)return null;
            var change=next.Balance-old.Balance;
            var debit=next.Used-old.Used;
            if(!manual && !(next.Recharged>old.Recharged) && change+(debit??0)<=0 &&
                (debit!=null || IntervalSpend(b.Provider,old.At,next.At) is not >0))return null;
            return Math.Max(b.DetailSince??old.At,manual?Math.Min(old.At,Midnight(DayAgo(6))):old.At-600000);
        }
    }

    // This is called inside the observation transaction. A failed lookup never invalidates the balance.
    bool MergeDeposits(Binding b,Reading next,ReceiptBatch batch,Evidence edge,ref RemotePeriod period)
    {
        var account=b.Kind=="New API"?b.User:next.AccountId?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Require(account!=null && batch.Account==account && b.Kind is "New API" or "sub2api 账户");
        var first=b.DetailSince??edge.From;
        var site=b.Address;
        var due=batch.Items.Where(i=>i.At>edge.From && i.At<=edge.At && !i.Review).ToArray();
        // A single hand entry may represent several orders, and vice versa.
        var manual=Rows("SELECT data FROM movements WHERE provider=$0 AND day BETWEEN $1 AND $2",edge.Provider,
            Day(edge.From,Settings.Offset),edge.Day).Select(r=>Unpack<Movement>(r[0]))
            .Where(m=>m.Kind=="入账" && m.At>=edge.From && m.At<=edge.At && One("SELECT 1 FROM config WHERE k=$0","link:"+m.Id)==null).ToArray();
        var combined=manual.Length>0 && due.Length>0 && manual.Sum(m=>m.Amount)==due.Sum(i=>i.Amount);
        // A site can temporarily return only one of the two lists. If the matching id
        // cannot be retrieved later, a nearby credit in the other list is a review candidate.
        bool PossibleDuplicate(Deposit item)
        {
            if(b.Kind!="sub2api 账户" || item.OtherReference!=null || item.Review)return false;
            var other=item.Reference.StartsWith("order:",StringComparison.Ordinal)?"redeem:%":"order:%";
            var near=StreamRows("""
                SELECT r.data FROM remote_days d JOIN remote_reports r USING(id)
                WHERE d.provider=$0 AND d.day BETWEEN $1 AND $2 AND EXISTS(
                    SELECT 1 FROM receipt_sources s WHERE s.report=d.id AND s.site=$3 AND s.account=$4 AND s.unit=$5
                    AND s.reference LIKE $6) AND (SELECT count(*) FROM receipt_sources s WHERE s.report=d.id)=1
                """,default,b.Provider,Day(item.At-120000,Settings.Offset),Day(item.At+120000,Settings.Offset),site,account,b.Currency,other);
            return near.Select(r=>Unpack<Evidence>(r[0])).Any(e=>Math.Abs(e.At-item.At)<=120000 &&
                (e.VerifiedAmount??e.Original??e.Net)==item.Amount);
        }
        var references=new HashSet<string>();
        var fresh=new List<Deposit>();
        bool covers=false;
        foreach(var item in batch.Items.OrderBy(d=>d.At))
        {
            if(item.At<=first || item.At>next.At || item.Amount<=0)continue;
            if(item.At>edge.From)covers=true;
            var ids=new[]{item.Reference,item.OtherReference}.OfType<string>().ToArray();
            if(ids.Any(id=>!references.Add(id)))continue;
            var existing=ids.Select(id=>One("SELECT report FROM receipt_sources WHERE site=$0 AND account=$1 AND unit=$2 AND reference=$3",
                site,account,b.Currency,id) as string).FirstOrDefault(x=>x!=null);
            if(existing!=null)
            {
                var added=false;
                foreach(var id in ids)added|=Run("INSERT OR IGNORE INTO receipt_sources VALUES($0,$1,$2,$3,$4)",site,account,b.Currency,id,existing)>0;
                // If a second page supplies the matching order, enrich only a still automatic redemption.
                if(added && !item.Review && item.OtherReference!=null && item.Reference.StartsWith("order:",StringComparison.Ordinal)
                    && Receipt(existing) is {Revision:0} old && old.Provider==b.Provider && old.Net==item.Amount &&
                    MarkOf(existing) is {Kind:"充值",Paid:null,Note:null,Link:null})
                {
                    var updated=old with {Proof=item.Proof,VerifiedAmount=item.Amount,Revision=1};
                    Run("UPDATE remote_reports SET data=$0 WHERE id=$1",Pack(updated),existing);
                    Classify(updated,DepositMark(item));
                }
                continue;
            }
            fresh.Add(PossibleDuplicate(item)?item with {Review=true,Proof=item.Proof+" · 同额订单或兑换待核对"}:item);
        }
        if(fresh.Count==0)return covers;
        var past=fresh.Where(x=>x.At<=edge.From).ToArray();
        var inferred=past.Length==0?[]:StreamRows("""
            SELECT r.data FROM remote_days d JOIN remote_reports r USING(id)
            WHERE d.provider=$0 AND d.day BETWEEN $1 AND $2
            AND NOT EXISTS(SELECT 1 FROM receipt_sources s WHERE s.report=d.id)
            """,default,b.Provider,Day(past.Min(x=>x.At),Settings.Offset),edge.Day).Select(r=>Unpack<Evidence>(r[0]))
            .Where(r=>r.Binding==b.Id && r.Kind=="远程到账" && r.VerifiedAmount==null).ToArray();
        var handled=new HashSet<string>();
        void Remember(Deposit item,string report)
        {
            foreach(var id in new[]{item.Reference,item.OtherReference}.OfType<string>())
                Run("INSERT INTO receipt_sources VALUES($0,$1,$2,$3,$4)",site,account,b.Currency,id,report);
        }
        // Split only a previously automatic aggregate, and only if its entire interval reconciles.
        foreach(var previous in inferred)
        {
            var matches=past.Where(d=>d.At>previous.From && d.At<=previous.At).ToArray();
            if(matches.Length==0 || matches.Any(d=>d.Review || handled.Contains(d.Reference)) ||
                matches.Sum(d=>d.Amount)!=previous.Net && matches.Sum(d=>d.Amount)!=previous.Candidate)continue;
            if(matches.Length==1 && (previous.Revision>0 || MarkOf(previous.Id)?.Kind is null or "关联"))
            {
                var item=matches[0];
                var updated=previous with {Proof=item.Proof+" · 已匹配原记录",VerifiedAmount=item.Amount,Revision=previous.Revision+1};
                Run("UPDATE remote_reports SET data=$0 WHERE id=$1",Pack(updated),previous.Id);
                Remember(item,previous.Id);
                handled.Add(item.Reference);
                continue;
            }
            if(previous.Revision!=0 || MarkOf(previous.Id) is not {Kind:"充值",Paid:null,Note:null,Link:null} ||
                One("SELECT data FROM movements WHERE id=$0","remote:"+previous.Id) is not string raw)continue;
            RemoveReceipt(Unpack<Movement>(raw));
            Run("DELETE FROM movements WHERE id=$0","remote:"+previous.Id);
            Run("DELETE FROM remote_reports WHERE id=$0",previous.Id);
            Run("DELETE FROM config WHERE k=$0","mark:"+previous.Id);
            if(previous.At>period.From)
            {
                var diff=matches.Sum(d=>d.Amount)-previous.Net!.Value;
                period=period with {Receipts=period.Receipts+diff,Rounding=period.Rounding+diff};
            }
            foreach(var d in matches)
            {
                AddDeposit(previous,d,false,Remember);
                handled.Add(d.Reference);
            }
        }
        foreach(var d in fresh)
        {
            if(handled.Contains(d.Reference))continue;
            var late=d.At<=edge.From;
            AddDeposit(edge,d,late,Remember,combined);
            if(!late && !d.Review)period=period with {Receipts=period.Receipts+d.Amount};
        }
        return covers;
    }

    static Marker DepositMark(Deposit item)=>new(item.Bonus==0?"充值":item.Bonus==item.Amount?"赠送":"混合",
        item.Amount-item.Bonus,item.Paid,item.Unit);

    void AddDeposit(Evidence edge,Deposit item,bool late,Action<Deposit,string> remember,bool review=false)
    {
        var receipt=edge with
        {
            Id=Id(),Day=Day(item.At,Settings.Offset),At=item.At,ObservedAt=edge.At,
            From=late?Math.Max(0,item.At-300000):edge.From,Net=item.Amount,Candidate=null,Debit=null,LocalEstimate=null,
            Proof=item.Proof+(late?" · 迟到待核对":""),VerifiedAmount=item.Review?null:item.Amount,PaymentUnknown=true
        };
        var candidates=Candidates(receipt);
        if(late || review || item.Review || candidates.Length>0)Put("pending:"+receipt.Id,edge.Provider);
        else Classify(receipt,DepositMark(item));
        ReportObservation(receipt,"远程到账");
        remember(item,receipt.Id);
    }
}
