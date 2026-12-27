using System.Globalization;
using System.Text.RegularExpressions;
using static Deck.Rules;

namespace Deck;

// Translate a bounded subset of New API billing_expr into data. No remote code is run.
internal sealed class TokenExpression
{
    const string Unsupported="该表达式含无法等价换算的条件或计费项，请手动核对";
    static readonly Regex Lexer=new("""\s+|"[^"\\\r\n]*"|'[^'\\\r\n]*'|[a-zA-Z_]\w*|(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?|<=|>=|==|!=|&&|\|\||[()+*?:,<>]|.""",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    readonly string[] tokens;
    readonly int offset;
    readonly bool read,write;
    bool longCache;

    TokenExpression(string expression,int offset)
    {
        Require(expression.Length<=4096,Unsupported);
        expression=expression.Trim();
        if(expression.StartsWith("v1:",StringComparison.Ordinal))expression=expression[3..];
        tokens=Lexer.Matches(expression).Select(m=>m.Value).Where(v=>!string.IsNullOrWhiteSpace(v)).ToArray();
        Require(tokens.Length is >0 and <=768,Unsupported);
        int depth=0;
        foreach(var token in tokens)
        {
            if(token=="(")depth++;
            if(token==")")depth--;
            Require(depth is >=0 and <=32,Unsupported);
        }
        Require(depth==0,Unsupported);
        this.offset=offset;
        read=tokens.Contains("cr");write=tokens.Contains("cc");
    }

    static int Find(string[] items,string op)
    {
        int depth=0;
        for(int i=0;i<items.Length;i++)
        {
            if(items[i]=="(")depth++;
            else if(items[i]==")")depth--;
            else if(depth==0 && items[i]==op)return i;
        }
        return -1;
    }
    static string[] Strip(string[] items)
    {
        while(items.Length>=2 && items[0]=="(" && items[^1]==")")
        {
            int depth=1;
            for(int i=1;i<items.Length-1;i++)
            {
                if(items[i]=="(")depth++;
                if(items[i]==")" && --depth==0)return items;
            }
            items=items[1..^1];
        }
        Require(items.Length>0,Unsupported);
        return items;
    }
    static decimal Number(string value)
    {
        Require(decimal.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var n) && n>=0,Unsupported);
        return n;
    }
    static bool Quoted(string token)=>token.Length>=2 && token[0] is '"' or '\'' && token[^1]==token[0];

    Rates Leaf(string[] items)
    {
        items=Strip(items);
        if(items is ["tier","(",var label,",",..,")"] && Quoted(label))items=Strip(items[4..^1]);
        var values=new Dictionary<string,decimal>();
        while(true)
        {
            var plus=Find(items,"+");
            var term=Strip(plus<0?items:items[..plus]);
            if(term is not [var left,"*",var right])throw new InvalidDataException(Unsupported);
            if(!char.IsAsciiLetter(left[0]))(left,right)=(right,left);
            Require((left is "p" or "cr" or "cc" or "c" or "cc1h" or "cc12h") && values.TryAdd(left,Number(right)),Unsupported);
            if(plus<0)break;
            items=items[(plus+1)..];
        }
        Require(values.ContainsKey("p") && values.ContainsKey("c"),"表达式缺少输入或输出单价");
        var input=values["p"];
        var creation=write?values.GetValueOrDefault("cc"):input;
        foreach(var key in new[]{"cc1h","cc12h"})
            if(values.TryGetValue(key,out var cost) && cost!=creation)
                longCache=true;
        // New API counts categories absent from the entire expression in p.
        return new(input,read?values.GetValueOrDefault("cr"):input,creation,values["c"]);
    }

