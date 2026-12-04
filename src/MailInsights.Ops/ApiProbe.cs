namespace MailInsights.Ops;

/// <summary>Is the API answering? Restore refuses while it is: it would keep using the database being replaced.</summary>
public static class ApiProbe
{
    /// <summary>True when GET {apiUrl}/health/live gets any HTTP answer within 3 seconds.</summary>
    public static async Task<bool> IsRunningAsync(string apiUrl, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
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
            return false;
        }
    }
}
