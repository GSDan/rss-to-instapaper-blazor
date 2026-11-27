using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSubstitute;
using RssToInstapaper.Server.Configuration;

namespace RssToInstapaper.Server.Tests.Configuration;

public sealed class StorageOptionsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rss-to-instapaper-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void AddStorage_RelativeDataDirectory_ResolvesAgainstContentRoot()
    {
        var options = Register(dataDirectory: "data");

        options.DataDirectory.Should().Be(Path.Combine(_root, "data"));
        options.DatabasePath.Should().Be(Path.Combine(_root, "data", "app.db"));
        options.KeysDirectory.Should().Be(Path.Combine(_root, "data", "keys"));
        Directory.Exists(options.KeysDirectory).Should().BeTrue();
    }

    [Fact]
    public void AddStorage_AbsoluteDataDirectory_IsUsedAsIs()
    {
        var absolute = Path.Combine(_root, "elsewhere");

        var options = Register(dataDirectory: absolute);

        options.DataDirectory.Should().Be(absolute);
    }

    [Fact]
    public void AddStorage_RegistersResolvedOptionsInContainer()
    {
        var services = new ServiceCollection();
        var returned = services.AddStorage(Config("data"), Environment());

        var resolved = services.BuildServiceProvider().GetRequiredService<IOptions<StorageOptions>>().Value;

        resolved.Should().BeSameAs(returned);
    }

    private StorageOptions Register(string dataDirectory) =>
        new ServiceCollection().AddStorage(Config(dataDirectory), Environment());

    private static IConfiguration Config(string dataDirectory) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:DataDirectory"] = dataDirectory })
            .Build();

    private IHostEnvironment Environment()
    {
        var env = Substitute.For<IHostEnvironment>();
        env.ContentRootPath.Returns(_root);
        return env;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
