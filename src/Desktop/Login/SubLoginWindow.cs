using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using static Deck.Rules;

namespace Deck;

internal partial class Shell
{
    (Window Dialog,WebView2 Browser,Button Read,Button Retry,Button Abort,TextBlock Status) LoginControls(string site,bool newApi=false)
    {
        var browser=new WebView2();
        var read=new Button {Content="登录后连接",Padding=new(15,7,15,7),IsEnabled=false};
        var status=new TextBlock {Text=newApi?"请在站点网页完成登录和人机验证。":
            "请完成登录和人机验证，再点右侧按钮。跳转后无需在网页填写 API Key。连接后窗口会自动关闭。",
            TextWrapping=TextWrapping.Wrap,Margin=new(0,5,12,0)};
        var addressBar=new StackPanel();
        addressBar.Children.Add(new TextBlock {Text=site,FontWeight=FontWeights.SemiBold,FontSize=15});
        addressBar.Children.Add(status);
        var header=new DockPanel {Margin=new(14,10,14,10)};
        DockPanel.SetDock(read,Dock.Right);
        var retry=new Button{Content="重新加载",Padding=new(10,7,10,7),Margin=new(0,0,8,0),IsEnabled=false};
        var abort=new Button{Content="取消核对",Padding=new(10,7,10,7),Margin=new(0,0,8,0),Visibility=Visibility.Collapsed};
        DockPanel.SetDock(retry,Dock.Right);DockPanel.SetDock(abort,Dock.Right);
        header.Children.Add(read);header.Children.Add(retry);header.Children.Add(abort);header.Children.Add(addressBar);
        var layout=new DockPanel();
        DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);layout.Children.Add(browser);
        var dialog=new Window {Owner=this,Title=$"登录 {(newApi?"New API":"sub2api")} · {site}",Content=layout,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(820,SystemParameters.WorkArea.Width),Height=Math.Min(790,SystemParameters.WorkArea.Height),MinWidth=630,MinHeight=440};
        return (dialog,browser,read,retry,abort,status);
    }
}
