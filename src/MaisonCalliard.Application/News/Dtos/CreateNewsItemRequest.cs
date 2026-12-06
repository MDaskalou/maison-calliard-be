namespace MaisonCalliard.Application.News.Dtos;

public sealed class CreateNewsItemRequest
{
    public string TitleSe { get; set; } = string.Empty;
    public string TitleEn { get; set; } = string.Empty;
    public string? SubtitleSe { get; set; }
    public string? SubtitleEn { get; set; }
    public string? Link { get; set; }
}
