using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using System.Collections.Generic;
using System.Net.Http;

namespace Deck;

internal partial class Shell
{
    record TokenSelection(string Nonce,Ledger.LinkTarget Target,SiteToken[] Tokens,SiteRatio[] Groups);
    TokenSelection? selection;
    long choiceRevision;
    async Task<object?> FactorCommands(string method,JsonElement a)
    {
        object? answer;
        switch(method)
        {
            case "ratio":
            {
                var provider=a.GetProperty("provider").GetString()!;
                var group=a.GetProperty("group").GetString()!;
                var link=ledger.Links().SingleOrDefault(l=>l.Provider==provider && l.Group==group);
                Rules.Require(link?.TokenId!=null && link.GroupId==a.GetProperty("groupId").GetString() &&
                    link.Revision==a.GetProperty("revision").GetString(),"关联已变化，请重新打开倍率设置");
                await factors.Check(provider,group,true);
                answer=true;
                break;
            }
            case "sitePrices":
            {
                var provider=a.GetProperty("provider").GetString()!;
                var group=a.GetProperty("groupId").GetString()!;
                var revision=++choiceRevision;
                selection=null;
                var target=ledger.Target(provider,group);
                var account=ledger.FactorSite(provider);
                try
                {
                    var prices=account.Kind==Ledger.WebKind?await WebPricesFor(account,ending.Token):null;
                    var groups=prices?.Groups??await client.Groups(account,ending.Token);
                    var tokens=prices?.Tokens??await client.Tokens(account,groups,ending.Token);
                    Rules.Require(revision==choiceRevision && ledger.Target(provider,group)==target,"绑定已变化，请重新加载");
                    var nonce=Guid.NewGuid().ToString("N");
                    selection=new(nonce,target,tokens,groups);
                    answer=new {groups,tokens,nonce};
                }
                catch(Exception ex){if(RemoteClient.Unauthorized(ex))ledger.RevokeIfCurrent(account);throw new InvalidDataException(RemoteClient.Failure(ex));}
                break;
            }
            case "closeSelection":choiceRevision++;selection=null;answer=true;break;
            case "link":
            {
                var pick=selection??throw new InvalidDataException("请重新加载密钥");
                Rules.Require(!a.TryGetProperty("remote",out _) && a.GetProperty("nonce").GetString()==pick.Nonce,"请重新核对密钥");
                var token=pick.Tokens.Single(t=>t.Id==a.GetProperty("tokenId").GetInt64());
                var target=pick.Target;
                var site=ledger.FactorSite(target.Provider);
                Rules.Require(ledger.Target(target.Provider,target.Group)==target,"关联已变化");
                var link=new FactorLink(target.Provider,target.Name,target.Account,token.Group,false,TokenId:token.Id,TokenMask:token.Mask);
                try
                {
                    var reading=await ReadRatio(site,link,ending.Token);
                    Rules.Require(pick.Groups.SingleOrDefault(x=>x.Group==token.Group)==reading,"分组或倍率已变化，请刷新后确认");
                    Rules.Require(selection==pick,"关联窗口已关闭");
                    ledger.LinkToken(target,token.Id,token.Mask,reading,a.GetProperty("enabled").GetBoolean(),a.GetProperty("sync").GetBoolean());
                    answer=true;selection=null;
                }
                catch(Exception ex){if(RemoteClient.Unauthorized(ex))ledger.RevokeIfCurrent(site);throw new InvalidDataException(RemoteClient.Failure(ex));}
                break;
            }
            default: throw new InvalidDataException("未知操作");
        }
        return answer;
    }
}
