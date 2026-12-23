using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using System.Collections.Generic;
using System.Net.Http;

namespace Deck;

internal partial class Shell
{
    sealed class SharedRead(CancellationTokenSource stop,Task<string> task)
    {
        public readonly CancellationTokenSource Stop=stop;
        public readonly Task<string> Task=task;
        public int Subscribers;
    }
    sealed class Reading(SharedRead work)
    {
        public readonly SharedRead Work=work;
        public int Waiting;
        public bool Superseded;
    }
    readonly Dictionary<string,Reading> queries=[];
    readonly Dictionary<string,SharedRead> inFlight=[];
    void DropRead(string key)
    {
        if(!queries.Remove(key,out var previous))return;
        previous.Superseded=true;
        if(--previous.Work.Subscribers==0 && !previous.Work.Task.IsCompleted)
            previous.Work.Stop.Cancel();
    }
    async Task ReadQuery(int id,string method,JsonElement args,string scope)
    {
        // Separate consumers can share a detached result. Retiring one subscriber never cancels another.
        var key=method+"/"+scope;
        var signature=method+" "+args.GetRawText();
        if(!inFlight.TryGetValue(signature,out var work) || work.Stop.IsCancellationRequested || work.Task.IsCompleted)
        {
            var stop=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
            var snapshot=args.Clone();
            var task=Task.Run(()=>{
                var value=ReadDispatch(method,snapshot,stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                return JsonSerializer.Serialize(value,Wire);
            },stop.Token);
            inFlight[signature]=work=new(stop,task);
            jobs.Add(task);
        }
        // Same lane and parameters may have more than one awaiting request id.
        var current=queries.GetValueOrDefault(key);
        if(current?.Work!=work)
        {
            DropRead(key);
            queries[key]=current=new(work);
            work.Subscribers++;
        }
        current.Waiting++;
        var token=work.Stop.Token;
        try
        {
            var json=await work.Task;
            if(current.Superseded){Post(new {id,cancelled=true});return;}
            token.ThrowIfCancellationRequested();
            if(!closing && view?.CoreWebView2 is {} web)
                web.PostWebMessageAsJson("{\"id\":"+id+",\"value\":"+json+"}");
        }
        catch(Exception) when(current.Superseded || token.IsCancellationRequested){Post(new {id,cancelled=true});}
        finally
        {
            if(--current.Waiting==0 && queries.GetValueOrDefault(key)==current)DropRead(key);
            if(inFlight.GetValueOrDefault(signature)==work)inFlight.Remove(signature);
            if(jobs.Remove(work.Task))work.Stop.Dispose();
        }
    }
    void CancelQueries()
    {
        foreach(var key in queries.Keys.ToArray())DropRead(key);
    }
}
