using System.Net;
using RssToInstapaper.Client.Provisioning;
using RssToInstapaper.Client.Tests.Infrastructure;

namespace RssToInstapaper.Client.Tests.Provisioning;

public sealed class ProvisioningStateTests
{
    [Fact]
    public async Task IsProvisioned_AsksTheStatusEndpoint()
    {
        var handler = StubHttpHandler.Json("""{"isProvisioned":false}""");
        var state = new ProvisioningState(handler.CreateClient());

        (await state.IsProvisionedAsync()).Should().BeFalse();

        handler.Requests.Should().ContainSingle()
            .Which.RequestUri!.AbsolutePath.Should().Be("/api/bootstrap/status");
    }

    [Fact]
    public async Task IsProvisioned_WhileFalse_AsksAgainEachTime()
    {
        var handler = StubHttpHandler.Json("""{"isProvisioned":false}""");
        var state = new ProvisioningState(handler.CreateClient());

        await state.IsProvisionedAsync();
        await state.IsProvisionedAsync();

        handler.Requests.Should().HaveCount(2, "someone may finish setup in another tab");
    }

    [Fact]
    public async Task IsProvisioned_OnceTrue_IsCached()
    {
        var handler = StubHttpHandler.Json("""{"isProvisioned":true}""");
        var state = new ProvisioningState(handler.CreateClient());

        (await state.IsProvisionedAsync()).Should().BeTrue();
        (await state.IsProvisionedAsync()).Should().BeTrue();

        handler.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task MarkProvisioned_SkipsTheServer()
    {
        var handler = StubHttpHandler.Json("""{"isProvisioned":false}""");
        var state = new ProvisioningState(handler.CreateClient());

        state.MarkProvisioned();

        (await state.IsProvisionedAsync()).Should().BeTrue();
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task IsProvisioned_ServerError_Throws()
    {
        var handler = StubHttpHandler.Json("oops", HttpStatusCode.InternalServerError, "text/plain");
        var state = new ProvisioningState(handler.CreateClient());

        var act = () => state.IsProvisionedAsync();

        await act.Should().ThrowAsync<HttpRequestException>();
    }
}
