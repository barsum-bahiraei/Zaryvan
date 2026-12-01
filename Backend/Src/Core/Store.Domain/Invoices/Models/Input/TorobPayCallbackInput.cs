namespace Store.Domain.Invoices.Models.Input;

public class TorobPayCallbackInput
{
    public string? TransactionId { get; set; }
    public string? State { get; set; }
    public long? Amount { get; set; }
}
