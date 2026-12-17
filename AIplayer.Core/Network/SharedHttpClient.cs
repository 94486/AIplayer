using System.Net;

namespace AIplayer.Network;

/// <summary>
/// Process-wide HTTP handler pool. Clients created here share one <see cref="SocketsHttpHandler"/>
/// (connection pool, DNS refresh, decompression) while keeping independent timeouts and
/// default headers. Callers dispose the returned <see cref="HttpClient"/> as usual; the shared
/// handler stays alive for the lifetime of the process.
/// </summary>
public static class SharedHttpClient
{
    private static readonly SocketsHttpHandler SharedHandler = new()
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
    };

    /// <summary>Creates a client over the shared handler. The default timeout is five minutes.</summary>
    public static HttpClient Create(TimeSpan? timeout = null, Uri? baseAddress = null)
    {
        var client = new HttpClient(SharedHandler, disposeHandler: false)
        {
            Timeout = timeout ?? TimeSpan.FromMinutes(5)
        };
        if (baseAddress is not null) client.BaseAddress = baseAddress;
        return client;
    }
}