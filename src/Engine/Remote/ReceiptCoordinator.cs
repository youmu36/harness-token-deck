namespace Deck;

public sealed class ReceiptCoordinator(Ledger ledger,TimeProvider time,
    Func<ReceiptRun,CancellationToken,Task<ReceiptBatch>> read):IAsyncDisposable
{
    readonly object gate=new();
    readonly CancellationTokenSource stop=new();
    ITimer? timer;
    Task task=Task.CompletedTask;
    CancellationTokenSource? request;
    ReceiptRun? current;
    bool stopped;
    public event Action? Changed;
    public bool Busy=>!task.IsCompleted;
    internal Task Completion {get{lock(gate)return task;}}

    public void Start()
    {
        ledger.ReceiptsQueued+=Schedule;
        ledger.ScheduleChanged+=Schedule;
        Schedule();
    }
    void Schedule()
    {
        lock(gate)
        {
            if(stopped)return;
            if(current!=null && !ledger.ReceiptCurrent(current))request?.Cancel();
            if(request!=null)return;
            if(ledger.NextReceipt() is not long due)
            {
                timer?.Dispose();timer=null;return;
            }
            timer??=time.CreateTimer(_=>Tick(),null,Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan);
            timer.Change(TimeSpan.FromMilliseconds(Math.Max(1,due-ledger.Now)),Timeout.InfiniteTimeSpan);
        }
    }
    internal void Tick()
    {
        lock(gate)
        {
            if(stopped || request!=null)return;
            request=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            task=Task.Run(()=>Run(request));
        }
    }

    async Task Run(CancellationTokenSource lifetime)
    {
        try
        {
            var run=ledger.ClaimReceipt();
            if(run==null)return;
            lock(gate)current=run;
            if(!ledger.ReceiptCurrent(run))return;
            lifetime.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var batch=await read(run,lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
                ledger.FinishReceipt(run,batch);
            }
            catch(Exception ex)
            {
                var issue=ex switch
                {
                    OperationCanceledException when stop.IsCancellationRequested=>"退出时中断，请手动重查",
                    OperationCanceledException or TimeoutException=>"到账核对超时，请手动重查",
                    HttpRequestException {StatusCode:{} status}=>$"明细站点返回 HTTP {(int)status}，请检查权限",
                    HttpRequestException=>"明细连接失败，请检查网络并手动重查",
                    InvalidDataException {Message:RemoteClient.NewLoginRequired or RemoteClient.SubLoginRequired}=>"明细授权失效，请重新登录",
                    InvalidDataException {Message:RemoteClient.VerificationRequired or RemoteClient.RenewalUnavailable} site=>site.Message,
                    InvalidDataException e when e.Message is "订单金额格式异常" or "订单缺少到账额度" or
                        "订单分页不完整" or "订单账户不符" or "订单凭据重复" or "未取得订单，兑换需核对" or
                        "区间内存在退款或未完成订单" or "核对账户不符"=>e.Message+"，请复核",
                    System.Text.Json.JsonException or InvalidOperationException or FormatException or KeyNotFoundException
                        =>"站点订单字段缺失或类型异常，请核对页面",
                    _=>"未取得可核实的完整明细，请手动核对"
                };
                ledger.FinishReceipt(run,null,issue);
            }
        }
        finally
        {
            lock(gate){current=null;request=null;lifetime.Dispose();Schedule();}
            if(!stopped)Changed?.Invoke();
        }
    }
    public async ValueTask DisposeAsync()
    {
        ledger.ReceiptsQueued-=Schedule;
        ledger.ScheduleChanged-=Schedule;
        lock(gate){stopped=true;timer?.Dispose();stop.Cancel();}
        try{await Completion;}finally{stop.Dispose();}
    }
}
