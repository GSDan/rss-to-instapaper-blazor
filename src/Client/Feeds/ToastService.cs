namespace RssToInstapaper.Client.Feeds;

/// <summary>
/// Short confirmation messages ("Feed added!"). Scoped, so a toast raised just before navigating
/// (e.g. after deleting a feed) is still shown by the layout's <c>ToastHost</c> on the next page.
/// </summary>
public sealed class ToastService
{
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(4);

    private CancellationTokenSource? _timer;

    public string? Message { get; private set; }

    /// <summary>Raised when <see cref="Message"/> changes (null = hidden).</summary>
    public event Action? Changed;

    public void Show(string message)
    {
        _timer?.Cancel();
        _timer?.Dispose();
        _timer = new CancellationTokenSource();
        Message = message;
        Changed?.Invoke();
        _ = HideAfterAsync(_timer.Token);
    }

    public void Hide()
    {
        _timer?.Cancel();
        if (Message is not null)
        {
            Message = null;
            Changed?.Invoke();
        }
    }

    private async Task HideAfterAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(Duration, token);
            Message = null;
            Changed?.Invoke();
        }
        catch (OperationCanceledException)
        {
            // replaced by a newer toast or dismissed
        }
    }
}
