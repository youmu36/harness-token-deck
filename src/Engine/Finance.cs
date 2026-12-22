using static Deck.Rules;
using System.Globalization;

namespace Deck;

public record ImportQuote(int Line,string Name,string Category,Quote? Quote,string? Error);
public record Provider(string Id, string Name, string Currency, string State="active", string? Website=null, string? Api=null);
public record Wallet(decimal Opening, decimal PastCredit, decimal PastSpent, decimal Credit = 0, decimal Gift = 0, decimal Spent = 0, decimal Adjust = 0, long Missing = 0, decimal SpendingCorrection = 0)
{
    public decimal TotalCredit => PastCredit + Credit;
    public decimal NetSpent => Spent + SpendingCorrection;
    public decimal TotalSpent => PastSpent + NetSpent;
    public decimal Balance => Opening + Credit + Gift - Spent + Adjust;
}
public record Movement(string Id, string Provider, string Day, string Kind, decimal Amount, decimal Credit = 0, decimal? Paid = null, string? Unit = null, string? Note = null, long At=0, decimal? Before=null, decimal? After=null, decimal? BalanceDelta=null,bool Synced=false,long Revision=0)
{
    public decimal Gift => Kind is "入账" or "远程赠送" or "远程混合" ? Amount - Credit : 0;
}
public record Edition(string Id, string Provider, string Group, int Number, long At, decimal Factor, Dictionary<string, Quote> Quotes, string GroupId="",string? ProviderName=null);
internal record Fact(string Source, Usage U, string Day, int Offset, long? Branch, string? Provider = null, string? Version = null,
    decimal? Amount = null, string? Currency = null, bool Settled = false, int Revision = 0, decimal[]? Parts = null,bool Classified=false);

