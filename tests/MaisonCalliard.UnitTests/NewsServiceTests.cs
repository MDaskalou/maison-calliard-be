using FluentAssertions;
using MaisonCalliard.Application.Files;
using MaisonCalliard.Application.News;
using MaisonCalliard.Application.News.Dtos;
using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Domain.Repositories;
using MaisonCalliard.Domain.ValueObjects;
using Moq;

namespace MaisonCalliard.UnitTests;

public sealed class NewsServiceTests
{
    private readonly Mock<INewsRepository> _newsRepositoryMock = new();
    private readonly Mock<IFileStorageService> _fileStorageMock = new();
    private readonly NewsService _sut;

    public NewsServiceTests()
    {
        _sut = new NewsService(_newsRepositoryMock.Object, _fileStorageMock.Object);
    }

    [Fact]
    public async Task GetAllAsync_ReturnsAllNewsItems()
    {
        // Arrange
        var items = new List<NewsItem>
        {
            new() { Id = Guid.NewGuid(), Title = new LocalizedText { Se = "Titel", En = "Title" }, Subtitle = new LocalizedText { Se = "Sub", En = "Sub" }, ImageUrl = "https://example.com/img.jpg" }
        };
        _newsRepositoryMock.Setup(r => r.GetAllAsync(default)).ReturnsAsync(items);

        // Act
        var result = await _sut.GetAllAsync();

        // Assert
        result.Should().HaveCount(1);
        result[0].Title.Se.Should().Be("Titel");
    }

    [Theory]
    [InlineData(null, null, "", "")]
    [InlineData("", "", "", "")]
    [InlineData(" \t\r\n", "\u00a0", "", "")]
    [InlineData("Svenska", null, "Svenska", "")]
    [InlineData(null, "English", "", "English")]
    [InlineData(" Text ", " English ", " Text ", " English ")]
    public async Task CreateAsync_NormalizesOptionalSubtitlesBeforeStorage(string? se, string? en, string expectedSe, string expectedEn)
    {
        NewsItem? saved = null;
        _newsRepositoryMock.Setup(r => r.AddAsync(It.IsAny<NewsItem>(), default))
            .Callback<NewsItem, CancellationToken>((item, _) => saved = item).Returns(Task.CompletedTask);
        var result = await _sut.CreateAsync(new CreateNewsItemRequest
        {
            TitleSe = "Titel", TitleEn = "Title", SubtitleSe = se, SubtitleEn = en
        }, null, null, null);
        saved!.Subtitle.Se.Should().Be(expectedSe);
        saved.Subtitle.En.Should().Be(expectedEn);
        result.Subtitle.Se.Should().Be(expectedSe);
        result.Subtitle.En.Should().Be(expectedEn);
    }

    [Theory]
    [InlineData(false, null, null, "", "")]
    [InlineData(true, null, null, "", "")]
    [InlineData(false, "", "", "", "")]
    [InlineData(true, "", "", "", "")]
    [InlineData(false, " \t", "\r\n", "", "")]
    [InlineData(true, " \t", "\r\n", "", "")]
    [InlineData(false, "Svenska", null, "Svenska", "")]
    [InlineData(true, null, "English", "", "English")]
    public async Task UpdateAsync_ReplacesSubtitlesIncludingWhenImageChanges(bool withImage, string? se, string? en, string expectedSe, string expectedEn)
    {
        var item = new NewsItem { Id = Guid.NewGuid(), Subtitle = new LocalizedText { Se = "Gammal", En = "Old" } };
        _newsRepositoryMock.Setup(r => r.GetByIdAsync(item.Id, default)).ReturnsAsync(item);
        _fileStorageMock.Setup(s => s.SaveAsync(It.IsAny<Stream>(), "image.png", "image/png", default)).ReturnsAsync("new.webp");
        using var stream = new MemoryStream([1]);
        var result = await _sut.UpdateAsync(item.Id, new UpdateNewsItemRequest
        {
            TitleSe = "Titel", TitleEn = "Title", SubtitleSe = se, SubtitleEn = en
        }, withImage ? stream : null, "image.png", "image/png");
        _newsRepositoryMock.Verify(r => r.UpdateAsync(It.Is<NewsItem>(n => n.Subtitle.Se == expectedSe && n.Subtitle.En == expectedEn), default), Times.Once);
        result.Subtitle.Se.Should().Be(expectedSe);
        result.Subtitle.En.Should().Be(expectedEn);
    }

