using System.Windows.Media;
using System.Windows.Input;

namespace Deck;
internal partial class CredentialWindow : Window
{
    public CredentialWindow(Window owner,bool dark,string target,string kind,bool local,bool replacing)
    {
        InitializeComponent();
        Loaded+=(_,_)=>Secret.Focus();
        Owner=owner;
        if(dark)
        {
            foreach(var (key,color) in new[]{("Surface","#171410"),("Ink","#fff4df"),("Muted","#cbb994"),
                ("Line","#504124"),("Accent","#ebc45a"),("Soft","#3c3016"),("OnAccent","#17120c")})
                Resources[key]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        }
        Title=local?"绑定价格组 API Key":replacing?"更换远程账户":"绑定远程账户";
        Target.Text=target;
        Label.Text=local||kind is not ("New API" or "sub2api 账户")?"API Key":"账户访问令牌";
        Note.Text=(local?"仅在本机比对调用配置。换钥后须重新关联别名。":
            (kind=="New API"?"请输入个人设置中的访问令牌，模型 API Key 无法查询账户密钥列表。":
             kind=="sub2api 账户"?"请输入站点账户访问令牌，用于查询余额、分组和密钥别名。令牌过期需重新绑定。":"请核对站点，仅授权读取余额。")+
            (replacing?"更换后重新建立余额基线，保留原观测。":""))+" 凭据由当前 Windows 用户保护。";
        Submit.Content=local?"保存密钥":"授权只读查询";
    }
    void MoveDialog(object sender,MouseButtonEventArgs e){ if(e.LeftButton==MouseButtonState.Pressed)DragMove(); }
    void Changed(object sender,RoutedEventArgs e)
    {
        using var secure=Secret.SecurePassword;
        Submit.IsEnabled=secure.Length>0;
    }
    void Accept(object sender,RoutedEventArgs e){if(Submit.IsEnabled)DialogResult=true;}
}
