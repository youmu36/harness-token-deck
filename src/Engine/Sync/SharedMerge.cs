namespace Deck;

public static class SharedMerge
{
    // An iterative walk also catches a hidden cycle beside an otherwise valid head.
    internal static void Validate(CloudWallet wallet)
    {
        var nodes=wallet.Values.ToDictionary(v=>v.Id);
        var counts=new Dictionary<string,int>();
        var children=new Dictionary<string,List<string>>();
        var ready=new Queue<string>();
        foreach(var node in nodes.Values)
        {
            Rules.Require(wallet.Mode=="local" || node.Field is "pastCredit" or "pastSpent","远程账户不能调整共享余额");
            counts[node.Id]=node.Parents.Length;
            if(node.Parents.Length==0)ready.Enqueue(node.Id);
            foreach(var id in node.Parents)
            {
                Rules.Require(nodes.TryGetValue(id,out var parent) && parent.Field==node.Field &&
                    (wallet.Mode=="local" || node.Amount>=parent.Amount),"缺失共享父版本或远程历史倒退");
                if(!children.TryGetValue(id,out var next))children[id]=next=[];
                next.Add(node.Id);
            }
        }
        var fields=nodes.Values.GroupBy(n=>n.Field).ToArray();
        Rules.Require(fields.Length==(wallet.Mode=="local"?5:2) && fields.All(g=>g.Count(x=>x.Parents.Length==0)==1 &&
            g.Count(x=>!children.ContainsKey(x.Id))<=64),"共享字段缺失或存在多组期初");
        int visited=0;
        while(ready.TryDequeue(out var id))
        {
            visited++;
            if(children.TryGetValue(id,out var next))
                foreach(var child in next)if(--counts[child]==0)ready.Enqueue(child);
        }
        Rules.Require(visited==nodes.Count,"共享版本链包含循环");
    }

    public static SharedResult Resolve(string wallet,string field,IEnumerable<SharedValue> values)
    {
        var nodes=new Dictionary<string,SharedValue>();
        foreach(var node in values.Where(x=>x.Field==field))
        {
            if(nodes.TryAdd(node.Id,node))continue;
            var previous=nodes[node.Id];
            Rules.Require(previous.Amount==node.Amount && previous.Target==node.Target && previous.Through==node.Through && previous.Parents.SequenceEqual(node.Parents),
                "同一共享版本内容有差异");
        }
        if(nodes.Count==0)return new(null,null);
        var parents=nodes.Values.SelectMany(x=>x.Parents).ToHashSet();
        var tips=nodes.Values.Where(x=>!parents.Contains(x.Id)).OrderBy(x=>x.Id,StringComparer.Ordinal).ToArray();
        Rules.Require(tips.Length>0,"共享版本链无效");
        if(tips.Length==1 || tips.All(x=>x.Target==tips[0].Target && x.Through==tips[0].Through && (x.Target!=null || x.Amount==tips[0].Amount)))return new(tips[0],null);
        var ancestors=tips.Select(t=>Ancestors(nodes,t)).ToArray();
        var common=ancestors[0];
        foreach(var set in ancestors.Skip(1))common.IntersectWith(set);
        var older=common.SelectMany(k=>nodes[k].Parents).ToHashSet();
        var basis=common.Where(k=>!older.Contains(k)).Order(StringComparer.Ordinal).Select(id=>nodes[id]).FirstOrDefault();
        return new(basis,new(wallet,field,tips,basis?.Amount,"同一项目存在并发修改"));
    }

    static HashSet<string> Ancestors(Dictionary<string,SharedValue> nodes,SharedValue leaf)
    {
        var result=new HashSet<string>();
        var next=new Stack<string>(leaf.Parents);
        while(next.TryPop(out var id))
        {
            if(!nodes.TryGetValue(id,out var ancestor) || !result.Add(id))continue;
            foreach(var parent in ancestor.Parents)next.Push(parent);
        }
        return result;
    }
}
