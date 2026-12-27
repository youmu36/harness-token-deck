#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task LayoutScenarios()
    {
        RecordResources("fixture-ready",web);
        Menu();
        var actions=tray.ContextMenuStrip!.Items.OfType<System.Windows.Forms.ToolStripMenuItem>()
            .Where(x=>x.Enabled).Select(x=>x.Text);
        if(!actions.SequenceEqual(["打开窗口","立即更新本地","退出"]) || Icon==null || tray.Icon==null)
            throw new Exception("tray actions or application icon");
        foreach (var dark in new[]{false,true})
        {
            var dialog=new CredentialWindow(this,dark,"New API  ·  https://example.invalid","New API",false,false)
                {WindowStartupLocation=WindowStartupLocation.Manual,Left=-14000,Top=0,ShowActivated=false};
            dialog.Show();dialog.UpdateLayout();
            if(dialog.Submit.IsEnabled || dialog.Secret.ActualWidth<220)throw new Exception("credential layout");
            var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)dialog.ActualWidth,(int)dialog.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(dialog);
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var png=File.Create(Path.Combine(home,dark?"credential-dark.png":"credential.png"));
            encoder.Save(png);
            dialog.Close();
        }
        foreach (int size in new[]{1280,1200,1024})
        {
            Width += size - int.Parse(await web.ExecuteScriptAsync("innerWidth")); await Task.Delay(220);
            await Check($"Math.abs(innerWidth-{size})<=1 && document.querySelector('main').scrollWidth<=document.querySelector('main').clientWidth && new Set([...document.querySelectorAll('.metric')].map(el=>el.offsetTop)).size===1 && document.querySelectorAll('.metric').length===6 && document.querySelector('.chart').offsetHeight===164 && document.querySelectorAll('.bar i').length>45");
            await Check("document.querySelector('.brand img').naturalWidth>0 && getComputedStyle(document.querySelector('tbody th')).fontSize==='15px' && getComputedStyle(document.querySelector('thead th')).fontSize==='14px'");
            await Capture(size.ToString());
        }

    }
}
#endif
