using Deck;

static class WalletStorageChecks
{
    public static void Run(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var folder=Scenario.Folder(root,"period-storage");
        var backup=Path.Combine(root,"periods.deck");
        var restored=Path.Combine(root,"restored-periods");
        string period;
        using(var db=new Ledger(folder))
        {
            db.Create(new("demo","本地","USD"),-.000001m);
            check(db.One("SELECT 1 FROM sqlite_master WHERE name='wallet_state'")!=null,
                "W1 each provider opens a persistent wallet period");
            period=(string)db.One("SELECT activePeriod FROM wallet_state WHERE provider='demo'")!;
            reject(()=>db.Run("INSERT INTO wallet_period SELECT 'duplicate',provider,kind,startExclusive,endInclusive,accountRef,unit,offset,data FROM wallet_period"),
                "second open period rejected by index");
            db.Run("CREATE TEMP TRIGGER fail_revision BEFORE UPDATE ON wallet_state BEGIN SELECT RAISE(ABORT,'rollback'); END");
            reject(()=>db.Fund("test","demo",1,0,null,null),"wallet change and revision roll back together");
            check(db.WalletOf("demo").Balance==-.000001m && db.Movements("demo").Length==0,"failed write left no movement");
            db.Run("DROP TRIGGER fail_revision");
            db.Fund("test","demo",1,0,null,null);
            db.Backup(backup);
        }
        Ledger.Restore(backup,restored);
        foreach(var path in new[]{folder,restored})
        {
            using var db=new Ledger(path);
            check((string?)db.One("SELECT activePeriod FROM wallet_state WHERE revision>1")==period &&
                db.WalletOf("demo").Balance==.999999m && db.Bindings().Length==0,"period, revision and exact amount survive restart or restore");
        }
        var legacy=Scenario.Folder(root,"legacy-109");
        using(var db=new Ledger(legacy))
        {
            db.Create(new("demo","本地","USD"),2);
            db.Bind("demo","DeepSeek","",null);
            Scenario.Downgrade(db,109);
        }
        var trial=Path.Combine(root,"earlier-trial");
        var isolated=Scenario.Folder(root,"new-home");
        var drive=Path.Combine(root,"onedrive");
        reject(()=>Ledger.CheckDesktopLocation(Path.Combine(trial,"child"),trial),"desktop refuses trial subdirectory before creation");
        reject(()=>Ledger.CheckDesktopLocation(Path.Combine(drive,"data"),trial,drive),"desktop keeps live SQLite outside OneDrive");
        Ledger.CheckDesktopLocation(isolated,trial,drive);
        reject(()=>Ledger.CheckDesktopLocation(isolated,trial,drive,isolated),"trial and installed homes remain isolated");
        var sibling=Path.Combine(root,"other-edition");
        File.WriteAllText(Path.Combine(isolated,"database.path"),sibling);
        reject(()=>Ledger.CheckDesktopLocation(isolated,trial,drive,sibling),"cannot relocate into the other edition's data root");
        File.Delete(Path.Combine(isolated,"database.path"));
        Ledger.CheckDesktopLocation(restored,trial,drive);
        reject(()=>Ledger.CheckDesktopLocation(legacy,trial),"explicit --data refuses trial database without opening SQLite");
        reject(()=>new Ledger(legacy,desktop:true).Dispose(),"desktop refuses live trial schema before migration");
        File.WriteAllText(Path.Combine(isolated,"database.path"),legacy);
        reject(()=>Ledger.CheckDesktopLocation(isolated,trial),"old external database pointer refused");
        var oldCopy=Path.Combine(root,"tried-restore");
        reject(()=>Ledger.Restore(Path.Combine(legacy,"deck.sqlite"),oldCopy,desktop:true),"old backup cannot enroll into new desktop");
        check(!Directory.Exists(trial) && !Directory.Exists(drive) && !Directory.Exists(oldCopy) &&
            !Directory.EnumerateFiles(legacy,"before-*").Any(),"trial checks did not create or migrate any ledger");
        using var upgraded=new Ledger(legacy);
        check(upgraded.One("SELECT 1 FROM wallet_baseline")==null && upgraded.WalletOf("demo").Balance==2 &&
            Directory.GetFiles(legacy,"before-109-*").Length==1 && upgraded.Bindings().Length==0,
            "legacy copy preserves local wallet, no fabricated remote baseline or network authorization");
    }
}
