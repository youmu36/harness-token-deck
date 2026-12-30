using System.Collections.Generic;

namespace Deck;

internal partial class Shell
{
    // A marker is created first. Even a crash between the file write and database commit leaves a recoverable owner.
    sealed record PendingGrant(BindingProposal Proposal,long ExpiresAt);
    readonly object authorizationGate=new();
    readonly Dictionary<string,PendingGrant> grants=[];
    Timer? expiry;

    async Task<LoginResult> VerifyCandidate(BindingProposal proposal,string grant,CancellationToken cancel)
    {
        async Task<LoginResult> Check()
        {
            var reading=await client.QueryCandidate(proposal.Binding,grant,cancel).ConfigureAwait(false);
            var at=ledger.Now;
            var b=proposal.Binding;
            lock(authorizationGate)
            {
                cancel.ThrowIfCancellationRequested();
                var c=ledger.StageWallet(proposal,reading with {At=at});
                try
                {
                    if(b.KeyGroup==null)
                    {
                        File.WriteAllText(KeyPath(b.Id)+".pending","");
                        StoreProtected(b.Id,grant);
                    }
                    grants.Add(c.CandidateId,new(proposal,c.ExpiresAt));
                    ScheduleGrantCleanup();
                    return new("verified","已核对余额，请确认记账方式",c);
                }
                catch
                {
                    ledger.DiscardWalletPreview(c.CandidateId);
                    if(b.KeyGroup==null)ReleaseGrant(b.Id);
                    throw;
                }
            }
        }
        var job=Task.Run(Check,cancel);
        jobs.Add(job);
        try{return await job;}
        finally{jobs.Remove(job);}
    }

    async Task<WalletCandidate> RefreshCandidate(string id)
    {
        PendingGrant pending;
        lock(authorizationGate)
        {
            pending=grants.GetValueOrDefault(id)??throw new InvalidDataException("账户核对已过期，请重新登录");
        }
        var proposal=pending.Proposal;
        var b=proposal.Binding;
        var secret=Unlock(proposal.ExpectedFile??b.Id);
        var reading=await client.QueryCandidate(b,secret,ending.Token);
        lock(authorizationGate)
        {
            Rules.Require(grants.ContainsKey(id),"登录已取消");
            var candidate=ledger.StageWallet(proposal,reading with {At=ledger.Now});
            ledger.DiscardWalletPreview(id);
            grants.Remove(id);
            grants.Add(candidate.CandidateId,new(proposal,candidate.ExpiresAt));
            ScheduleGrantCleanup();
            return candidate;
        }
    }

    void ReleaseGrant(string id)
    {
        try
        {
            if(!ledger.OwnsAuthorization(id))File.Delete(KeyPath(id));
            File.Delete(KeyPath(id)+".pending");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            if(!closing)Dispatcher.InvokeAsync(()=>Post(new {cleanup="授权文件清理未完成，请检查目录权限"}));
        }
    }

    void CleanupPendingFiles()
    {
        foreach(var path in Directory.EnumerateFiles(home,"*.protected.pending"))
        {
            var id=Path.GetFileName(path).Split('.')[0];
            if(Guid.TryParseExact(id,"N",out _) && path==KeyPath(id)+".pending")ReleaseGrant(id);
        }
    }

    void ScheduleGrantCleanup()
    {
        if(grants.Count==0){expiry?.Dispose();expiry=null;return;}
        expiry??=new Timer(_=>ExpireGrants(false));
        expiry.Change(TimeSpan.FromMilliseconds(Math.Max(1,grants.Values.Min(x=>x.ExpiresAt)-ledger.Now)),Timeout.InfiniteTimeSpan);
    }
    void ExpireGrants(bool all)
    {
        lock(authorizationGate)
        {
            if(closing && !all)return;
            foreach(var item in grants.Where(p=>all || p.Value.ExpiresAt<=ledger.Now).ToArray())DiscardWallet(item.Key);
            ScheduleGrantCleanup();
        }
    }
    void DiscardWallet(string id)
    {
        lock(authorizationGate)
        {
            ledger.DiscardWalletPreview(id);
            if(grants.Remove(id,out var pending) && pending.Proposal.Binding.KeyGroup==null)
            {
                var binding=pending.Proposal.Binding;
                if(binding.LoginProfile is {} profile && ledger.Remote(binding.Provider)?.LoginProfile!=profile)
                    Dispatcher.InvokeAsync(()=>{_=QueueProfileCleanup(profile,login:true);});
                ReleaseGrant(binding.Id);
            }
            ScheduleGrantCleanup();
        }
    }

    WalletCommit CommitWallet(ConfirmInput input)
    {
        lock(authorizationGate)
        {
            var owner=ledger.PreviewOwner(input.PreviewId);
            var before=owner==null?null:ledger.Remote(owner.Value.Provider);
            if(owner?.Candidate is {} candidate)
            {
                Rules.Require(grants.TryGetValue(candidate,out var pending),"账户核对已失效，请重新登录");
                if(pending!.Proposal.Binding.KeyGroup==null)_=Unlock(pending.Proposal.Binding.Id);
            }
            var legacy=owner==null?null:ledger.WebAccount(owner.Value.Provider);
            var result=ledger.ConfirmWallet(input);
            if(legacy!=null && ledger.WebAccount(legacy.Provider)==null)Dispatcher.InvokeAsync(()=>{_=QueueProfileCleanup(legacy.Id);});
            if(before?.LoginProfile is {} oldProfile && ledger.Remote(before.Provider)?.LoginProfile!=oldProfile)
                Dispatcher.InvokeAsync(()=>{_=QueueProfileCleanup(oldProfile,login:true);});
            if(before!=null && ledger.Remote(before.Provider)==null)Dispatcher.InvokeAsync(()=>ClearLoginProfile(before.Provider));
            if(owner?.Candidate is {} id)DiscardWallet(id);
            if(before is {KeyGroup:null} && ledger.Remote(before.Provider)?.Id!=before.Id)ReleaseGrant(before.Id);
            return result;
        }
    }
}
