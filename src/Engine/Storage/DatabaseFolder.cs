using Microsoft.Data.Sqlite;
using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    static FileStream LockDatabase(string folder)
    {
        var path=LocalPath(Path.Combine(folder,"writer.lock"));
        try { return File.Open(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
        catch(IOException e) when((e.HResult & 0xffff) is 32 or 33)
        {
            throw new InvalidDataException("此账本正在使用。请从托盘菜单退出原程序，等待退出完成后重试。",e);
        }
    }
    public string CheckDestination(string folder)
    {
        lock(gate)
        {
            folder=LocalPath(folder);
            Require(Directory.Exists(folder) && !folder.Equals(DatabaseFolder,StringComparison.OrdinalIgnoreCase),
                "请选择其他本机文件夹");
            Require(!Under(folder,AppContext.BaseDirectory) && (!Under(folder,home) || folder.Equals(home,StringComparison.OrdinalIgnoreCase))
                && All.All(s=>s.Root=="" || !Under(folder,s.Root) && !Under(s.Root,folder)),"请将数据库、日志和程序目录分开");
            Require(!Directory.EnumerateFileSystemEntries(folder,"deck.sqlite*").Any() &&
                (!Path.Exists(Path.Combine(folder,"database.path")) || folder.Equals(home,StringComparison.OrdinalIgnoreCase)),"目标已有账本，请选择其他文件夹");
            return folder;
        }
    }
    // Terminal operation. The host drains writers first and exits after this method.
    public void RelocateOnExit(string folder)
    {
        lock(gate)
        {
            folder=CheckDestination(folder);
            bool original=folder.Equals(home,StringComparison.OrdinalIgnoreCase);
            using var destinationLease=original?null:LockDatabase(folder);
            var dest=Path.Combine(folder,"deck.sqlite");
            var old=Path.Combine(DatabaseFolder,"deck.sqlite");
            var pointer=Path.Combine(home,"database.path");
            var temp=pointer+"."+Id();
            var staging=dest+"."+Id();
            bool placed=false,published=false;
            try
            {
                using(var target=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=staging,Pooling=false}.ToString()))
                {
                    target.Open();
                    db.BackupDatabase(target);
                    using var cmd=target.CreateCommand();
                    cmd.CommandText="PRAGMA journal_mode=DELETE";cmd.ExecuteNonQuery();
                    cmd.CommandText="PRAGMA quick_check";
                    Require(cmd.ExecuteScalar() as string=="ok","目标数据库校验失败");
                    CheckSchema(target,SchemaVersion);
                }
                if(!original)File.WriteAllText(temp,folder);
                File.Move(staging,dest);
                placed=true;
                if(original)File.Delete(pointer);
                else File.Move(temp,pointer,true);
                published=true;
                db.Close();
                File.Delete(old);
            }
            catch
            {
                if(published)throw new InvalidDataException("新库已启用，旧文件清理失败。请确认新库可用后再清理旧文件。");
                if(placed)File.Delete(dest);
                throw;
            }
            finally
            {
                File.Delete(staging);File.Delete(temp);
            }
        }
    }
}
