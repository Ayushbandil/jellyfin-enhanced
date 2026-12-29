using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Controllers;

public sealed class SystemControllerTests : IClassFixture<JellyfinApplicationFactory>
{
    private readonly JellyfinApplicationFactory _factory;

    public SystemControllerTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetHello_Anonymous_ReturnsGreeting()
    {
        var client = _factory.CreateClient();

        using var response = await client.GetAsync("/System/Hello", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var greeting = await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken);
        Assert.StartsWith("Hello world from ", greeting, System.StringComparison.Ordinal);
    }
}
