namespace Deck.Sources;

// Notification callbacks never inspect the source or start a scan. Drain only at a scan boundary.
internal sealed class Discovery : IDisposable
{
    readonly object gate=new();
    readonly List<FileSystemWatcher> watchers=[];
    readonly string source,root;
    readonly List<string> roots;
    readonly HashSet<string> changed=new(StringComparer.OrdinalIgnoreCase);
    bool failed;
    bool full=true;
    long verified;
    const int MaxHints=4096;

    public Discovery(string source,string root,List<string> roots)
    {
        this.source=source;
        this.root=root;
        this.roots=roots;
        try
        {
            foreach(var dir in roots)
            {
                var w=new FileSystemWatcher(dir)
                {
                    IncludeSubdirectories=true,
                    NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.Size|NotifyFilters.LastWrite
                };
                watchers.Add(w);
                w.Created+=Change;
                w.Changed+=Change;
                w.Deleted+=Change;
                w.Renamed+=Rename;
                w.Error+=(_,_)=>{lock(gate) failed=true;};
                w.EnableRaisingEvents=true;
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            Dispose();
            failed=true;
        }
    }
    public bool Valid(List<string> paths)
    {
        lock(gate)return !failed && paths.SequenceEqual(roots,StringComparer.OrdinalIgnoreCase);
    }
    void Rename(object sender,RenamedEventArgs e)
    {
        Hint(e.OldFullPath,true);
        Hint(e.FullPath,true);
    }
    void Change(object sender,FileSystemEventArgs e)=>Hint(e.FullPath,e.ChangeType==WatcherChangeTypes.Created);
    void Hint(string path,bool possibleDirectory)
    {
        if(!FileDiscovery.Accepts(source,path) && !possibleDirectory)return;
        lock(gate)
        {
            if(full)return;
            if(changed.Count>=MaxHints){full=true;changed.Clear();}
            else changed.Add(path);
        }
    }
    public void Recheck(){lock(gate)full=true;}
    public void Retain(string path)=>Hint(path,false);
    public (IEnumerable<Boundary> Files,bool Full) Drain(bool manual,long now,CancellationToken cancel)
    {
        string[] paths;
        bool all;
        lock(gate)
        {
            all=manual || failed || full || now<verified || now-verified>=600000;
            paths=all?[]:changed.ToArray();
            changed.Clear();
            full=false;
        }
        List<Boundary> files=[];
        foreach(var path in paths)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                var attrs=File.GetAttributes(path);
                if(attrs.HasFlag(FileAttributes.ReparsePoint))continue;
                if(attrs.HasFlag(FileAttributes.Directory)){all=true;break;}
                if(!FileDiscovery.Accepts(source,path))continue;
                // Apply the same depth and link rules as recursive discovery.
                var parent=Path.GetDirectoryName(path);
                int depth=0;
                while(parent!=null && !roots.Contains(parent,StringComparer.OrdinalIgnoreCase))
                {
                    if(++depth>32 || File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint)){parent=null;break;}
                    parent=Path.GetDirectoryName(parent);
                }
                if(parent!=null)files.Add(FileDiscovery.Freeze(path));
            }
            catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException){ }
        }
        if(all)
        {
            verified=now;
            return (FileDiscovery.Enumerate(source,root,cancel),true);
        }
        return (files,false);
    }
    public void Dispose()
    {
        foreach(var watcher in watchers)watcher.Dispose();
        watchers.Clear();
    }
}
