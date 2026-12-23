#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    static void RunLoginFixture(Window dialog,System.Windows.Controls.Button read,System.Windows.Controls.Button abort,System.Windows.Controls.Button reload)
    {
        dialog.WindowStartupLocation=WindowStartupLocation.Manual;
        dialog.Left=-15000;dialog.ShowActivated=false;dialog.ShowInTaskbar=false;
        dialog.Loaded+=async (_,_)=>{
            await Task.Delay(130);
            if(read.IsEnabled)earlyEnabled=true;
            read.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            for(int n=0;n<140 && dialog.IsVisible && !read.IsEnabled;n++)await Task.Delay(50);
            if(!dialog.IsVisible)return;
            read.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            read.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            if(cancelCheck)abort.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            if(reloadCheck)reload.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            for(int n=0;n<200 && dialog.IsVisible;n++)
            {
                await Task.Delay(50);
                if(dialog.IsVisible && read.IsEnabled){retryEnabled=true;dialog.Close();}
            }
            if(dialog.IsVisible)dialog.Close();
        };
    }
    static bool denyGroup,retryEnabled,switchUser,switchAsked,offline,rateLimited,cancelCheck,reloadCheck;
    static int availableLoads;
    static void SubmitFixture(CredentialWindow dialog)
    {
        dialog.WindowStartupLocation=WindowStartupLocation.Manual;
        dialog.Left=-15000;dialog.ShowActivated=false;dialog.ShowInTaskbar=false;
        dialog.Loaded+=(_,_)=>{
            if(dialog.Remember.Visibility==Visibility.Visible)dialog.Remember.IsChecked=true;
            dialog.Email.Text="test@example.invalid";dialog.Secret.Password="sample";
            dialog.Submit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        };
    }
    static int peakViews;
    static double maxWait;
    async Task CheckControllers(Binding profile)
    {
        var profiles=Enumerable.Range(0,4).Select(i=>{
            string provider="web"+i;
            ledger.Create(new(provider,"模拟并发 "+i,"USD"),0);
            var binding=profile with {Provider=provider,Id=Guid.NewGuid().ToString("N")};
            ledger.SetWebAccount(provider,null,binding);
            return binding;
        }).ToArray();
        using var stop=new CancellationTokenSource();
        var jobs=profiles.Select(p=>WebPricesFor(p,ending.Token,22)).ToArray();
        var dropped=WebPricesFor(profiles[0],stop.Token,22);
        stop.Cancel();
        try{await dropped;throw new Exception("caller not cancelled");}catch(OperationCanceledException){}
        await Task.WhenAll(jobs);
        await Task.Delay(150);
        if(webReads.Count!=0 || peakViews!=2 || webSlots.CurrentCount!=2)throw new Exception("web controller capacity or cleanup");
        File.AppendAllText(Path.Combine(home,"resources.txt"),$"profiles={profiles.Length}, controller peak={peakViews}, max queue={maxWait:F1} ms, remaining={webReads.Count}\n");
        foreach(var binding in profiles){
            ledger.SetWebAccount(binding.Provider,binding,null);
            await ForgetProfile(binding.Id);
            ledger.ChangeState(binding.Provider,null,"deleted");
        }
    }
}
#endif
