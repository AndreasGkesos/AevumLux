namespace AevumLux.Core.Services.Implementations;

/// <summary>
/// Gives every request to a provider a time limit, and says so when it is hit. Without it a
/// provider that never answers ends as a bare "task was cancelled" after the 100 seconds
/// HttpClient waits by default.
/// </summary>
public sealed class RequestTimeoutHandler : DelegatingHandler
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Limit);
        try
        {
            return await base.SendAsync(request, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HttpRequestException(
                $"{request.RequestUri?.Host} did not answer within {Limit.TotalSeconds:0} seconds. Check the address and that the provider is running and reachable from this computer.",
                new TimeoutException());
        }
    }
}
