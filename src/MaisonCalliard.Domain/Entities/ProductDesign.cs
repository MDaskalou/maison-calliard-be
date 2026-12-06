namespace MaisonCalliard.Domain.Entities;

public sealed class ProductDesign
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? NameSe { get; set; }
    public string? NameEn { get; set; }
    public string ImageUrl { get; set; } = string.Empty;
    public string ImagePosition { get; set; } = "50% 50%";
    public bool IsAvailable { get; set; } = true;
    public int SortOrder { get; set; }
}
