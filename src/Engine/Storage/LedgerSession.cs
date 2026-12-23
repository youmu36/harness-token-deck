using Microsoft.Data.Sqlite;
namespace Deck;

internal sealed class LedgerSession(SqliteConnection db)
{
    SqliteTransaction? tx;
    internal SqliteCommand Cmd(string sql, params object?[] args)
    {
        var cmd = db.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = sql;
        for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$" + i, args[i] ?? DBNull.Value);
        return cmd;
    }
    internal int Run(string sql, params object?[] args) { using var cmd = Cmd(sql, args); return cmd.ExecuteNonQuery(); }
    internal object? One(string sql, params object?[] args) { using var cmd = Cmd(sql, args); var v = cmd.ExecuteScalar(); return v is DBNull ? null : v; }
    internal List<object?[]> Rows(string sql, params object?[] args)
    {
        return StreamRows(sql,default,args).ToList();
    }
    internal IEnumerable<object?[]> StreamRows(string sql, CancellationToken cancel, params object?[] args)
    {
        cancel.ThrowIfCancellationRequested();
        using var cmd=Cmd(sql,args);
        using var reader=cmd.ExecuteReader();
        while(reader.Read())
        {
            cancel.ThrowIfCancellationRequested();
            var row=new object?[reader.FieldCount];
            for(int i=0;i<row.Length;i++) if(!reader.IsDBNull(i)) row[i]=reader.GetValue(i);
            yield return row;
        }
    }

    internal void Execute(Action action)
    {
        using var t = db.BeginTransaction(); tx = t;
        try { action(); t.Commit(); } finally { tx = null; }
    }
}
