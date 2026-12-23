using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using ZstdSharp;
using static System.IO.Path;

sealed partial class CheckSuite
{
    void Upgrade()
    {
        var legacy=Make("legacy");
        using (var db = new Ledger(legacy,time))
        {
            var input="m,USD,1000000,2,10,,";
            Assert(db.BatchQuotes(input+"\nbad",false).Last().Error!=null && db.One("SELECT 1 FROM models")==null,"batch validation is read-only");
            Reject(()=>db.BatchQuotes(input+"\nbad",true),"batch quote error prevents partial import");
            Assert(db.BatchQuotes(input,true).Single().Quote!.Prices is {Read:null,Write:0},"batch unknown vs zero");
            db.Create(new("old","兼容账本","USD"),100);
            Scenario.Downgrade(db);
                    db.Run("DROP TABLE import_files; DROP TABLE reprice_members; DROP TABLE file_stamps; DROP TABLE calibrations; DROP INDEX provider_time; DROP TABLE price_history; DROP TABLE remote_reports; DROP INDEX branch_pending; DROP INDEX last_activity; DROP TABLE codex_pairs; DROP TABLE actuals; DROP TABLE price_groups; DROP INDEX evidence_page; DROP INDEX movement_page; DROP TABLE imports; DROP TABLE evidence; DROP INDEX money_day; DROP INDEX bucket_provider; PRAGMA user_version=101;");
        }
        using(var db = new Ledger(legacy,time))
            Assert((long)db.One("PRAGMA user_version")! == 109 && db.WalletOf("old").Balance==100,"101 upgrade preserves ledger");
    }
}
