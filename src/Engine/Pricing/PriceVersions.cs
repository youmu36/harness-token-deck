using static Deck.Rules;
using System.Globalization;

namespace Deck;

public sealed partial class Ledger
{
    public Edition Version(string id) {lock(gate) return Find<Edition>("versions",id);}
    string? LatestId(string group) => One("SELECT version FROM price_history WHERE group_id=$0 ORDER BY seq DESC LIMIT 1",group) as string;
    List<Edition> Editions() => Rows("SELECT data FROM versions ORDER BY rowid DESC").Select(x => Unpack<Edition>(x[0])).ToList();
    public Edition Publish(string provider, string group, decimal factor, string[] models, string? groupId=null,
        Dictionary<string,Quote>? overrides=null,string? expected=null)
    {
        Edition? result = null;
        Write(()=>result=PublishCore(provider,group,factor,models,groupId,overrides,expected));
        return result!;
    }

    public string[] CreateGroups(string provider,GroupDraft[] groups,Dictionary<string,Quote> quotes)
    {
        Require(groups is {Length:>0 and <=100},"每批请填写 1 至 100 个分组");
        var names=groups.Select(g=>Name(g.Group)).ToHashSet();
        Require(names.Count==groups.Length,"批次内分组名称重复");
        var ids=new List<string>();
        Write(()=>
        {
            Require(!Groups(provider).Any(g=>g.State=="active" && names.Contains(g.Name)),"已有同名价格组");
            var models=quotes.Keys.ToArray();
            foreach(var g in groups)
                ids.Add(PublishCore(provider,g.Group,g.Factor,models,null,quotes,"").GroupId);
        });
        return ids.ToArray();
    }

    Edition PublishCore(string provider,string group,decimal factor,string[] models,string? groupId,
        Dictionary<string,Quote>? overrides,string? expected)
    {
        group = Name(group); var p = ActiveProvider(provider);
        Require(factor is >= 0 and <= 10000,"分组倍率需在 0 至 10000 之间");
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
                    Require(Complete(quote.Above) && Complete(quote.Peak) && (quote.Additional==null || quote.Additional.All(s=>Complete(s.Prices))),"请填写阶梯或峰谷四价，免费项请填 0");
            }
            else
            {
                Require(pool is string, "请先补齐基础报价");
                quote=Unpack<Quote>(pool);
            }
            Require(quote.Currency == p.Currency, "价格与钱包币种不一致"); quotes.Add(key, quote);
        }
        if (last != null && last.Group == group && last.Factor == factor && Pack(previous) == Pack(quotes)) return last;
        var result = new Edition(Id(), p.Id, group, (last?.Number ?? 0) + 1, Now, factor, quotes, entry.Id, p.Name);
        StoreEdition(result);
        return result;
    }
    void StoreEdition(Edition edition)
    {
        PricingChanged();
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
}
