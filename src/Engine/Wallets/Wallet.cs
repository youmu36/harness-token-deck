namespace Deck;

public record Wallet(decimal Opening, decimal PastCredit, decimal PastSpent, decimal Credit = 0, decimal Gift = 0, decimal Spent = 0, decimal Adjust = 0, long Missing = 0, decimal SpendingCorrection = 0, decimal? ObservedBalance=null,decimal DeviceAdjustment=0)
{
    public decimal TotalCredit => PastCredit + Credit;
    public decimal NetSpent => Spent + SpendingCorrection;
    public decimal TotalSpent => PastSpent + NetSpent;
    public decimal Balance => ObservedBalance??(Opening + Credit + Gift - Spent + Adjust);
}
public record Movement(string Id, string Provider, string Day, string Kind, decimal Amount, decimal Credit = 0, decimal? Paid = null, string? Unit = null, string? Note = null, long At=0, decimal? Before=null, decimal? After=null, decimal? BalanceDelta=null,bool Synced=false,long Revision=0,string? Period=null,string? Origin=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool DefaultPaid=false)
{
    public decimal Gift => Kind is "入账" or "远程赠送" or "远程混合" ? Amount - Credit : 0;
}
