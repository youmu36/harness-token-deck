using static Deck.Rules;
using Deck.Sources;
using Microsoft.Data.Sqlite;

namespace Deck;

public sealed partial class Ledger
{
    const string ClearPrivateState = ClearSyncState + """
        UPDATE receipt_run SET state='interrupted',issue='请重新授权后手动核对' WHERE state IN ('running','queued');
        UPDATE wallet_state SET status='offline' WHERE status<>'local';
        DELETE FROM imports; DELETE FROM import_files; DELETE FROM reprice_members;
        DELETE FROM route_proof; DELETE FROM manual_routes;
        DELETE FROM config WHERE k IN ('tray-slots','draft:reprice','draft:import')
            OR k LIKE 'first-models:%' OR k LIKE 'binding:%' OR k LIKE 'web-factors:%'
            OR k LIKE 'ratio:%' OR k LIKE 'group-key:%' OR k LIKE 'provider-routes:%'
            OR k LIKE 'group-modes:%' OR k LIKE 'confirmed-key:%'
        """;
    public void Backup(string destination)
    {
        lock (gate)
        {
            destination = LocalPath(destination);
            Require(!Under(destination, home) && !Path.Exists(destination) && All.All(s=>s.Root=="" || !Under(destination,s.Root)), "请选择独立的新文件");
            var temporary = destination + "." + Id();
            try
            {
                using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temporary, Pooling = false }.ToString()))
                {
                    target.Open(); db.BackupDatabase(target);
                    using var cmd = target.CreateCommand();
                    cmd.CommandText = "PRAGMA journal_mode=DELETE";
                    cmd.ExecuteNonQuery();
                    cmd.CommandText = "PRAGMA secure_delete=ON; " + ClearPrivateState + "; VACUUM";
                    cmd.ExecuteNonQuery();
                    cmd.CommandText="PRAGMA integrity_check";
                    Require((string?)cmd.ExecuteScalar()=="ok","备份一致性检查失败");
                    cmd.CommandText="PRAGMA foreign_key_check";
                    Require(cmd.ExecuteScalar()==null,"备份引用检查失败");
                }
                File.Move(temporary,destination);
            }
            finally { File.Delete(temporary); }
        }
    }
    public static void Restore(string file, string target,bool desktop=false)
    {
        target = LocalPath(target); file = LocalPath(file);
        Require(!Path.Exists(target) && File.Exists(file), "需要全新恢复目录");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open(); using var cmd = db.CreateCommand();
        object? Read(string sql) { cmd.CommandText = sql; return cmd.ExecuteScalar(); }
        var version = (long)Read("PRAGMA user_version")!;
        Require(!desktop || version>=110,LegacyHelp);
        Require(version is >=101 and <=SchemaVersion && Read("PRAGMA integrity_check") as string == "ok" && Read("PRAGMA foreign_key_check") == null, "备份格式或完整性错误");
        CheckSchema(db,version);
        var staging = target + ".restoring-" + Id();
        Require(!Path.Exists(staging));
        Directory.CreateDirectory(staging);
        try
        {
            using (var copy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(staging,"deck.sqlite"), Pooling = false }.ToString()))
            {
                copy.Open(); db.BackupDatabase(copy);
            }
            using (var clean = new Ledger(staging))
            {
                clean.Write(() =>
                {
                    foreach (var name in Rules.Sources)
                    {
                        var s = clean.Get(name);
                        Require(s.Name == name && s.Root != null && (s.Root == "" || Path.IsPathFullyQualified(s.Root) && !Under(target,s.Root)), "来源信息无效或与恢复目录重叠");
                        clean.Put(name, s with { Version=s.AutoGroup?null:s.Version, ManualGroups=s.AutoGroup?[]:s.ManualGroups,AutoGroup=false, GroupNotice=null, CheckedAt=0, Paused = true, Reviewed = false, Behind = true, Status = s.Root == "" ? "未启用" : "待复核" });
                    }
                    var settings = clean.Settings;
                    Require(settings.Offset is >= -720 and <= 840 && settings.Interval is >= 1 and <= 5);
                    clean.Put("settings", settings with { Startup = false });
                    clean.Run(ClearPrivateState);
                });
            }
            Directory.Move(staging, target);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }
}
