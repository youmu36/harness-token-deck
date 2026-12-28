using Deck;
using System.Text;

static partial class SyncChecks
{
    static void ValidatePayloads(Action<bool,string> check,Action<Action,string> reject)
    {
        var nodes=new[]{"opening","pastCredit","pastSpent","adjustment","correction"}
            .Select(name=>new SharedValue(Ledger.Id(),name,0,[])).ToArray();
        var wallet=new CloudWallet(Ledger.Id(),Ledger.Id(),"test","local","USD",480,null,-1,0,null,null,false,false,nodes);
        var manifest=new SyncManifest(1,Ledger.Id(),Ledger.Id(),Ledger.Id(),1,Ledger.Id(),null,3,"A",[],[wallet]);
        void Validate(SyncManifest value)=>SyncValidation.Manifest(value,manifest.Space,SyncValidation.ManifestPath(value),4);
        var valid=SyncFormat.Decode<SyncManifest>(SyncFormat.Encode(manifest));
        Validate(valid);
        check(valid.Wallets[0].Values.Length==5,"valid manifest round trips through strict parsing");
        void Test(params SharedValue[] extras)=>Validate(manifest with {Wallets=[wallet with {Values=[..nodes,..extras]}]});
        var a=Ledger.Id();var b=Ledger.Id();
        reject(()=>Test(new SharedValue(a,"opening",2,[b])),"missing shared parent");
        reject(()=>Test(new SharedValue(a,"opening",2,[nodes[1].Id])),"cross-field parent");
        reject(()=>Test(new(a,"opening",2,[b]),new(b,"opening",3,[a])),"cycle beside valid root");
        reject(()=>Validate(manifest with {Schema=SyncFormat.Schema+1}),"unsupported cloud version");
        reject(()=>Validate(manifest with {Sequence=2,Parent=manifest.CommitId}),"self-parented commit");
        reject(()=>Validate(manifest with {Files=[new("../bad",1,1,wallet.WalletId,"2026-01")]}),"part outside the publishing lineage");
        reject(()=>SyncFormat.Decode<SharedValue>("{}"u8.ToArray()),"missing required values");
        reject(()=>SyncFormat.Decode<SharedValue>(Encoding.UTF8.GetBytes("""{"id":"x","field":"x","amount":"3","amount":"5","parents":[]}""")),
            "duplicate fields are not last-writer-wins");
        foreach(var text in new[]{"1e2","1.00000000000000000000000000001","+1.00"," 2.1","1,200.50"})
            reject(()=>SyncFormat.Decode<decimal>(Encoding.UTF8.GetBytes("\""+text+"\"")),"non-canonical decimal rejected");
        reject(()=>SharedMerge.Resolve("a","opening",[nodes[0],nodes[0] with {Amount=1}]),"duplicate shared id has two amounts");
    }
}
