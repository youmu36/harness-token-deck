sealed class FakeSite(Func<string,string> fixture):HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel)
    {
        var path=req.RequestUri!.AbsolutePath;
        if(req.Method!=HttpMethod.Get || (req.Headers.Authorization==null)!=(path=="/api/status")) throw new Exception("wrong request");
        var json=path switch
        {
            "/api/status"=>File.ReadAllText(fixture("remote/newapi/status.json")),
            "/api/user/self"=>File.ReadAllText(fixture("remote/newapi/user-self.json")),
            "/v1/usage"=>File.ReadAllText(fixture("remote/sub2api/usage.json")),
            "/user/balance"=>"""{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"60"},{"currency":"USD","total_balance":"3.89"}]}""",
            _=>throw new InvalidDataException()
        };
        return Task.FromResult(new HttpResponseMessage { Content=new StringContent(json) });
    }
}
