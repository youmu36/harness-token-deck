using System.Security.Cryptography;
using System.Text;
using System.IO;
using System;
namespace Deck;

internal static class AccountStore
{
    internal static string Unlock(string home,string id)
    {
        Rules.Require(Guid.TryParseExact(id,"N",out _));
        // A concurrent verified renewal may atomically replace this file. Let the
        // reader finish on its original handle without blocking the replacement.
        using var file=new FileStream(Path.Combine(home,id+".protected"),FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        Rules.Require(file.Length is >0 and <=1024*1024,"本机授权文件大小异常");
        var encrypted=new byte[(int)file.Length];
        file.ReadExactly(encrypted);
        var data=ProtectedData.Unprotect(encrypted,null,DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(data); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }
}