public sealed partial class Ledger
{
    T Find<T>(string table, string id) => One($"SELECT data FROM {table} WHERE id=$0", id) is string data ? Unpack<T>(data) : throw new InvalidDataException("记录已失效");
    internal Wallet WalletOf(string id) => Find<Wallet>("wallets", id);
    void SaveWallet(string id, Wallet wallet) => Run("UPDATE wallets SET data=$0 WHERE id=$1", Pack(wallet), id);
    public void Category(string? old, string? name, int? order = null) => Write(() =>
    {
        Require(old != "待分组");
        if (old == null) Run("INSERT INTO categories VALUES($0,(SELECT count(*) FROM categories))", Name(name));
        else if (order != null)
        {
            var keys = Rows("SELECT name FROM categories ORDER BY position").Select(x => (string)x[0]!).ToList();
            Require(keys.Remove(old)); keys.Insert(Math.Clamp(order.Value, 1, keys.Count), old);
            for (int i = 0; i < keys.Count; i++) Run("UPDATE categories SET position=$0 WHERE name=$1", i, keys[i]);
        }
        else
        {
            if (name == null) Run("DELETE FROM categories WHERE name=$0", old);
            else Run("UPDATE categories SET name=$0 WHERE name=$1", Name(name), old);
            Run("UPDATE models SET category=$0 WHERE category=$1", name?.Trim() ?? "待分组", old);
        }
    });
    public void Model(string name, string category, Quote? quote) => Write(() =>
    {
        Require(One("SELECT 1 FROM categories WHERE name=$0", category) != null);
        quote?.Validate();
        Run("INSERT INTO models VALUES($0,$1,$2) ON CONFLICT(name) DO UPDATE SET category=excluded.category,quote=excluded.quote", One("SELECT name FROM models WHERE name=$0",name) as string??ModelId(name), category, quote == null ? null : Pack(quote));
    });
    public ImportQuote[] BatchQuotes(string text,bool confirm,string? destination=null,bool legacyOrder=false)
    {
        var lines=text.Split('\n');
        Require(lines.Length<=500 && text.Length<=50000,"每次最多 500 行、5 万字符");
        List<ImportQuote> rows=[];
        var names=new HashSet<string>();
        lock(gate)
        {
            Require(destination==null || One("SELECT 1 FROM categories WHERE name=$0",destination)!=null,"目标分组已变更");
            for(int i=0;i<lines.Length;i++)
            {
                if(string.IsNullOrWhiteSpace(lines[i])) continue;
                var cells=lines[i].Split([',','\t'],StringSplitOptions.TrimEntries);
                try
                {
                    Require(cells.Length==7,"应有 7 列");
                    string name=ModelId(cells[0]);
                    Require(names.Add(name),"批次内名称重复");
                    decimal? PriceAt(int col)=>cells[col]==""?null:decimal.Parse(cells[col],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture);
                    var prices=legacyOrder ? new Rates(PriceAt(3),PriceAt(4),PriceAt(5),PriceAt(6))
                        : new Rates(PriceAt(3),PriceAt(5),PriceAt(6)??0,PriceAt(4));
                    var quote=new Quote(cells[1]=="RMB"?"CNY":cells[1],int.Parse(cells[2],CultureInfo.InvariantCulture),prices);
                    quote.Validate();
                    var category=destination ?? One("SELECT category FROM models WHERE name=$0",name) as string ?? Group(name);
                    if(One("SELECT 1 FROM categories WHERE name=$0",category)==null) category="待分组";
                    rows.Add(new(i+1,name,category,quote,null));
                }
                catch(Exception e) when(e is InvalidDataException or FormatException or OverflowException)
                {
                    rows.Add(new(i+1,cells[0],"",null,e is InvalidDataException?e.Message:"数值格式无效"));
                }
            }
            if(confirm)
            {
                Require(rows.Count>0 && rows.All(x=>x.Error==null),"请先修正所有报价");
                Write(()=>
                {
                    foreach(var row in rows) Run("INSERT INTO models VALUES($0,$1,$2) ON CONFLICT(name) DO UPDATE SET category=excluded.category,quote=excluded.quote",row.Name,row.Category,Pack(row.Quote));
                });
            }
        }
        return rows.ToArray();
    }
    public void Create(Provider provider, decimal? opening = null, decimal credit = 0, decimal spent = 0) => Write(() =>
    {
        Require(credit >= 0 && spent >= 0 && Name(provider.Id) == provider.Id);
        var p = new Provider(provider.Id, Name(provider.Name), Currency(provider.Currency), Website:Address(provider.Website), Api:Address(provider.Api));
        if (Run("INSERT OR IGNORE INTO providers VALUES($0,$1)", p.Id, Pack(p)) == 0) { Require(Find<Provider>("providers", p.Id) == p); return; }
        Run("INSERT INTO wallets VALUES($0,$1)", p.Id, Pack(new Wallet(opening ?? credit - spent, credit, spent)));
    });
    public void Fund(string id, string provider, decimal credit, decimal gift, decimal? paid, string? unit, string? note = null,long? expected=null) => Write(() =>
    {
        var p = ActiveProvider(provider);
        Require(Name(id) == id && !id.StartsWith("remote:",StringComparison.Ordinal));
        Require(credit >= 0 && gift >= 0 && credit + gift > 0 && paid is not < 0 && (note?.Length ?? 0) <= 256);
        long stamp=Now,revision=0;
        string day = Day(stamp, Settings.Offset);
        var w = WalletOf(provider);
        if (One("SELECT data FROM movements WHERE id=$0", Name(id)) is string prior)
        {
            var old = Unpack<Movement>(prior);
            Require(old.Kind=="入账" && provider==old.Provider && (expected==null || old.Revision==expected),"记录已更新，请重新打开");
            Require(credit+gift==old.Amount || expected!=null && One("SELECT 1 FROM config WHERE k=$0","link:"+id)==null,"已关联的到账不能更改总额");
            revision=old.Revision+1;
            day = old.Day; stamp=old.At;
            w = w with { Credit = w.Credit - old.Credit, Gift = w.Gift - old.Amount + old.Credit };
        }
        else Require(expected==null,"原记录已不存在");
        var move = new Movement(id, provider, day, "入账", credit + gift, credit, credit == 0 ? null : paid,
            credit == 0 ? null : paid == null ? p.Currency : Currency(unit ?? p.Currency), note,stamp,Revision:revision);
        Move(move); SaveWallet(provider, w with { Credit = w.Credit + credit, Gift = w.Gift + gift });
    });
    public Movement Correct(string provider,string field,decimal expected,decimal target,bool linked,decimal expectedBalance,bool confirm,string? note)
    {
        Movement? result=null;
        Write(()=>
        {
            ActiveProvider(provider);
            var w=WalletOf(provider);
            var old=field switch
            {
                "累计消费"=>w.NetSpent,"历史消费"=>w.PastSpent,"消费总额"=>w.TotalSpent,
                "历史充值"=>w.PastCredit, _=>throw new InvalidDataException("请选择需更正的项目")
            };
            Require(old==expected && w.Balance==expectedBalance,"数据已变化，请重新预览");
            Require(target>=0 && target!=old && (note?.Length??0)<=256,"请填写不同的非负金额，备注不超过 256 字");
            decimal delta=target-old;
            decimal impact=linked ? field=="历史充值" ? delta : -delta : 0;
            var revised=field switch
            {
                "历史充值"=>w with { PastCredit=target },
                "历史消费"=>w with { PastSpent=target },
                "消费总额" when target<w.PastSpent=>w with { PastSpent=target,SpendingCorrection=-w.Spent },
                _=>w with { SpendingCorrection=w.SpendingCorrection+delta }
            };
            revised=revised with { Adjust=w.Adjust+impact };
            _=revised.Balance; _=revised.TotalSpent; _=revised.TotalCredit;
            result=new(Id(),provider,Day(Now,Settings.Offset),field+"更正",delta,Note:note,At:Now,Before:old,After:target,BalanceDelta:impact);
            if(confirm) { Move(result); SaveWallet(provider,revised); }
        });
        return result!;
    }
    void Move(Movement m)
    {
        var data=Pack(m);
        if(Run("UPDATE movements SET data=$0 WHERE id=$1 AND provider=$2 AND day=$3",data,m.Id,m.Provider,m.Day)==0)
            Run("INSERT INTO movements VALUES($0,$1,$2,$3)",m.Id,m.Provider,m.Day,data);
    }
    public void Adjust(string provider, decimal expected, decimal balance) => Write(() =>
    {
        ActiveProvider(provider);
        var w = WalletOf(provider); Require(w.Balance == expected, "余额变化，请重新确认");
        Move(new(Id(), provider, Day(Now, Settings.Offset), "校准", balance - expected));
        SaveWallet(provider, w with { Adjust = w.Adjust + balance - expected });
    });
    public Edition Version(string id) {lock(gate) return Find<Edition>("versions",id);}
    string? LatestId(string group) => One("SELECT version FROM price_history WHERE group_id=$0 ORDER BY seq DESC LIMIT 1",group) as string;
    List<Edition> Editions() => Rows("SELECT data FROM versions ORDER BY rowid DESC").Select(x => Unpack<Edition>(x[0])).ToList();
    public Edition Publish(string provider, string group, decimal factor, string[] models, string? groupId=null,
        Dictionary<string,Quote>? overrides=null,string? expected=null)
    {
        Edition? result = null;
        Write(() =>
        {
            group = Name(group); var p = ActiveProvider(provider);
            Require(factor is >= 0 and <= 10000);
            var siblings = Groups(provider);
            var same = siblings.SingleOrDefault(g => g.Name == group && g.State == "active");
            var entry = groupId == null ? same ?? new PriceGroup(Id(),provider,group)
                : siblings.Single(g => g.Id == groupId && g.State == "active");
            Require(same==null || same.Id==entry.Id, "该分组名已使用");
            if (entry.Name != group)
            {
                var link=Links().SingleOrDefault(l=>l.Provider==provider && l.Group==entry.Name);
                Run("DELETE FROM config WHERE k=$0",FactorKey(provider,entry.Name));
                if(link!=null) Put(FactorKey(provider,group),link with {Group=group,Revision=Id()});
            }
            SaveGroup(entry with { Name=group });
            var last = LatestId(entry.Id) is string latest ? Version(latest) : null;
            if(last!=null && last.Factor!=factor)Require(!Links().Any(x=>x.GroupId==entry.Id && x.Enabled),"请先暂停自动同步倍率");
            if (expected!=null) Require((last?.Id??"")==expected,"价格组已更新，请关闭并重新编辑");
            var previous=last==null?null:PoolQuotes(last);
            var quotes = new Dictionary<string, Quote>();
            foreach (var key in models.Distinct().Order())
            {
                var pool = One("SELECT quote FROM models WHERE name=$0", key);
                Quote quote;
                if (overrides?.TryGetValue(key,out var local)==true)
                {
                    Require(local!=null && (last?.Quotes.ContainsKey(key)==true || One("SELECT 1 FROM models WHERE name=$0", key)!=null),"请从模型池选择模型");
                    quote=local!;
                    quote.Validate();
                    static bool Complete(Rates? r)=>r==null || r is { Input:not null, Read:not null, Write:not null, Output:not null };
                    if(Pack(previous?.GetValueOrDefault(key))!=Pack(quote))
                        Require(Complete(quote.Above) && Complete(quote.Peak),"请填写阶梯或峰谷四价，免费项请填 0");
                }
                else
                {
                    Require(pool is string, "请先补齐基础报价");
                    quote=Unpack<Quote>(pool);
                }
                Require(quote.Currency == p.Currency, "价格与钱包币种不一致"); quotes.Add(key, quote);
            }
            if (last != null && last.Group == group && last.Factor == factor && Pack(previous) == Pack(quotes)) { result = last; return; }
            result = new(Id(), p.Id, group, (last?.Number ?? 0) + 1, Now, factor, quotes, entry.Id, p.Name);
            StoreEdition(result);
        });
        return result!;
    }
    void StoreEdition(Edition edition)
    {
        Run("INSERT INTO versions VALUES($0,$1)", edition.Id, Pack(edition));
        Run("INSERT INTO price_history(version,group_id) VALUES($0,$1)",edition.Id,edition.GroupId);
        foreach(var source in All.Where(s=>s.Version!=null && s.Version!=edition.Id))
            if(Version(source.Version!).GroupId==edition.GroupId) SelectVersion(source,edition.Id,edition.At);
        foreach(var item in Assigned().Where(x=>x.Group==edition.GroupId))
            SetAssignment(item.Session,edition.Id,edition.At);
    }
    public void Switch(string source, string? version) => Write(() =>
    {
        var s = Get(source);
        if(s.AutoGroup){ModeChanged(s,false);matchRevision++;ResetEvidence(s);}
        SetManual(s,version==null?[]:[CurrentEdition(version).GroupId]);
    });
    // Build the legacy spelling index once per edition. Conflicting keys remain unpriced.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Edition,Dictionary<string,Quote?>> spelling=new();
    Dictionary<string,Quote> PoolQuotes(Edition edition)
    {
        if(oldSpellings.Count==0)return edition.Quotes;
        var result=new Dictionary<string,Quote>();
        foreach(var (name,q) in edition.Quotes)
        {
            var normalized=ModelId(name);
            if(!result.TryAdd(oldSpellings.GetValueOrDefault(normalized)==name?normalized:name,q))return edition.Quotes;
        }
        return result;
    }
    static Quote? QuoteFor(Edition v,string model)
    {
        var quote=v.Quotes.GetValueOrDefault(model);
        if(quote==null)
        {
            var index=spelling.GetValue(v,edition=>
            {
                var names=new Dictionary<string,Quote?>();
                foreach(var (key,value) in edition.Quotes)
                {
                    var normalized=ModelId(key);
                    if(!names.TryAdd(normalized,value))names[normalized]=null;
                }
                return names;
            });
            quote=index.GetValueOrDefault(ModelId(model));
        }
        return quote;
    }
    static Fact Price(Fact fact,Edition v,string currency)
    {
        var when = Local(fact.U.At, fact.Offset);
        var quote=QuoteFor(v,fact.U.Model);
        var parts = quote?.Breakdown(fact.U.Tokens, v.Factor, when.Hour * 60 + when.Minute,
            weekday: when.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)when.DayOfWeek);
        return fact with { Version = v.Id, Provider = v.Provider, Amount = parts?.Sum(), Parts = parts, Currency = currency };
    }
    void Record(Fact f) => Run("INSERT INTO facts(source,at,day,branch,model,provider,version,amount,data) VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8)",
        f.Source, f.U.At, f.Day, f.Branch, f.U.Model, f.Provider, f.Version, f.Amount?.ToString(CultureInfo.InvariantCulture), Pack(f));
    readonly record struct BucketId(string Day,int Hour,string Source,string Model,string Provider,string Version,int History)
    {
        public object[] Args=>[Day,Hour,Source,Model,Provider,Version,History];
    }
    const string BucketMatch=" WHERE day=$0 AND hour=$1 AND source=$2 AND model=$3 AND provider=$4 AND version=$5 AND history=$6";
    sealed class Contributions
    {
        public long? Branch;
        public string? Session,Version,Group;
        public readonly Dictionary<BucketId,Totals> Hours=[];
        public readonly Dictionary<string,Wallet> Wallets=[];
    }
    void FlushBatch(Contributions batch)
    {
        foreach(var (id,total) in batch.Hours)
        {
            if(total.Count==0)Run("DELETE FROM buckets"+BucketMatch,id.Args);
            else Run("INSERT OR REPLACE INTO buckets VALUES($0,$1,$2,$3,$4,$5,$6,$7)",[..id.Args,Pack(total)]);
            Dirty(id.Day,id.Source,id.Model,id.Provider,id.Version,id.History);
        }
        foreach(var (provider,wallet) in batch.Wallets)SaveWallet(provider,wallet);
        batch.Hours.Clear();batch.Wallets.Clear();
    }
    Totals HourBucket(Fact f,Contributions batch)
    {
        var key=new BucketId(f.Day,Local(f.U.At,f.Offset).Hour,f.Source,f.U.Model,f.Provider??"",f.Version??"",f.Branch==null?1:0);
        if(!batch.Hours.TryGetValue(key,out var b))
        {
            if(batch.Hours.Count>=128)FlushBatch(batch);
            batch.Hours[key]=b=One("SELECT data FROM buckets"+BucketMatch,key.Args) is string data?Unpack<Totals>(data):new();
        }
        return b;
    }
    void Contribute(Fact f,int sign,Contributions batch)
    {
        var b=HourBucket(f,batch);
        if(b.Speed==null && b.Count>0)
            b.Speed=Speed.Legacy(b);
        (b.Speed??=new()).Add(f.U.Tokens.Output,f.U.Duration,f.U.Started,f.U.At,sign,f.U.EstimateMs,f.U.OutputEnd);
        if(f.Classified)b.Classify(f.U.Tokens,f.U.Compact,sign);
        b.Add(f.U.Tokens, f.U.Duration, f.Currency, f.Amount, f.U.Compact, sign);
        if (f.Amount != null)
            (b.Priced ??= new()).Add(f.U.Tokens, f.U.Duration, f.Currency, f.Amount, f.U.Compact, sign);
        if (f.Parts != null && f.Amount != null) for (int i = 0; i < 4; i++) b.Components[i] += sign * f.Parts[i];
        SpeedContribution(f,sign,batch);
        if(f.Branch==null || f.Provider==null)return;
        if(!batch.Wallets.TryGetValue(f.Provider,out var w))w=WalletOf(f.Provider);
        batch.Wallets[f.Provider]=w with {Spent=w.Spent+sign*(f.Amount??0),Missing=w.Missing+(f.Amount==null?sign:0)};
    }

    // A late first request can correct the order of sessions that already have postings.
    Movement BranchLabel(Movement m)
    {
        if(m.Kind!="本地消费" || !m.Id.StartsWith("branch:") || !long.TryParse(m.Id.Split(':')[1],out var branch))return m;
        var note=One("""
            SELECT b.source || ' · ' || s.day || ' 会话 ' || s.serial || ' · 分支 ' || b.number
            FROM branches b JOIN session_numbers s USING(session) WHERE b.id=$0
            """,branch) as string;
        return note==null?m:m with {Note=note};
    }

    public void Flush()
    {
        lock(gate)
        {
            Write(()=>Settle());
            Run("PRAGMA wal_checkpoint(PASSIVE)");
        }
    }

    bool Settle()
    {
        var changed=false;
        long cutoff=Now-480000;
        foreach(var source in All.Where(s=>s.Reviewed && !s.Paused && !s.Behind))
        {
            // Batch whole branches. A long branch must not produce one posting per scan.
            foreach(var row in Rows("""
                SELECT b.id,b.number,b.last
                FROM branches b WHERE b.last<=$1 AND b.id IN(
                    SELECT DISTINCT branch FROM facts WHERE source=$0 AND branch IS NOT NULL AND settled=0 AND amount IS NOT NULL)
                ORDER BY b.last,b.id LIMIT 64
                """,source.Name,cutoff))
            {
                Dictionary<string,(decimal Amount,string Day,long Last)> postings=[];
                long cursor=0;
                while(true)
                {
                    var facts=Rows("""
                        SELECT id,data FROM facts WHERE source=$0 AND branch=$1 AND settled=0 AND amount IS NOT NULL AND id>$2
                        ORDER BY id LIMIT 128
                        """,source.Name,row[0],cursor);
                    foreach(var item in facts)
                    {
                        var fact=Unpack<Fact>(item[1]);
                        var provider=fact.Provider!;
                        var old=postings.GetValueOrDefault(provider);
                        postings[provider]=(old.Amount+fact.Amount!.Value,old.Last>fact.U.At?old.Day:fact.Day,Math.Max(old.Last,fact.U.At));
                        cursor=(long)item[0]!;
                        Run("UPDATE facts SET settled=1,data=$0 WHERE id=$1",Pack(fact with {Settled=true}),cursor);
                    }
                    if(facts.Count<128)break;
                }
                foreach(var (provider,posting) in postings)
                {
                    var key=$"branch:{row[0]}:{provider}";
                    var previous=One("SELECT data FROM movements WHERE id=$0",key) is string json?Unpack<Movement>(json):null;
                    var amount=(previous?.Amount??0)-posting.Amount;
                    if(amount!=0)Move(BranchLabel(new(key,provider,previous?.Day??posting.Day,"本地消费",amount,
                        At:Math.Max(previous?.At??0,posting.Last))));
                }
                changed=true;
            }
        }
        return changed;
    }

    void MergePostings(long branch,long retired)
    {
        foreach(var row in Rows("SELECT data FROM movements WHERE id GLOB $0",$"branch:{retired}:*"))
        {
            var move=Unpack<Movement>(row[0]);
            var id=$"branch:{branch}:{move.Provider}";
            var amount=One("SELECT data FROM movements WHERE id=$0",id) is string json?Unpack<Movement>(json).Amount:0;
            Run("DELETE FROM movements WHERE id=$0",move.Id);
            Move(move with { Id=id,Amount=amount+move.Amount });
        }
    }

    void PostCorrections(IEnumerable<Change> changes)
    {
        var totals=new Dictionary<(string Provider,string Day,long Branch),decimal>();
        foreach(var change in changes.Where(c=>c.Before.Settled))
        {
            Add(change.Before,1);
            Add(change.After,-1);
        }
        void Add(Fact fact,int sign)
        {
            if(fact.Provider==null || fact.Amount==null || fact.Branch==null) return;
            var key=(fact.Provider,fact.Day,fact.Branch.Value);
            totals[key]=totals.GetValueOrDefault(key)+sign*fact.Amount.Value;
        }
        foreach(var (key,amount) in totals)
            if(amount!=0) Move(new(Id(),key.Provider,key.Day,"消费调整",amount,Note:"分支重算",At:Now));
    }
}
