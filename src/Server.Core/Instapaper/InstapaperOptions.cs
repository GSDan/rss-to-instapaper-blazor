namespace RssToInstapaper.Server.Instapaper;

/// <summary>Instapaper API location, bound from <c>Instapaper</c>. Overridable so tests and mirrors can redirect it.</summary>
public sealed class InstapaperOptions
{
    public const string SectionName = "Instapaper";

    /// <summary>Origin that hosts <c>/oauth2/*</c> and <c>/api/2/*</c>, without a trailing slash.</summary>
    public string BaseUrl { get; set; } = "https://www.instapaper.com";

    /// <summary>Timeout for a single call to Instapaper.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(20);
}
