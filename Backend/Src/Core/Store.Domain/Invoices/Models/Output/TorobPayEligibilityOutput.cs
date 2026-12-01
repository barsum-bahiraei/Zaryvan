namespace Store.Domain.Invoices.Models.Output;

public class TorobPayEligibilityOutput
{
    public bool Eligible { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}
