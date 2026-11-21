namespace MailInsights.Tests.Support;

/// <summary>Lets several clients share one fake server without disposing it.</summary>
internal sealed class NonDisposing(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override void Dispose(bool disposing)
    {
        // The test owns the inner handler.
    }
}
