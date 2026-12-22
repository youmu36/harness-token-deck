using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    // The first checked group is the source default. Explicit session assignments
    // and source switches have separate timelines so delayed requests keep their price.
    string? ManualVersion(string source,string session,long at) => One("""
        SELECT coalesce(
            (SELECT version FROM manual_routes WHERE session=$1 AND at<=$2 ORDER BY at DESC,rowid DESC LIMIT 1),
            (SELECT version FROM switches WHERE source=$0 AND at<=$2 ORDER BY at DESC,rowid DESC LIMIT 1))
        """,source,session,at) as string;

    bool ManualChanged(string source,string session,long start,long end)
    {
        if(One("SELECT 1 FROM manual_routes WHERE session=$0 AND at>$1 AND at<=$2 LIMIT 1",session,start,end)!=null)return true;
        return One("SELECT 1 FROM switches WHERE source=$0 AND at>$1 AND at<=$2 LIMIT 1",source,start,end)!=null &&
            One("SELECT version FROM manual_routes WHERE session=$0 AND at<=$1 ORDER BY at DESC,rowid DESC LIMIT 1",session,start)==null;
    }

    void SetAssignment(string session,string? version,long at)=>
        Run("INSERT INTO manual_routes VALUES($0,$1,$2)",session,at,version);

    (string Session,string Group)[] Assigned(string? source=null)=>Rows("""
        SELECT DISTINCT b.session,h.group_id FROM branches b JOIN manual_routes r
        ON r.rowid=(SELECT rowid FROM manual_routes WHERE session=b.session ORDER BY at DESC,rowid DESC LIMIT 1)
        JOIN price_history h ON h.version=r.version
        WHERE b.last>$0 AND ($1 IS NULL OR b.source=$1)
        """,Now-3600000,source).Select(x=>((string)x[0]!, (string)x[1]!)).ToArray();

    void ClearAssignments(string source,string[] keep)
    {
        foreach(var item in Assigned(source))
            if(!keep.Contains(item.Group))SetAssignment(item.Session,null,Now);
    }

    void SetManual(Source s,string[] groups,string? notice=null)
    {
        Require(groups.Distinct().Count()==groups.Length);
        var versions=groups.Select(g=>LatestId(g)??throw new InvalidDataException("价格组已变化，请重新选择")).ToArray();
        foreach(var version in versions)ActiveEdition(version);
        ClearAssignments(s.Name,groups.Length>1?groups:[]);
        SelectVersion(s with {AutoGroup=false,CheckedAt=0,GroupNotice=notice,ManualGroups=groups,Revision=s.Revision+1},versions.FirstOrDefault(),Now);
    }

    public string? GroupVersion(string group){lock(gate)return LatestId(group);}

    public void ManualGroups(string source,string[] groups)=>Write(()=>
    {
        var s=Get(source);
        Require(!s.AutoGroup,"请先关闭自动选组");
        SetManual(s,groups);
    });

    public void AssignSession(string source,string session,string? group)=>Write(()=>
    {
        var s=Get(source);
        Require(!s.AutoGroup && s.Reviewed && !s.Paused && One("""
            SELECT 1 FROM branches WHERE source=$0 AND session=$1 AND last>$2 AND first<=$3 LIMIT 1
            """,source,session,Now-3600000,Now)!=null,"会话已结束或来源状态已改变");
        string? version=null;
        if(group!=null)
        {
            Require(s.ManualGroups?.Contains(group)==true,"请先勾选价格组");
            version=ActiveEdition(LatestId(group)!).Id;
        }
        SetAssignment(session,version,Now);
        Put(source,s with {Revision=s.Revision+1});
    });
}
