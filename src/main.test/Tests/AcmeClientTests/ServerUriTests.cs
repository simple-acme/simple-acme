using ACMESharp.Protocol;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PKISharp.WACS.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PKISharp.WACS.UnitTests.Tests.AcmeClientTests
{
    /// <summary>
    /// The server should not be able to send us anywhere it likes
    /// </summary>
    [TestClass]
    public class ServerUriTests
    {
        [TestMethod]
        // Regular
        [DataRow("https://acme.example.com/", "/order/1", true)]
        [DataRow("https://acme.example.com/", "https://acme.example.com:8443/order/1", true)]
        [DataRow("https://acme.example.com/", "https://cdn.example.net/order/1", true)]
        [DataRow("https://acme.example.com/", "https://8.8.8.8/order/1", true)]
        [DataRow("https://acme.example.com/", "https://172.32.0.1/order/1", true)]
        // Insecure
        [DataRow("https://acme.example.com/", "http://acme.example.com/order/1", false)]
        [DataRow("https://acme.example.com/", "file:///c:/windows/win.ini", false)]
        [DataRow("https://acme.example.com/", "file://server/share", false)]
        [DataRow("http://acme.example.com/", "http://acme.example.com/order/1", true)]
        [DataRow("http://acme.example.com/", "ftp://acme.example.com/order/1", false)]
        // Internal
        [DataRow("https://acme.example.com/", "https://localhost/order/1", false)]
        [DataRow("https://acme.example.com/", "https://localhost./order/1", false)]
        [DataRow("https://acme.example.com/", "https://intranet/order/1", false)]
        [DataRow("https://acme.example.com/", "https://server.local/order/1", false)]
        [DataRow("https://acme.example.com/", "https://127.0.0.1/order/1", false)]
        [DataRow("https://acme.example.com/", "https://2130706433/order/1", false)]
        [DataRow("https://acme.example.com/", "https://0x7f.1/order/1", false)]
        [DataRow("https://acme.example.com/", "https://10.1.2.3/order/1", false)]
        [DataRow("https://acme.example.com/", "https://172.16.0.1/order/1", false)]
        [DataRow("https://acme.example.com/", "https://192.168.1.1/order/1", false)]
        [DataRow("https://acme.example.com/", "https://169.254.169.254/order/1", false)]
        [DataRow("https://acme.example.com/", "https://[::1]/order/1", false)]
        [DataRow("https://acme.example.com/", "https://[::ffff:10.0.0.1]/order/1", false)]
        [DataRow("https://acme.example.com/", "https://[fd00::1]/order/1", false)]
        [DataRow("https://acme.example.com/", "https://[fe80::1]/order/1", false)]
        // Internal servers may refer to other internal servers
        [DataRow("https://localhost:14000/", "https://127.0.0.1:14000/order/1", true)]
        [DataRow("https://10.0.0.1/", "https://10.0.0.2/order/1", true)]
        [DataRow("https://ca/", "https://ca2/order/1", true)]
        public async Task Order(string server, string url, bool expected)
        {
            using var handler = new Handler();
            using var http = new HttpClient(handler) { BaseAddress = new Uri(server) };
            var client = new AcmeProtocolClient(http, new Mock.Services.LogService(false));
            if (expected)
            {
                await client.GetOrderDetailsAsync(url);
                Assert.HasCount(1, handler.Requests);
            }
            else
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.GetOrderDetailsAsync(url));
                Assert.IsEmpty(handler.Requests);
            }
        }

        [TestMethod]
        [DataRow("https://example.net/tos.txt", true)]
        [DataRow("http://example.net/tos.txt", false)]
        [DataRow("https://192.168.1.1/tos.txt", false)]
        public async Task Terms(string url, bool expected)
        {
            using var handler = new Handler();
            using var http = new HttpClient(handler) { BaseAddress = new Uri("https://acme.example.com/") };
            var client = new AcmeProtocolClient(http, new Mock.Services.LogService(false))
            {
                Directory = new() { Meta = new() { TermsOfService = url } }
            };
            if (expected)
            {
                Assert.IsNotNull(await client.GetTermsOfServiceAsync());
            }
            else
            {
                await Assert.ThrowsExactlyAsync<Exception>(client.GetTermsOfServiceAsync);
                Assert.IsEmpty(handler.Requests);
            }
        }

        /// <summary>
        /// Response obtained by following a redirect
        /// </summary>
        [TestMethod]
        public async Task Redirect()
        {
            using var handler = new Handler() { Redirect = new Uri("https://10.0.0.1/order/1") };
            using var http = new HttpClient(handler) { BaseAddress = new Uri("https://acme.example.com/") };
            var client = new AcmeProtocolClient(http, new Mock.Services.LogService(false));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.GetOrderDetailsAsync("/order/1"));
        }

        /// <summary>
        /// Content is loaded in memory for logging purposes
        /// </summary>
        [TestMethod]
        [DataRow(RequestLogger.MaxResponseSize, true)]
        [DataRow(RequestLogger.MaxResponseSize + 1, false)]
        public async Task ResponseSize(int size, bool expected)
        {
            using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new EndlessContent(size) };
            response.Content.Headers.ContentType = new("application/json");
            var logger = new RequestLogger(new NullLog());
            if (expected)
            {
                await logger.PostSend(response, CancellationToken.None);
            }
            else
            {
                await Assert.ThrowsExactlyAsync<HttpRequestException>(() => logger.PostSend(response, CancellationToken.None));
            }
        }

        private sealed class NullLog : ILogService
        {
            public bool Dirty { get; set; }
            public IEnumerable<MemoryEntry> Lines => [];
            public void ApplyClientSettings(Configuration.Settings.Types.IClientSettings settings) { }
            public void Debug(string message, params object?[] items) { }
            public void Error(Exception? ex, string message, params object?[] items) { }
            public void Error(string message, params object?[] items) { }
            public void Information(LogType logType, string message, params object?[] items) { }
            public void Information(string message, params object?[] items) { }
            public void Reset() { }
            public void Verbose(string message, params object?[] items) { }
            public void Warning(string message, params object?[] items) { }
            public void Warning(Exception? ex, string message, params object?[] items) { }
        }

        /// <summary>
        /// Content of unspecified length
        /// </summary>
        private sealed class EndlessContent(int size) : HttpContent
        {
            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            {
                var buffer = new byte[1024 * 1024];
                Array.Fill(buffer, (byte)' ');
                for (var left = size; left > 0; left -= buffer.Length)
                {
                    await stream.WriteAsync(buffer.AsMemory(0, Math.Min(left, buffer.Length)));
                }
            }

            protected override bool TryComputeLength(out long length)
            {
                length = 0;
                return false;
            }
        }

        private sealed class Handler : HttpMessageHandler
        {
            public Uri? Redirect { get; init; }
            public List<Uri?> Requests { get; } = [];

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests.Add(request.RequestUri);
                if (Redirect != null)
                {
                    request.RequestUri = Redirect;
                }
                var ret = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json"),
                    RequestMessage = request
                };
                ret.Headers.Add("Replay-Nonce", "bm9uY2U");
                return Task.FromResult(ret);
            }
        }
    }
}
