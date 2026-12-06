namespace MaisonCalliard.Application.Products.Dtos;

public sealed class ProductDesignDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? NameSe { get; set; }
    public string? NameEn { get; set; }
    public string ImageUrl { get; set; } = string.Empty;
    public string ImagePosition { get; set; } = "50% 50%";
    public bool IsAvailable { get; set; }
    public int SortOrder { get; set; }
}

public sealed class SaveProductDesignRequest
{
    public string Name { get; set; } = string.Empty;
    public string? NameSe { get; set; }
    public string? NameEn { get; set; }
    public string ImagePosition { get; set; } = "50% 50%";
    public bool IsAvailable { get; set; } = true;
    public int SortOrder { get; set; }
}

public sealed class SetDesignAvailabilityRequest
{
    public bool IsAvailable { get; set; }
}
