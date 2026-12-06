namespace MaisonCalliard.Domain.Entities;

public sealed class CartItem
{
    // Historical values, independent of the current catalogue and its lifetime.
    public Guid? DesignId { get; set; }
    public string? DesignName { get; set; }
    public string? DesignNameSe { get; set; }
    public string? DesignNameEn { get; set; }
    public string? DesignImageUrl { get; set; }
    public string? DesignImagePosition { get; set; }
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public string CartId { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public string OptionLabel { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public int Quantity { get; set; }
    public decimal TaxRate { get; set; }
    /// <summary>false = unpaid add-on after online payment (collect at register).</summary>
    public bool IsPaid { get; set; } = true;
}
