namespace RssToInstapaper.Client.Auth;

/// <summary>
/// Signal from the HTTP pipeline that the server no longer recognises the session (an API call returned 401).
/// Exists so <see cref="Http.SessionExpiryHandler"/> can notify <see cref="ApiAuthenticationStateProvider"/>
/// without a circular dependency (the provider itself uses the same HttpClient).
/// </summary>
public sealed class AuthSession
{
    public event Action? SessionEnded;

    public void NotifySessionEnded() => SessionEnded?.Invoke();
}
