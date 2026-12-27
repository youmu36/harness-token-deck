using System.Windows.Media;
using Forms = System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace Deck;

internal partial class Shell
{
    void Menu()
    {
        var items = tray.ContextMenuStrip!.Items;
        while (items.Count > 0) { var item = items[0]; items.RemoveAt(0); item.Dispose(); }
        items.Add("打开窗口", null, (_, _) => OpenWindow());
        items.Add("立即更新本地", null, (_, _) => clock.Request());
        if(ledger.Identity!=null)
        {
            var sync=items.Add(syncTask is {IsCompleted:false}?"OneDrive 同步中…":"同步 OneDrive",null,(_,_)=>StartSync());
            sync.Enabled=!choosingCloud && syncTask is not {IsCompleted:false};
        }
        var lines=ledger.ActiveBalances();
        if(lines.Length>0)items.Add(new Forms.ToolStripSeparator());
        foreach (var line in lines)items.Add(line.Replace("&","&&")).Enabled=false;
        items.Add(new Forms.ToolStripSeparator()); items.Add("退出", null, (_, _) => Exit(userExit:true));
    }
}
