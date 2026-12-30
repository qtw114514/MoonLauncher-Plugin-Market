using System;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace MoonLauncher.RustMcExtension.Core
{
    internal static class DirectHttpClientFactory
    {
        public static HttpClient Create(TimeSpan timeout)
        {
            var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                ConnectTimeout = TimeSpan.FromSeconds(25),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli,
                ConnectCallback = ConnectIpv4FirstAsync
            };
            return new HttpClient(handler) { Timeout = timeout };
        }

        private static async ValueTask<Stream> ConnectIpv4FirstAsync(SocketsHttpConnectionContext context, System.Threading.CancellationToken cancellationToken)
        {
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host).ConfigureAwait(false);
            var ordered = addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToArray();
            Exception lastError = null;
            foreach (IPAddress address in ordered)
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    using (var cts = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        cts.CancelAfter(TimeSpan.FromSeconds(8));
                        await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cts.Token).ConfigureAwait(false);
                    }
                    return new NetworkStream(socket, true);
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    try { socket.Dispose(); } catch (Exception) { }
                    if (cancellationToken.IsCancellationRequested) throw;
                }
            }

            throw new HttpRequestException("Unable to connect to " + context.DnsEndPoint.Host, lastError);
        }
    }
}
