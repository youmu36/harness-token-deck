using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using System.Collections.Generic;
using System.Net.Http;

namespace Deck;

internal partial class Shell
{
    PricePreview? pricePreview;
    CancellationTokenSource? priceRequest;
    async Task<object> ReadModelPrices(string provider,string? address)
    {
        Rules.Require(priceRequest==null,"正在获取模型原价");
        pricePreview=null;
        var account=string.IsNullOrWhiteSpace(address)?ledger.LookupSite(provider):RemoteClient.PublicPrices(address);
        using var request=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
        priceRequest=request;
        try
        {
            var ct=request.Token;
            var job=Task.Run(async ()=>
            {
                var offset=ledger.Settings.Offset;
                var catalog=await client.ModelPrices(account,ct,offset);
                var plan=ledger.PreviewPrices(account,catalog,ct);
                Rules.Require(offset==plan.Offset,"账务时区已改变，请重新预览");
                return plan;
            },ct);
            jobs.Add(job);
            try
            {
                var plan=await job;
                ct.ThrowIfCancellationRequested();
                pricePreview=plan;
                return new {plan.Id,plan.Invalid,plan.Rows};
            }
            finally { jobs.Remove(job); }
        }
        catch(Exception) when(request.IsCancellationRequested){throw new OperationCanceledException(request.Token);}
        catch(HttpRequestException ex) when(account.Id=="public" && ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            throw new InvalidDataException("站点要求登录。请在供应商中绑定账户，清空网址后从该账户读取");
        }
        catch(JsonException)
        {
            throw new InvalidDataException("返回内容不是兼容的模型价格数据，请核对站点地址和接口支持");
        }
        catch(HttpRequestException ex) when(ex.StatusCode==System.Net.HttpStatusCode.NotFound)
        {
            throw new InvalidDataException("站点没有开放模型价格接口，请使用手动报价或批量文本导入");
        }
        catch(Exception ex){throw new InvalidDataException(RemoteClient.Failure(ex));}
        finally {priceRequest=null;}
    }
}
