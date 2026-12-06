using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using MaisonCalliard.Api.Controllers;
using MaisonCalliard.Application.Files;
using MaisonCalliard.Application.News;
using MaisonCalliard.Application.News.Dtos;
using MaisonCalliard.Domain.Entities;
using MaisonCalliard.Domain.Repositories;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace MaisonCalliard.UnitTests;

// Real loopback HTTP + MVC binding/validation/authorization + NewsService.
// Only the repository and file storage are replaced; no database or provider is used.
public sealed class NewsFormContractTests(NewsContractHost host) : IClassFixture<NewsContractHost>
{
    [Theory]
    [InlineData(null, null, "", "")]
    [InlineData("", "", "", "")]
    [InlineData(" \t", "\r\n", "", "")]
    [InlineData("Svensk underrubrik", null, "Svensk underrubrik", "")]
    [InlineData(null, "English subtitle", "", "English subtitle")]
    public async Task Post_BindsOptionalMultipartSubtitlesAndPreservesResponseShape(string? se, string? en, string expectedSe, string expectedEn)
    {
        using var response = await host.SendAsync(HttpMethod.Post, "/api/news", se, en);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        AssertSubtitle(json, expectedSe, expectedEn);
        var id = json.GetProperty("id").GetGuid();
        host.Items[id].Subtitle.Se.Should().Be(expectedSe);
        host.Items[id].Subtitle.En.Should().Be(expectedEn);
        var all = await host.Client.GetFromJsonAsync<JsonElement>("/api/news");
        AssertSubtitle(all.EnumerateArray().Single(n => n.GetProperty("id").GetGuid() == id), expectedSe, expectedEn);
    }

    [Theory]
    [InlineData(null, null, "", "")]
    [InlineData("", "", "", "")]
    [InlineData(" \t", "\r\n", "", "")]
    [InlineData("Svenska", null, "Svenska", "")]
    [InlineData(null, "English", "", "English")]
    public async Task Put_ReplacesExistingSubtitleEvenWhenFieldsAreOmitted(string? se, string? en, string expectedSe, string expectedEn)
    {
        using var create = await host.SendAsync(HttpMethod.Post, "/api/news", "Gammal", "Old");
        create.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var update = await host.SendAsync(HttpMethod.Put, $"/api/news/{id}", se, en);
        update.StatusCode.Should().Be(HttpStatusCode.OK);
        AssertSubtitle(await update.Content.ReadFromJsonAsync<JsonElement>(), expectedSe, expectedEn);
        host.Items[id].Subtitle.Se.Should().Be(expectedSe);
        host.Items[id].Subtitle.En.Should().Be(expectedEn);
    }

    [Theory]
    [InlineData("POST", "TitleSe", "")]
    [InlineData("POST", "TitleEn", " ")]
    [InlineData("PUT", "TitleSe", " ")]
    [InlineData("PUT", "TitleEn", "")]
    public async Task EmptyTitlesStillFailImplicitMvcValidation(string method, string field, string value)
    {
        // Build a fresh form with exactly one invalid title.
        using var invalid = new MultipartFormDataContent();
        invalid.Add(new StringContent(field == "TitleSe" ? value : "Titel"), "TitleSe");
        invalid.Add(new StringContent(field == "TitleEn" ? value : "Title"), "TitleEn");
        using var request = new HttpRequestMessage(new HttpMethod(method), method == "POST" ? "/api/news" : $"/api/news/{Guid.NewGuid()}") { Content = invalid };
        request.Headers.Add("X-Test-Role", "admin");
        using var response = await host.Client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        errors.EnumerateObject().Should().Contain(p => p.Name.EndsWith(field));
    }

    [Theory]
    [InlineData("POST", null, HttpStatusCode.Unauthorized)]
    [InlineData("PUT", null, HttpStatusCode.Unauthorized)]
    [InlineData("POST", "customer", HttpStatusCode.Forbidden)]
    [InlineData("PUT", "customer", HttpStatusCode.Forbidden)]
    public async Task WritesStillRequireAdmin(string method, string? role, HttpStatusCode expected)
    {
        using var response = await host.SendAsync(new HttpMethod(method), method == "POST" ? "/api/news" : $"/api/news/{Guid.NewGuid()}", null, null, role);
        response.StatusCode.Should().Be(expected);
    }

