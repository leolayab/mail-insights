namespace MailInsights.Ops;

/// <summary>Is the API answering? Restore refuses while it is: it would keep using the database being replaced.</summary>
public static class ApiProbe
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// False only when nothing answers GET {apiUrl}/health/live (connection refused, host gone). Any HTTP answer, or no
    /// answer in time (a slow or busy API), counts as running: restore must not guess.
    /// </summary>
    public static async Task<bool> IsRunningAsync(string apiUrl, CancellationToken ct, TimeSpan? timeout = null)
    {
        using var http = new HttpClient { Timeout = timeout ?? DefaultTimeout };
        try
        {
            using var response = await http.GetAsync(new Uri(new Uri(apiUrl), "/health/live"), ct).ConfigureAwait(false);
            return true;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return true;
        }
    }
}
