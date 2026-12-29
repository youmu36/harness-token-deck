#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    static bool narrowReceipts,segmentedReceipts,subReceipts,changeReceiptOwner;
    static int receiptWindows;
    static void MockReceiptPage(CoreWebView2 web,string site)
    {
        web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
        web.WebResourceRequested+=(_,e)=>
        {
            var path=new Uri(e.Request.Uri).AbsolutePath;
            var profile=path is "/api/user/self" or "/api/v1/auth/me";
            const string line="使用在线充值成功，充值金额: ＄12.345678 额度，支付金额：68.00";
            var row=narrowReceipts?
                $"<div data-receipt-card>2020-12-25 12:00:00<br>充值<br><button>{line}</button></div>":
                $"<table><thead><tr><th>时间</th><th>日志类型</th><th>费用</th><th>详情</th></tr></thead><tbody><tr><td>2020-12-25 12:00:00</td><td>充值</td><td></td><td>{line}</td></tr></tbody></table>";
            var html=profile?"""{"success":true,"data":{"id":22}}""":
                "<main><form data-log-filter>日志类型<select><option>充值</option></select>全部时间<button type=button>搜索</button></form>"+row+"<p>共 1 条</p></main>";
            if(narrowReceipts && !profile)html="""
                <main><button onclick="document.body.innerHTML=''">搜索</button>
                <div>日志类型<button role=combobox onclick="choices.hidden=false">全部类型</button>
                <button>全部时间</button><button onclick="document.querySelector('section').hidden=false">搜索</button><button>重置</button></div>
                <div id=choices hidden><button role=option onclick="document.querySelector('[role=combobox]').innerText='充值';choices.hidden=true">充值</button></div>
                <section hidden>
                """+row+"<p>共 1 条</p></section></main>";
            if(path=="/wallet")html=BillingCards;
            if(segmentedReceipts && !profile)html=SegmentedList;
            if(subReceipts)html=SubPage(path);
            else if(segmentedReceipts)
            {
                if(path=="/index.js")html="""
                    export const api={defaults:{baseURL:'/api'},async get(path){
                      return (await fetch('/api'+path+'&client=yes')).json()
                    }}
                    """;
                else if(profile)html=new Uri(e.Request.Uri).Query.EndsWith("&client=yes",StringComparison.Ordinal)?
                    """{"success":true,"data":{"id":"22"}}""":"""{"success":false}""";
                else html+="<script type=module src='/index.js'></script>";
            }
            else if((narrowReceipts || changeReceiptOwner) && path!="/wallet")
            {
                // This installation authenticates through its own client. A cookie probe
                // alone cannot verify it. The second scenario switches owner mid-list.
                if(profile)html=new Uri(e.Request.Uri).Query switch
                {
                    "?page=1"=>"""{"success":true,"data":{"user":{"id":"22"}}}""",
                    "?page=2"=>"""{"success":true,"data":{"id":23}}""",
                    _=>"""{"success":false}"""
                };
                else html+="<script>fetch('/api/user/self?page=1').then(r=>r.json());"+
                    (changeReceiptOwner?"document.querySelector('form button').onclick=()=>fetch('/api/user/self?page=2').then(r=>r.json());":"")+
                    "</script>";
            }
            e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)),
                200,"OK","Content-Type: "+(profile?"application/json":path=="/index.js"?"text/javascript":"text/html")+"; charset=utf-8\r\nCache-Control: no-store");
        };
    }
    static void RunReceiptFixture(Window dialog,System.Windows.Controls.Button read)
    {
        receiptWindows++;
        dialog.WindowStartupLocation=WindowStartupLocation.Manual;
        dialog.Left=-15000;dialog.ShowActivated=false;dialog.ShowInTaskbar=false;
        if(narrowReceipts)dialog.Width=640;
        dialog.Loaded+=async (_,_)=>{
            for(int n=0;n<120 && !read.IsEnabled && dialog.IsVisible;n++)await Task.Delay(50);
            if(narrowReceipts || changeReceiptOwner)await Task.Delay(200);
            if(dialog.IsVisible)read.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            if(changeReceiptOwner)
            {
                for(int n=0;n<150 && !read.IsEnabled && dialog.IsVisible;n++)await Task.Delay(50);
                if(dialog.IsVisible)dialog.Close();
                return;
            }
            if(subReceipts)
            {
                for(int n=0;n<120 && !read.IsEnabled && dialog.IsVisible;n++)await Task.Delay(50);
                await Task.Delay(250);
                if(dialog.IsVisible)read.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            }
            for(int n=0;n<350 && dialog.IsVisible;n++)await Task.Delay(50);
            if(dialog.IsVisible)dialog.Close();
        };
        dialog.Closed+=(_,_)=>receiptWindows--;
    }
}
#endif
