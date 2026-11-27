using Store.Domain.Invoices;

namespace Store.Domain.Accounts.Models.Output;

public class DiscountCodeListOutput
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public decimal? MaxDiscountAmount { get; set; }
    public decimal? DiscountPercentage { get; set; }
    public decimal MinimumPurchaseAmount { get; set; }
    public PaymentMethodEnum? PaymentMethod { get; set; }
    public DateTime? ExpireAt { get; set; }
    public bool IsActive { get; set; }
    public int AssignedUserCount { get; set; }
    public int UsedUserCount { get; set; }
}

public class DiscountCodeOutput
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public decimal? MaxDiscountAmount { get; set; }
    public decimal? DiscountPercentage { get; set; }
    public decimal MinimumPurchaseAmount { get; set; }
    public PaymentMethodEnum? PaymentMethod { get; set; }
    public DateTime? ExpireAt { get; set; }
    public bool IsActive { get; set; }
    public List<DiscountCodeUserOutput> Users { get; set; } = [];
}

public class DiscountCodeUserOutput
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string PhoneNumber { get; set; } = string.Empty;
    public bool IsUsed { get; set; }
    public DateTime? UsedAt { get; set; }
}
