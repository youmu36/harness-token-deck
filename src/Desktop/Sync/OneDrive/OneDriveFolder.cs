using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using static Deck.Rules;

namespace Deck;

// Optional transport for an already configured OneDrive client. The ledger itself must never reside here.
internal sealed class OneDriveFolder : ISyncStore,IPartCleanup,ICloudIndex
{
    sealed record Marker(int Schema,string Space,string Environment);
    readonly string root;
    internal string Space {get;private set;}="";
    internal string EnvironmentName {get;}
    internal string Folder=>root;
    internal OneDriveFolder(string personal,string environment,string? run=null)
    {
        Require(environment is "production" or "test" && (run==null || environment=="test" && SyncFormat.ValidId(run)));
        Require(Path.IsPathFullyQualified(personal) && Directory.Exists(personal) &&
            new DirectoryInfo(personal).LinkTarget==null,"本机 OneDrive 目录不可用");
        EnvironmentName=environment;
        root=Path.Combine(Path.GetFullPath(personal),"Harness Token Deck "+(environment=="test"?"Tests":"Sync")+
            (run==null?"":" "+run));
    }
    internal async Task Open(string? expected,CancellationToken ct)
    {
        if(expected==null)Directory.CreateDirectory(root);
        Require(Directory.Exists(root),"原同步目录不可用，请检查 OneDrive 客户端");
        var marker=Resolve("space.json");
        if(!File.Exists(marker) && expected==null)
        {
            Require(!Directory.EnumerateFileSystemEntries(root).Any(),"已有文件但找不到同步标识，已停止初始化");
            var initial=new Marker(SyncFormat.SpaceSchema,Guid.NewGuid().ToString("N"),EnvironmentName);
            try{await CreateAsync("space.json",SyncFormat.Encode(initial),ct);}
            catch(SyncCollisionException){ }
        }
        Space=await CheckMarker(expected,ct);
    }
    async Task<string> CheckMarker(string? expected,CancellationToken ct)
    {
        Require(!Directory.EnumerateFiles(root,"space*.json").Any(file=>
            !Path.GetFileName(file).Equals("space.json",StringComparison.OrdinalIgnoreCase)),
            "发现多份同步空间标识，请先处理 OneDrive 冲突副本");
        var data=SyncFormat.Decode<Marker>(await ReadAsync("space.json",ct));
        Require(data.Environment==EnvironmentName && data.Schema==SyncFormat.SpaceSchema && SyncFormat.ValidId(data.Space) &&
            (expected==null || expected==data.Space),"同步空间发生变化，请重新核对");
        return data.Space;
    }
    string Resolve(string relative)
    {
        var segments=relative.Split('/');
        Require(relative.Length is >0 and <400 && segments.Length<=4 &&
            segments.All(s=>s.Length is >0 and <200 && s is not ("." or "..") &&
                s.All(c=>char.IsAsciiLetterOrDigit(c) || c is >= '\u4e00' and <= '\u9fff' || c is '_' or '-' or '.')),"同步文件名不受支持");
        var path=root;
        Require(new DirectoryInfo(root).LinkTarget==null,"同步目录不能是链接");
        foreach(var segment in segments)
        {
            path=Path.Combine(path,segment);
            FileSystemInfo file=Directory.Exists(path)?new DirectoryInfo(path):new FileInfo(path);
            Require(file.LinkTarget==null,"同步文件不能指向其他位置");
        }
        return path;
    }

    public Task<SyncPage> ListAsync(string folder,string? cursor,CancellationToken cancel)
    {
        Require((folder=="commits" || folder=="wallets-v5" || folder=="wallets-v6") && cursor==null);
        var path=Resolve(folder);
        if(!Directory.Exists(path))return Task.FromResult(new SyncPage([],null));
        var items=new List<SyncObject>();
        foreach(var file in new DirectoryInfo(path).EnumerateFiles("*.json"))
        {
            cancel.ThrowIfCancellationRequested();
            Require(file.LinkTarget==null && items.Count<100000,"同步目录包含链接或清单过多");
            items.Add(new(file.Name,file.Name,file.Length));
        }
        return Task.FromResult(new SyncPage(items.ToArray(),null));
    }

    public async Task<byte[]> ReadAsync(string path,CancellationToken cancel)
    {
        var name=Resolve(path);
        await using var stream=new FileStream(name,FileMode.Open,FileAccess.Read,FileShare.Read,8192,true);
        Require(stream.Length is >0 and <=SyncFormat.MaxPart,"文件未同步完成或超过限制");
        var data=new byte[stream.Length];
        await stream.ReadExactlyAsync(data,cancel);
        return data;
    }
    public async Task DeleteOrphanAsync(OrphanPart part,CancellationToken ct)
    {
        Require(part.Path.StartsWith("parts/",StringComparison.Ordinal) && Space.Length>0);
        await CheckMarker(Space,ct);
        var name=Resolve(part.Path);
        await using var input=new FileStream(name,FileMode.Open,FileAccess.Read,FileShare.Delete,8192,true);
        Require(input.Length is >0 and <=SyncFormat.MaxPart);
        var hash=await System.Security.Cryptography.SHA256.HashDataAsync(input,ct);
        Require(Convert.ToHexString(hash)==part.Digest && Resolve(part.Path)==name,"文件版本已变化");
        await CheckMarker(Space,ct);
        ct.ThrowIfCancellationRequested();
        File.Delete(name);
    }

    public async Task CreateAsync(string path,byte[] content,CancellationToken cancel)
    {
        var target=Resolve(path);
        Require(Directory.Exists(root) && (path=="space.json" || Space.Length>0 && File.Exists(Resolve("space.json"))),
            "未找到当前空间标识，请检查 OneDrive 客户端后重新连接");
        Require(content.Length is >0 and <=SyncFormat.MaxPart);
        if(path!="space.json")await CheckMarker(Space,cancel);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary=target+"-"+Guid.NewGuid().ToString("N")+".partial";
        try
        {
            await using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,8192,true))
            {
                await stream.WriteAsync(content,cancel);
                stream.Flush(true);
            }
            cancel.ThrowIfCancellationRequested();
            Require(Resolve(path)==target);
            if(path.StartsWith("commits/",StringComparison.Ordinal))await CheckMarker(Space,cancel);
            File.Move(temporary,target,false);
        }
        catch(IOException) when(File.Exists(target)){throw new SyncCollisionException();}
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
}
