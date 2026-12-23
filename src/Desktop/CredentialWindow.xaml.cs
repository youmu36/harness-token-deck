using System.Windows.Media;
using System.Windows.Input;

namespace Deck;
internal partial class CredentialWindow : Window
{
    readonly string mode;
    public CredentialWindow(Window owner,bool dark,string target,string kind,bool local,bool replacing)
    {
        mode=kind;
        InitializeComponent();
        Email.TextChanged+=Changed;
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
        Note.Text=(local?"默认仅在本机比对。需单独授权才可复用查询余额，换钥后须重新授权并关联别名。":
            (kind=="New API"?"请输入个人设置中的访问令牌，模型 API Key 无法查询账户密钥列表。":
             kind=="sub2api 账户"?"请输入站点账户访问令牌，用于查询余额、分组和密钥别名。令牌过期需重新绑定。":"请核对站点，仅授权读取余额。")+
            (replacing?"更换后重新建立余额基线，保留原观测。":""))+" 凭据由当前 Windows 用户保护。";
        Submit.Content=local?"保存密钥":"授权只读查询";
        if(kind=="登录")
        {
            Title="登录 sub2api 账户";
            LoginFields.Visibility=Visibility.Visible;
            Label.Text="登录密码";
            Note.Text="仅向上方站点提交一次。密码不保存。使用 Windows 当前用户保护返回的账户令牌，按需续期，用于读取余额、密钥列表、报价及分组倍率。"+(replacing?"更换后重新建立余额基线。":"");
            Submit.Content="登录并绑定";
        }
        if(kind=="New API 登录")
        {
            Title="登录 New API 账户";
            LoginFields.Visibility=Remember.Visibility=Visibility.Visible;
            AccountLabel.Text="用户名或邮箱";
            System.Windows.Automation.AutomationProperties.SetName(Email,AccountLabel.Text);
            Label.Text="登录密码";
            Note.Text="向上方站点登录并核对用户 ID。登录授权和勾选记住的密码由当前 Windows 用户保护。更换绑定后重新建立余额基线。";
            Submit.Content="登录并绑定";
        }
        if(kind=="动态码")
        {
            Title="双重验证";Label.Text="六位验证码";Submit.Content="验证";
            Note.Text="仅用于本次登录，不保留验证码。";
            Secret.MaxLength=6;
        }
        Loaded+=(_,_)=>{if(kind is "登录" or "New API 登录")Email.Focus();else Secret.Focus();};
    }
    void MoveDialog(object sender,MouseButtonEventArgs e){ if(e.LeftButton==MouseButtonState.Pressed)DragMove(); }
    void Changed(object sender,RoutedEventArgs e)
    {
        using var secure=Secret.SecurePassword;
        Submit.IsEnabled=mode switch {
            "登录"=>secure.Length>0 && RemoteClient.ValidEmail(Email.Text.Trim()),
            "New API 登录"=>secure.Length>0 && RemoteClient.ValidUsername(Email.Text.Trim()),
            "动态码"=>secure.Length==6 && Secret.Password.All(char.IsAsciiDigit),
            _=>secure.Length>0
        };
    }
    void Accept(object sender,RoutedEventArgs e){if(Submit.IsEnabled)DialogResult=true;}
}