    [Fact]
    public void OnlySubtitleMetadataIsOptional_GlobalValidationIsUnchanged()
    {
        var provider = host.Services.GetRequiredService<IModelMetadataProvider>();
        foreach (var type in new[] { typeof(CreateNewsItemRequest), typeof(UpdateNewsItemRequest) })
        {
            provider.GetMetadataForProperty(type, "SubtitleSe").IsRequired.Should().BeFalse();
            provider.GetMetadataForProperty(type, "SubtitleEn").IsRequired.Should().BeFalse();
            provider.GetMetadataForProperty(type, "TitleSe").IsRequired.Should().BeTrue();
            provider.GetMetadataForProperty(type, "TitleEn").IsRequired.Should().BeTrue();
        }
        host.Services.GetRequiredService<IOptions<MvcOptions>>().Value
            .SuppressImplicitRequiredAttributeForNonNullableReferenceTypes.Should().BeFalse();
    }

    private static void AssertSubtitle(JsonElement item, string se, string en)
    {
        var subtitle = item.GetProperty("subtitle");
        subtitle.ValueKind.Should().Be(JsonValueKind.Object);
        subtitle.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("se", "en");
        subtitle.GetProperty("se").GetString().Should().Be(se);
        subtitle.GetProperty("en").GetString().Should().Be(en);
    }
}

public sealed class NewsContractHost : IAsyncLifetime
{
    private WebApplication _app = null!;
    public HttpClient Client { get; private set; } = null!;
    public IServiceProvider Services => _app.Services;
    public ConcurrentDictionary<Guid, NewsItem> Items { get; } = new();

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "NewsContractTests" });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(NewsController).Assembly);
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, NewsTestAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization();
        var repository = new Mock<INewsRepository>();
        repository.Setup(r => r.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => Items.Values.ToList());
        repository.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => Items.GetValueOrDefault(id));
        repository.Setup(r => r.AddAsync(It.IsAny<NewsItem>(), It.IsAny<CancellationToken>()))
            .Callback<NewsItem, CancellationToken>((item, _) => Items[item.Id] = item).Returns(Task.CompletedTask);
        repository.Setup(r => r.UpdateAsync(It.IsAny<NewsItem>(), It.IsAny<CancellationToken>()))
            .Callback<NewsItem, CancellationToken>((item, _) => Items[item.Id] = item).Returns(Task.CompletedTask);
        builder.Services.AddSingleton<INewsService>(new NewsService(repository.Object, Mock.Of<IFileStorageService>()));
        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        await _app.StartAsync();
        Client = new HttpClient { BaseAddress = new Uri(_app.Urls.Single()) };
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? se, string? en, string? role = "admin")
    {
        using var form = Form(se, en);
        using var request = new HttpRequestMessage(method, path) { Content = form };
        if (role is not null) request.Headers.Add("X-Test-Role", role);
        return await Client.SendAsync(request);
    }

    public static MultipartFormDataContent Form(string? se, string? en)
    {
        var form = new MultipartFormDataContent();
        form.Add(new StringContent("Titel"), "TitleSe");
        form.Add(new StringContent("Title"), "TitleEn");
        if (se is not null) form.Add(new StringContent(se), "SubtitleSe");
        if (en is not null) form.Add(new StringContent(en), "SubtitleEn");
        return form;
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        if (_app is not null) { await _app.StopAsync(); await _app.DisposeAsync(); }
    }
}

public sealed class NewsTestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var role = Request.Headers["X-Test-Role"].ToString();
        if (role.Length == 0) return Task.FromResult(AuthenticateResult.NoResult());
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "test-user"), new Claim(ClaimTypes.Role, role)], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}
