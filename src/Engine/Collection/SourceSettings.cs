using Deck.Sources;
using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    public void Save(Preferences p) => Write(() =>
    {
        Require(p.Offset is >= -720 and <= 840 && p.Interval is >= 1 and <= 5);
        if (Settings.Offset != p.Offset)
        {
            if (One("SELECT 1 FROM config WHERE k LIKE 'zone:%' LIMIT 1") == null) Put("zone:0", Settings.Offset);
            Put("zone:" + Now, p.Offset);
            PricingChanged();
        }
        Put("settings", p);
    },schedule:true);
    public void Configure(string source, string root, bool visible, bool paused, bool review = false) => Write(() =>
    {
        var s = Get(source);
        if (root != "")
        {
            Require(Path.IsPathFullyQualified(root) && !root.StartsWith("//") && !root.StartsWith(@"\\"), "请选择本机绝对路径");
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            Require(root.Length>3 && !root.StartsWith(@"\\") && !root.AsSpan(3).Contains(':'),"请选择本机绝对路径");
            if (source=="Codex" && Path.GetFileName(root).Equals(".codex",StringComparison.OrdinalIgnoreCase)
                && !Path.Exists(root))root=Path.Combine(root,"sessions");
            if(Locations.WaitingParent(source,root) is string parent)Locations.CheckLocal(parent);
            else
            {
                root=LocalPath(root);
                if(review)root=LocalPath(Locations.ReviewRoot(source,root));
            }
            Require(!Under(root, home) && !Under(home, root) && !Under(root,DatabaseFolder) && !Under(DatabaseFolder,root), "日志与账本目录必须分开");
        }
        bool change = !root.Equals(s.Root, StringComparison.OrdinalIgnoreCase);
        if (!s.Reviewed && !review) Require(!change && paused, "请复核来源");
        if (change || review)
        {
            Require(review && (Directory.Exists(root) || Locations.Waiting(source,root) || source == "Zcode" && File.Exists(root)), "请先复核来源路径");
            Require(Locations.Waiting(source,root) || !File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint), "不支持链接目录");
            if(source=="Zcode")
            {
                try { _=Zcode.Freeze(Directory.Exists(root)?Path.Combine(root,"db.sqlite"):root); }
                catch { throw new InvalidDataException("无法读取 Zcode 用量表，请检查所选的 db.sqlite"); }
            }
            if (change)
            {
                Run("DELETE FROM config WHERE k LIKE $0","confirmed-key:"+source+":%");
                Run("DELETE FROM file_stamps WHERE source=$0",source);
                Run("DELETE FROM config WHERE k=$0","first-models:"+source);
                if(ImportDraft() is {} draft && draft.Source.Name==source)ClearImportDraft(draft);
                Run("DELETE FROM config WHERE k IN ($0,$1)",RouteKey(source),"group-modes:"+source);
                if(s.AutoGroup)
                {
                    SelectVersion(s with {AutoGroup=false,ManualGroups=[],GroupNotice=null},null,Now);
                    s=Get(source);
                }
                Run("DELETE FROM checkpoints WHERE source=$0", source);
                RemoveImport(source);
            }
            s = s with { Root = root, Reviewed = true, Since = change ? Now : s.Since, Behind = true, AutoGroup = !change && s.AutoGroup, CheckedAt=change?0:s.CheckedAt };
        }
        Require(paused || s.Reviewed, "请先复核来源");
        if((change || paused) && discovery.Remove(source,out var watch))watch.Dispose();
        if(change || paused){ReleaseMonitor(source);ReleaseMatcher(source);matchRevision++;}
        if(change)ClearAssignments(source,[]);
        if(paused && s.AutoGroup)
        {
            ResetEvidence(s);
            ModeChanged(s,false);
            SelectVersion(s with {CheckedAt=0,AutoGroup=false,ManualGroups=[],GroupNotice=null},null,Now);
            s=Get(source);
        }
        Put(source, s with { Visible = visible, Paused = paused,
            Status = root == "" ? "未启用" : paused ? "已暂停" :
                Locations.Waiting(source,root) ? "等待首次对话" : s.Paused || change ? "待采集" : s.Status });
    });
}
