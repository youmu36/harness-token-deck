using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Text.Json;
using static Deck.Rules;

namespace Deck;

internal sealed class GraphStore(GraphRequests graph,string environment):ISyncStore,IPartCleanup,ICloudIndex
{
    readonly Dictionary<string,string> directories=new(StringComparer.Ordinal);
    internal string RootId {get;private set;}="";
    internal string Space {get;private set;}="";
    const string SpaceFile="space.json";
    sealed record Marker(int Schema,string Space,string Environment);

    internal async Task Open(string? expectedRoot,string? expectedSpace,CancellationToken ct)
    {
        Require(environment is "test" or "production");
        var root=await graph.Json(HttpMethod.Get,"special/approot?$select=id,folder",null,ct);
        var id=FolderId(root);
        Require(expectedRoot==null || expectedRoot==id,"应用文件夹已变化，请核对原空间后重新连接");
        RootId=id;
        directories.Clear();
        var initial=expectedRoot==null && expectedSpace==null;
        var folder=await Folder(id,"deck-v2-"+environment,initial,ct);
        directories[""]=folder;
        byte[] bytes;
        try{bytes=await ReadAsync(SpaceFile,ct);}
        catch(FileNotFoundException) when(initial)
        {
            var children=await graph.Json(HttpMethod.Get,$"items/{folder}/children?$select=name&$top=1",null,ct);
            Require(children.GetProperty("value").GetArrayLength()==0 && !children.TryGetProperty("@odata.nextLink",out _),
                "已有文件但找不到同步标识，请等待 OneDrive 完成同步或恢复原目录");
            var marker=new Marker(SyncFormat.SpaceSchema,Guid.NewGuid().ToString("N"),environment);
            try{await CreateAsync(SpaceFile,SyncFormat.Encode(marker),ct);}catch(SyncCollisionException){ }
            bytes=await ReadAsync(SpaceFile,ct);
        }
        var found=SyncFormat.Decode<Marker>(bytes);
        Require(found.Schema==SyncFormat.SpaceSchema && SyncFormat.ValidId(found.Space) && found.Environment==environment &&
            (expectedSpace==null || expectedSpace==found.Space),"同步空间已改变，已停止上传");
        Space=found.Space;
    }

    static string FolderId(JsonElement item)
    {
        var id=item.GetProperty("id").GetString();
        Require(id is {Length:>0 and <=512} && item.TryGetProperty("folder",out _),"应用文件夹标识异常");
        return Uri.EscapeDataString(id!);
    }
    static void Validate(string name)=>Require(name.Length is >0 and <=240 && name is not ("." or "..") &&
        name.All(c=>char.IsAsciiLetterOrDigit(c) || c is >= '\u4e00' and <= '\u9fff'||c is '-' or '_' or '.'),"同步路径异常");
    async Task<string> Folder(string parent,string name,bool create,CancellationToken ct)
    {
        Validate(name);
        var url=$"items/{parent}:/{name}?$select=id,folder";
        try{return FolderId(await graph.Json(HttpMethod.Get,url,null,ct));}
        catch(FileNotFoundException) when(create)
        {
            var body=new Dictionary<string,object>{{"name",name},{"folder",new {}},{"@microsoft.graph.conflictBehavior","fail"}};
            try{return FolderId(await graph.Json(HttpMethod.Post,$"items/{parent}/children",body,ct));}
            catch(SyncCollisionException){return FolderId(await graph.Json(HttpMethod.Get,url,null,ct));}
        }
    }
    async Task<string> DirectoryId(string path,bool create,CancellationToken ct)
    {
        if(directories.TryGetValue(path,out var cached))return cached;
        var index=path.LastIndexOf('/');
        var parent=index<0?"":path[..index];
        var name=path[(index+1)..];
        Validate(name);
        var parentId=await DirectoryId(parent,create,ct);
        return directories[path]=await Folder(parentId,name,create,ct);
    }

    public async Task<SyncPage> ListAsync(string folder,string? cursor,CancellationToken cancel)
    {
        Require((folder=="commits" || folder=="wallets-v5" || folder=="wallets-v6"));
        string parent;
        try{parent=await DirectoryId(folder,false,cancel);}
        catch(FileNotFoundException){return new([],null);}
        var path=cursor??$"items/{parent}/children?$select=id,name,size,file&$top=200";
        var result=await graph.Json(HttpMethod.Get,path,null,cancel);
        var items=result.GetProperty("value").EnumerateArray().Where(x=>x.TryGetProperty("file",out _)).Select(x=>
            new SyncObject(x.GetProperty("name").GetString()!,x.GetProperty("id").GetString()!,x.GetProperty("size").GetInt64())).ToArray();
        return new(items,result.TryGetProperty("@odata.nextLink",out var next)?next.GetString():null);
    }

    async Task<string> Item(string path,bool create,CancellationToken ct)
    {
        Require(path.Length is >0 and <=400 && !path.StartsWith('/') && path.Count(c=>c=='/')<=3);
        var slash=path.LastIndexOf('/');
        var name=path[(slash+1)..];
        Validate(name);
        var parent=await DirectoryId(slash<0?"":path[..slash],create,ct);
        return $"items/{parent}:/{Uri.EscapeDataString(name)}:/";
    }
    public async Task<byte[]> ReadAsync(string path,CancellationToken cancel)=>
        await graph.Download(await Item(path,false,cancel)+"content",cancel);
    public async Task DeleteOrphanAsync(OrphanPart part,CancellationToken ct)
    {
        Require(part.Path.StartsWith("parts/",StringComparison.Ordinal));
        var path=await Item(part.Path,false,ct);
        var item=await graph.Json(HttpMethod.Get,path.TrimEnd('/')+"?$select=id,eTag,file",null,ct);
        var id=item.GetProperty("id").GetString();
        var tag=item.GetProperty("eTag").GetString();
        Require(!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(tag) && item.TryGetProperty("file",out _));
        var key="items/"+Uri.EscapeDataString(id!);
        var bytes=await graph.Download(key+"/content",ct);
        Require(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))==part.Digest,"文件版本已变化");
        using var response=await graph.Send(HttpMethod.Delete,key,null,ct,tag);
        Require(response.IsSuccessStatusCode,"云端未确认清理");
    }
    public async Task CreateAsync(string path,byte[] content,CancellationToken cancel)=>
        await graph.Upload(await Item(path,true,cancel)+"createUploadSession",content,cancel);
}