    HashSet<int> Slots(string[] items)
    {
        items=Strip(items);
        foreach(var op in new[]{"||","&&"})
        {
            var split=Find(items,op);
            if(split<0)continue;
            var left=Slots(items[..split]);
            var right=Slots(items[(split+1)..]);
            if(op=="||")left.UnionWith(right);else left.IntersectWith(right);
            return left;
        }
        if(items is not [var fn,"(",var zone,")",var comparison,var value] || !Quoted(zone) || fn is not ("hour" or "weekday"))
            throw new InvalidDataException(Unsupported);
        SiteSchedule.CheckZone(zone[1..^1],offset);
        var target=Number(value);
        Require(target<=24 && target==decimal.Truncate(target),Unsupported);
        var slots=new HashSet<int>();
        for(var slot=0;slot<168;slot++)
        {
            var n=fn=="hour"?slot%24:(slot/24+1)%7;
            if(comparison switch
            {
                ">="=>n>=target,"<="=>n<=target,">"=>n>target,"<"=>n<target,"=="=>n==target,"!="=>n!=target,
                _=>throw new InvalidDataException(Unsupported)
            })slots.Add(slot);
        }
        return slots;
    }

    Quote Table(string[] items,int depth=0)
    {
        Require(depth<=31,Unsupported);
        items=Strip(items);
        var question=Find(items,"?");
        if(question<0)return new("USD",1000000,Leaf(items));
        var colon=Find(items,":");
        Require(colon>question,Unsupported);
        var condition=Strip(items[..question]);
        var then=items[(question+1)..colon];
        var otherwise=items[(colon+1)..];
        if(condition is ["len",var op,var size] && op is "<=" or "<" or ">" or ">=")
        {
            var limit=Number(size)-(op is "<" or ">="?1:0);
            Require(limit is >=0 and <=1000000000000 && decimal.Truncate(limit)==limit,"阶梯边界无效");
            if(op is ">" or ">=")(then,otherwise)=(otherwise,then);
            var next=Table(otherwise,depth+1);
            Require(next.Peak==null,Unsupported);
            var steps=new List<PriceStep>{new((long)limit,next.Prices)};
            if(next.Threshold is long threshold)steps.Add(new(threshold,next.Above!));
            if(next.Additional!=null)steps.AddRange(next.Additional);
            return SiteCatalogParser.Tiered(Leaf(then),steps);
        }
        var normal=Table(otherwise,depth+1);
        Require(normal.Peak==null,"多套分时价格，请手动核对");
        return SiteSchedule.FromHours(normal,Slots(condition),Leaf(then));
    }

    Quote Parse()
    {
        var root=Strip(tokens);
        var split=Find(root,"*");
        if(split<0 || root[0] is not ("(" or "tier") || Find(root,"?")>=0)return Table(root);
        var quote=Table(root[..split]);
        Require(!quote.Scheduled,"多套分时价格，请手动核对");
        var factors=Enumerable.Repeat(1m,168).ToArray();
        while(split>=0)
        {
            root=root[(split+1)..];
            split=Find(root,"*");
            var rule=Strip(split<0?root:root[..split]);
            var q=Find(rule,"?");
            Require(q>0 && q==rule.Length-4 && rule[q+2]==":",Unsupported);
            var slots=Slots(rule[..q]);
            var yes=Number(rule[q+1]);var no=Number(rule[q+3]);
            for(int i=0;i<factors.Length;i++)factors[i]*=slots.Contains(i)?yes:no;
        }
        var prices=factors.Distinct().ToList();
        Require(prices.Count<=2,"超过两套分时单价，请手动核对");
        var basis=prices.Contains(1m)?1m:prices[0];
        Require(quote.Above==null || basis==1,"分档基础倍率不为 1，请手动核对");
        var result=quote with {Prices=quote.Prices.Scale(basis)};
        if(prices.Count==1)return result;
        var scheduled=SiteSchedule.FromHours(result,Enumerable.Range(0,168).Where(i=>factors[i]!=basis).ToHashSet(),result.Prices);
        var peak=prices.Single(n=>n!=basis);
        return basis==1?SiteSchedule.TimedFactor(scheduled,peak):scheduled with {Peak=quote.Prices.Scale(peak)};
    }

    internal static SiteModel Read(string expression,int offset)
    {
        var parser=new TokenExpression(expression,offset);
        var quote=parser.Parse();
        return new("",quote,parser.longCache?"仅普通缓存创建价，未含长效缓存差价":null,Review:parser.longCache);
    }
}
