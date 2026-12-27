using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using static Deck.Rules;

namespace Deck;

internal partial class Shell
{
    // Give the sign-in and legacy rate readers independent profiles, separate from the main view.
    static CoreWebView2ControllerOptions WebOptions(CoreWebView2Environment env,string id,bool login=false)
    {
        Require(Guid.TryParseExact(id,"N",out _));
        var options=env.CreateCoreWebView2ControllerOptions();
        options.ProfileName=(login?"signin-":"sub-")+id;
        return options;
    }
    void ConfigureWeb(CoreWebView2 web,string site)
    {
        web.Settings.AreHostObjectsAllowed=false;
        web.Settings.IsWebMessageEnabled=false;
        web.Settings.AreDevToolsEnabled=false;
        web.Settings.AreDefaultContextMenusEnabled=false;
        web.Settings.AreBrowserAcceleratorKeysEnabled=false;
        web.Settings.IsPasswordAutosaveEnabled=false;
        web.Settings.IsGeneralAutofillEnabled=false;
        web.NavigationStarting+=(_,e)=>e.Cancel=!SubKeys.SameOrigin(site,e.Uri);
        web.NewWindowRequested+=(_,e)=>e.Handled=true;
        web.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        web.DownloadStarting+=(_,e)=>e.Cancel=true;
#if DEBUG
        if(Option("--smoke") && site=="https://keys.invalid")MockKeysPage(web,site);
#endif
    }
    async Task<CoreWebView2Controller> HiddenWeb(string id,bool login=false)
    {
        var env=await environment.Value;
        var parent=new WindowInteropHelper(this).EnsureHandle();
        var controller=await env.CreateCoreWebView2ControllerAsync(parent,WebOptions(env,id,login));
        controller.IsVisible=false;
        controller.Bounds=new System.Drawing.Rectangle(0,0,1,1);
        return controller;
    }
    async Task ForgetProfile(string id,bool login=false)
    {
        var controller=await HiddenWeb(id,login);
        try
        {
            // Deleted profile names cannot be opened again until WebView2 exits.
            if(login)await controller.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
            else controller.CoreWebView2.Profile.Delete();
        }
        finally {controller.Close();}
    }

    readonly SemaphoreSlim webSlots=new(2);
    readonly Dictionary<string,Task> profileCleanup=[];
    void ClearLoginProfile(string provider)
    {
        if(!Guid.TryParse(provider,out var id))return;
        var task=QueueProfileCleanup(id.ToString("N"),"本机登录档案清理未完成",login:true);
        profileCleanup[provider]=task;
        _=Finish();
        async Task Finish()
        {
            await task;
            if(profileCleanup.GetValueOrDefault(provider)==task)profileCleanup.Remove(provider);
        }
    }
    Task QueueProfileCleanup(string id,string warning="已连接，旧档案清理待重试",bool login=false)
    {
        async Task Remove()
        {
            await Task.Yield();
            for(int attempt=0;attempt<2;attempt++)
            {
                try
                {
                    await webSlots.WaitAsync(ending.Token);
                    try{await ForgetProfile(id,login);}finally{webSlots.Release();}
                    return;
                }
                catch(Exception) when(!closing)
                {
                    if(attempt==0)await Task.Delay(1300,ending.Token);
                    else Post(new {cleanup=warning});
                }
            }
        }
        var job=Remove();jobs.Add(job);
        return Observe();
        async Task Observe(){try{await job;}catch(Exception) when(closing){}finally{jobs.Remove(job);}}
    }
}
