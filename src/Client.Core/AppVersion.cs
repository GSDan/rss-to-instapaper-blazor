using System.Reflection;

namespace RssToInstapaper.Client;

/// <summary>Reads the client assembly version (populated from <c>APP_VERSION</c> in Docker releases).</summary>
public static class AppVersion
{
    public static string Current { get; } = Format(
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        typeof(AppVersion).Assembly.GetName().Version);

    public static string Format(string? informationalVersion, Version? assemblyVersion)
    {
        if (!string.IsNullOrWhiteSpace(informationalVersion))
        {
            var plus = informationalVersion.IndexOf('+');
            var clean = (plus >= 0 ? informationalVersion[..plus] : informationalVersion).Trim();
            if (clean.Length > 0)
            {
                return clean;
            }
        }

        return assemblyVersion is not null ? assemblyVersion.ToString(3) : "dev";
    }
}
