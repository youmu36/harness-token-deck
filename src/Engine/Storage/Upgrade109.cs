using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    const string Upgrade109="""
        CREATE TABLE branch_archive(branch INTEGER,day TEXT,model TEXT,provider TEXT,version TEXT,requests INTEGER NOT NULL,data TEXT NOT NULL,
            PRIMARY KEY(branch,day,model,provider,version)) WITHOUT ROWID;
        CREATE INDEX archive_day ON branch_archive(day,branch);
        CREATE TABLE receipt_sources(site TEXT,account TEXT,unit TEXT,reference TEXT,report TEXT NOT NULL,
            PRIMARY KEY(site,account,unit,reference)) WITHOUT ROWID;
        CREATE INDEX receipt_report ON receipt_sources(report);
        PRAGMA user_version=109;
        """;
    void Migrate109()
    {
        Run(Upgrade109);
        foreach(var group in new[]{"智谱","月之暗面","阿里巴巴","MiniMax"})
            Run("INSERT OR IGNORE INTO categories VALUES($0,(SELECT count(*) FROM categories))",group);
        // Normalize only unambiguous pool entries. Historical facts, summaries and editions keep
        // their original names. Preserve the original spelling for indexed lookups and Codex pairing.
        var old=Rows("SELECT name FROM models").Select(r=>(string)r[0]!).GroupBy(Rules.ModelId);
        var aliases=new Dictionary<string,string>();
        foreach(var family in old)
        {
            if(family.Count()!=1 || family.Key==family.First())continue;
            aliases.Add(family.Key,family.First());
            Run("UPDATE models SET name=$0 WHERE name=$1",family.Key,family.First());
        }
        if(aliases.Count>0)Put("model-spellings",aliases);
    }
}
