using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SwissArmyVpn
{
    /// <summary>
    /// Runs bounded, proxy-disabled HTTPS probes against ipify's documented IPv4-only and
    /// IPv6-only endpoints. Responses are capped and accepted only when they contain one public IP.
    /// </summary>
    internal static class PublicIpLeakProbe
    {
        private static readonly LeakProbeConfiguration Configuration = new LeakProbeConfiguration(
            new Uri("https://api.ipify.org/", UriKind.Absolute),
            new Uri("https://api6.ipify.org/", UriKind.Absolute),
            TimeSpan.FromSeconds(4),
            64);
        private static readonly object DnsLookupSync = new object();
        private static readonly Dictionary<string, Task<IPAddress[]>> PendingDnsLookups =
            new Dictionary<string, Task<IPAddress[]>>(StringComparer.OrdinalIgnoreCase);

        static PublicIpLeakProbe()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        }

        internal static LeakProbeSweepResult Run(uint expectedInterfaceIndex, CancellationToken cancellationToken)
        {
            IPAddress[] ipv4Destinations = ResolveEndpoint(
                Configuration.Ipv4Endpoint,
                AddressFamily.InterNetwork,
                Configuration.RequestTimeout,
                cancellationToken);
            ManagedRouteState routeBefore = NetworkRouteProbe.Inspect(
                ipv4Destinations,
                expectedInterfaceIndex);

            Task<PublicAddressProbeResult> ipv4Task = QueryAddressAsync(
                Configuration.Ipv4Endpoint,
                AddressFamily.InterNetwork,
                cancellationToken);
            Task<PublicAddressProbeResult> ipv6Task = QueryAddressAsync(
                Configuration.Ipv6Endpoint,
                AddressFamily.InterNetworkV6,
                cancellationToken);
            Task.WaitAll(new Task[] { ipv4Task, ipv6Task });

            ManagedRouteState routeAfter = NetworkRouteProbe.Inspect(
                ipv4Destinations,
                expectedInterfaceIndex);
            return new LeakProbeSweepResult(
                routeBefore,
                routeAfter,
                ipv4Task.Result,
                ipv6Task.Result);
        }

        /// <summary>
        /// Resolves probe routes without letting synchronous name service stall the monitor worker.
        /// The platform lookup itself cannot be cancelled on this target framework, so the caller
        /// stops waiting at the deadline and treats the route check as unavailable.
        /// </summary>
        private static IPAddress[] ResolveEndpoint(
            Uri endpoint,
            AddressFamily family,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                Task<IPAddress[]> lookup = GetOrStartDnsLookup(endpoint.DnsSafeHost);
                Task deadline = Task.Delay(timeout, cancellationToken);
                Task completed = Task.WhenAny(lookup, deadline).GetAwaiter().GetResult();
                if (!ReferenceEquals(completed, lookup))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return new IPAddress[0];
                }

                return lookup.GetAwaiter().GetResult()
                    .Where(address => address.AddressFamily == family)
                    .Where(address => family == AddressFamily.InterNetwork
                        ? NetworkSafety.IsPublicIpv4(address)
                        : NetworkSafety.IsPublicIpv6(address))
                    .Distinct()
                    .ToArray();
            }
            catch (SocketException)
            {
                return new IPAddress[0];
            }
        }

        /// <summary>
        /// Reuses one unresolved lookup per host so repeated monitor sweeps cannot accumulate an
        /// unbounded queue when the platform DNS operation itself fails to return.
        /// </summary>
        private static Task<IPAddress[]> GetOrStartDnsLookup(string host)
        {
            lock (DnsLookupSync)
            {
                Task<IPAddress[]> existing;
                if (PendingDnsLookups.TryGetValue(host, out existing) && !existing.IsCompleted)
                    return existing;

                Task<IPAddress[]> lookup = Dns.GetHostAddressesAsync(host);
                PendingDnsLookups[host] = lookup;
                lookup.ContinueWith(
                    completed =>
                    {
                        lock (DnsLookupSync)
                        {
                            Task<IPAddress[]> current;
                            if (PendingDnsLookups.TryGetValue(host, out current) &&
                                ReferenceEquals(current, completed))
                                PendingDnsLookups.Remove(host);
                        }
                        if (completed.IsFaulted)
                        {
                            AggregateException ignored = completed.Exception;
                            GC.KeepAlive(ignored);
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                return lookup;
            }
        }

        private static async Task<PublicAddressProbeResult> QueryAddressAsync(
            Uri endpoint,
            AddressFamily expectedFamily,
            CancellationToken cancellationToken)
        {
            using (HttpClientHandler handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                AutomaticDecompression = DecompressionMethods.None
            })
            using (HttpClient client = new HttpClient(handler)
            {
                Timeout = System.Threading.Timeout.InfiniteTimeSpan,
                MaxResponseContentBufferSize = Configuration.MaximumResponseBytes + 1
            })
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, endpoint))
            using (CancellationTokenSource requestCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                requestCancellation.CancelAfter(Configuration.RequestTimeout);
                CancellationToken requestToken = requestCancellation.Token;
                request.Headers.TryAddWithoutValidation(
                    "User-Agent",
                    "Swiss-Army-VPN/" + AppConfig.CurrentVersion + " leak-monitor");
                request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache, no-store");
                bool responseReceived = false;
                try
                {
                    using (HttpResponseMessage response = await client.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        requestToken).ConfigureAwait(false))
                    {
                        responseReceived = true;
                        if (response.StatusCode != HttpStatusCode.OK)
                            return new PublicAddressProbeResult(
                                PublicAddressProbeStatus.InvalidResponse,
                                null,
                                true);
                        if (response.Content.Headers.ContentLength.HasValue &&
                            response.Content.Headers.ContentLength.Value > Configuration.MaximumResponseBytes)
                            return new PublicAddressProbeResult(
                                PublicAddressProbeStatus.InvalidResponse,
                                null,
                                true);

                        using (Stream responseStream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            byte[] buffer = new byte[Configuration.MaximumResponseBytes + 1];
                            int total = 0;
                            while (total < buffer.Length)
                            {
                                int read = await responseStream.ReadAsync(
                                    buffer,
                                    total,
                                    buffer.Length - total,
                                    requestToken).ConfigureAwait(false);
                                if (read == 0) break;
                                total += read;
                            }
                            if (total == 0 || total > Configuration.MaximumResponseBytes)
                                return new PublicAddressProbeResult(
                                    PublicAddressProbeStatus.InvalidResponse,
                                    null,
                                    true);

                            string value = Encoding.ASCII.GetString(buffer, 0, total).Trim();
                            IPAddress address;
                            bool valid = IPAddress.TryParse(value, out address) &&
                                address.AddressFamily == expectedFamily &&
                                (expectedFamily == AddressFamily.InterNetwork
                                    ? NetworkSafety.IsPublicIpv4(address)
                                    : NetworkSafety.IsPublicIpv6(address));
                            return valid
                                ? new PublicAddressProbeResult(PublicAddressProbeStatus.Success, address)
                                : new PublicAddressProbeResult(
                                    PublicAddressProbeStatus.InvalidResponse,
                                    null,
                                    true);
                        }
                    }
                }
                catch (TaskCanceledException)
                {
                    return new PublicAddressProbeResult(
                        cancellationToken.IsCancellationRequested
                            ? PublicAddressProbeStatus.Cancelled
                            : PublicAddressProbeStatus.Timeout,
                        null,
                        responseReceived);
                }
                catch (HttpRequestException)
                {
                    return new PublicAddressProbeResult(
                        PublicAddressProbeStatus.Unavailable,
                        null,
                        responseReceived);
                }
                catch (IOException)
                {
                    return new PublicAddressProbeResult(
                        PublicAddressProbeStatus.Unavailable,
                        null,
                        responseReceived);
                }
            }
        }
    }
}
