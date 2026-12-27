using Deck;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

sealed class GraphChecks : HttpMessageHandler
{
    int roots,renewals,throttle,puts;
    bool stale,forbidden,badLink,noMarker,occupied;
    string space=Ledger.Id();
    readonly List<string> calls=[];
    public static async Task Run(Action<bool,string> check)
    {
        using var fake=new GraphChecks();
        using var client=new HttpClient(fake);
        var graph=new GraphRequests(client,(renew,_)=>{
            if(renew)fake.renewals++;
            return Task.FromResult(renew?"renewed":"test");
        });
        var store=new GraphStore(graph,"test");
        await store.Open(null,null,default);
        check(fake.renewals==1 && store.Space==fake.space && fake.roots==3,"Graph 401 permits a single silent renewal through a subsequent 503 retry");
        var page=await store.ListAsync("commits",null,default);
        var second=await store.ListAsync("commits",page.Continuation,default);
        check(page.Continuation!=null && second.Continuation==null && second.Items.Length==1 && fake.throttle==2,
            "Graph follows safe nextLink after 429 and observes Retry-After");
        await store.CreateAsync("commits/a.json",[1,2,3],default);
        try{await store.CreateAsync("commits/a.json",[1,2,3],default);throw new Exception("replaced file");}
        catch(SyncCollisionException){check(fake.puts==2,"Graph create-only transfer rejects an existing immutable object");}
        fake.badLink=true;
        try{await store.ReadAsync("commits/b.json",default);throw new Exception("signed host");}
        catch(InvalidDataException){check(!fake.calls.Any(s=>s.Contains("outside.invalid")),"unsafe signed target never requested");}
        try{await store.ListAsync("commits","https://outside.invalid/?private",default);throw new Exception("pagination host");}
        catch(InvalidDataException){check(true,"invalid continuation never receives account headers");}
        fake.forbidden=true;
        try{await store.ListAsync("commits",null,default);throw new Exception("permission");}
        catch(InvalidDataException e){check(!e.Message.Contains("private") && fake.renewals==1,"Graph 403 sanitized, no expanded permission retry");}
        fake.forbidden=false;fake.badLink=false;fake.noMarker=true;fake.occupied=true;
        try{await store.Open("root",fake.space,default);throw new Exception("lost space marker");}
        catch(FileNotFoundException){check(fake.puts==2,"an existing Graph connection cannot recreate its missing marker");}
        try{await store.Open(null,null,default);throw new Exception("unmarked directory");}
        catch(InvalidDataException){check(fake.puts==2,"Graph rejects unmarked nonempty folders before starting an upload");}
        fake.occupied=false;
        await store.Open(null,null,default);
        check(fake.puts==3 && store.Space==fake.space,"only an empty Graph folder can initialize a new marker");
        fake.stale=true;
        try{await store.Open("root",fake.space,default);throw new Exception("changed root");}
        catch(InvalidDataException){check(fake.puts==3,"changed root cannot silently recreate a space");}
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var uri=request.RequestUri!;
        calls.Add(uri.Host);
        var path=uri.AbsolutePath;
        HttpResponseMessage Reply(object data)=>new(HttpStatusCode.OK){Content=JsonContent.Create(data)};
        if(uri.Host!="graph.microsoft.com")
        {
            if(request.Headers.Authorization!=null || uri.Host!="mock.1drv.com")throw new Exception("Graph authorization leaked");
            if(request.Method==HttpMethod.Put)
            {
                if(noMarker)
                {
                    puts++;
                    if(occupied)throw new Exception("tried to write into an unmarked folder");
                    var data=await request.Content!.ReadAsByteArrayAsync(ct);
                    using var marker=JsonDocument.Parse(data);
                    space=marker.RootElement.GetProperty("space").GetString()!;
                    noMarker=false;
                    return Reply(new {size=data.Length});
                }
                if(request.Content?.Headers.ContentRange?.Length!=3)throw new Exception("invalid upload range");
                return ++puts==1?Reply(new {size=3}):new(HttpStatusCode.Conflict);
            }
            return new(HttpStatusCode.OK){Content=new ByteArrayContent(SyncFormat.Encode(new {schema=1,space,environment="test"}))};
        }
        if(request.Headers.Authorization==null)throw new Exception("Graph authorization absent");
        if(forbidden)return new(HttpStatusCode.Forbidden){Content=new StringContent("private detail")};
        if(path.EndsWith("/special/approot"))
        {
            if(++roots==1)return new(HttpStatusCode.Unauthorized);
            if(roots==2)
            {
                var busy=new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                busy.Headers.RetryAfter=new(TimeSpan.Zero);
                return busy;
            }
            return Reply(new {id=stale?"new":"root",folder=new {}});
        }
        if(path.EndsWith(":/deck-v2-test") || path.EndsWith(":/commits"))return Reply(new {id="test",folder=new {}});
        if(path.EndsWith(":/content"))
        {
            if(noMarker && path.EndsWith(":/space.json:/content"))return new(HttpStatusCode.NotFound);
            var r=new HttpResponseMessage(HttpStatusCode.Redirect);
            r.Headers.Location=new Uri(badLink?"https://outside.invalid/?private":"https://mock.1drv.com/?temporary");
            return r;
        }
        if(path.EndsWith("/children"))
        {
            if(noMarker)return Reply(new {value=occupied?new[]{new {name="parts"}}:[]});
            if(!uri.Query.Contains("next"))
            {
                if(++throttle==1)
                {
                    var throttled=new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    throttled.Headers.RetryAfter=new(TimeSpan.Zero);return throttled;
                }
                return Reply(new Dictionary<string,object>{{"value",Array.Empty<object>()},
                    {"@odata.nextLink",GraphRequests.Base+"items/test/children?next=2"}});
            }
            return Reply(new {value=new[]{new {name="entry.json",id="id",size=5,file=new {}}}});
        }
        if(path.EndsWith(":/createUploadSession"))
        {
            if(!(await request.Content!.ReadAsStringAsync(ct)).Contains("fail"))throw new Exception("conflict not protected");
            return Reply(new {uploadUrl="https://mock.1drv.com/?upload"});
        }
        throw new Exception("Unexpected Graph endpoint");
    }
}
