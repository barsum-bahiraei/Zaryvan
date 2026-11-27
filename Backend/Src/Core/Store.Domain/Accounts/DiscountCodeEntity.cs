using Store.Domain.Accounts;
using Store.Domain.Invoices;

namespace Store.Domain.Accounts;

public class DiscountCodeEntity : BaseEntity
{
    public string Code { get; set; }
    public decimal? MaxDiscountAmount { get; set; }
    public decimal? DiscountPercentage { get; set; }
    public decimal MinimumPurchaseAmount { get; set; }
    public PaymentMethodEnum? PaymentMethod { get; set; }
    public DateTime? ExpireAt { get; set; }
    public bool IsActive { get; set; }

    public ICollection<UserDiscountCodeEntity> UserDiscountCodes { get; set; }
}