    [Fact]
    public async Task CreateAsync_WithoutImage_CreatesNewsItemWithEmptyImageUrl()
    {
        // Arrange
        var request = new CreateNewsItemRequest
        {
            TitleSe = "Nyhet",
            TitleEn = "News",
            SubtitleSe = "Sub Se",
            SubtitleEn = "Sub En"
        };

        // Act
        var result = await _sut.CreateAsync(request, null, null, null);

        // Assert
        _newsRepositoryMock.Verify(r => r.AddAsync(It.IsAny<NewsItem>(), default), Times.Once);
        result.Title.Se.Should().Be("Nyhet");
        result.ImageUrl.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateAsync_WithImage_SavesImageAndSetsUrl()
    {
        // Arrange
        var request = new CreateNewsItemRequest { TitleSe = "Nyhet", TitleEn = "News", SubtitleSe = "Sub", SubtitleEn = "Sub" };
        var imageStream = new MemoryStream([1, 2, 3]);
        _fileStorageMock.Setup(f => f.SaveAsync(imageStream, "image.jpg", "image/jpeg", default))
            .ReturnsAsync("https://example.com/uploads/image.jpg");

        // Act
        var result = await _sut.CreateAsync(request, imageStream, "image.jpg", "image/jpeg");

        // Assert
        result.ImageUrl.Should().Be("https://example.com/uploads/image.jpg");
    }

    [Fact]
    public async Task CreateAsync_WhenDatabaseWriteFails_RemovesNewImage()
    {
        var request = new CreateNewsItemRequest { TitleSe = "Nyhet", TitleEn = "News", SubtitleSe = "Sub", SubtitleEn = "Sub" };
        var imageStream = new MemoryStream([1, 2, 3]);
        const string newUrl = "https://example.com/uploads/new.webp";
        _fileStorageMock.Setup(f => f.SaveAsync(imageStream, "image.jpg", "image/jpeg", default)).ReturnsAsync(newUrl);
        _newsRepositoryMock.Setup(r => r.AddAsync(It.IsAny<NewsItem>(), default)).ThrowsAsync(new InvalidOperationException());

        var act = () => _sut.CreateAsync(request, imageStream, "image.jpg", "image/jpeg");

        await act.Should().ThrowAsync<InvalidOperationException>();
        _fileStorageMock.Verify(f => f.DeleteAsync(newUrl, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task UpdateAsync_WhenDatabaseWriteFails_KeepsOldImageAndRemovesNewImage()
    {
        var id = Guid.NewGuid();
        const string oldUrl = "https://example.com/uploads/old.jpg";
        const string newUrl = "https://example.com/uploads/new.webp";
        var item = new NewsItem { Id = id, Title = new LocalizedText(), Subtitle = new LocalizedText(), ImageUrl = oldUrl };
        var request = new UpdateNewsItemRequest { TitleSe = "Ny", TitleEn = "New", SubtitleSe = "Sub", SubtitleEn = "Sub" };
        var imageStream = new MemoryStream([1, 2, 3]);
        _newsRepositoryMock.Setup(r => r.GetByIdAsync(id, default)).ReturnsAsync(item);
        _fileStorageMock.Setup(f => f.SaveAsync(imageStream, "image.jpg", "image/jpeg", default)).ReturnsAsync(newUrl);
        _newsRepositoryMock.Setup(r => r.UpdateAsync(item, default)).ThrowsAsync(new InvalidOperationException());

        var act = () => _sut.UpdateAsync(id, request, imageStream, "image.jpg", "image/jpeg");

        await act.Should().ThrowAsync<InvalidOperationException>();
        item.ImageUrl.Should().Be(oldUrl);
        _fileStorageMock.Verify(f => f.DeleteAsync(newUrl, CancellationToken.None), Times.Once);
        _fileStorageMock.Verify(f => f.DeleteAsync(oldUrl, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteAsync_WhenNotFound_ThrowsKeyNotFoundException()
    {
        // Arrange
        _newsRepositoryMock.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), default)).ReturnsAsync((NewsItem?)null);

        // Act
        var act = async () => await _sut.DeleteAsync(Guid.NewGuid());

        // Assert
        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    [Fact]
    public async Task DeleteAsync_WhenFound_DeletesAndCleansUpImage()
    {
        // Arrange
        var id = Guid.NewGuid();
        var item = new NewsItem { Id = id, Title = new LocalizedText(), Subtitle = new LocalizedText(), ImageUrl = "https://example.com/old.jpg" };
        _newsRepositoryMock.Setup(r => r.GetByIdAsync(id, default)).ReturnsAsync(item);

        // Act
        await _sut.DeleteAsync(id);

        // Assert
        _fileStorageMock.Verify(f => f.DeleteAsync("https://example.com/old.jpg", default), Times.Once);
        _newsRepositoryMock.Verify(r => r.DeleteAsync(item, default), Times.Once);
    }
}
