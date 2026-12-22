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
        var data=ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(home,id+".protected")),null,DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(data); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }
}
