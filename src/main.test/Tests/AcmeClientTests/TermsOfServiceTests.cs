using ACMESharp.Protocol;
using Autofac;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PKISharp.WACS.Clients.Acme;
using PKISharp.WACS.Configuration;
using PKISharp.WACS.Configuration.Settings;
using PKISharp.WACS.Configuration.Settings.Types;
using PKISharp.WACS.Services;
using PKISharp.WACS.UnitTests.Mock;
using PKISharp.WACS.UnitTests.Mock.Services;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PKISharp.WACS.UnitTests.Tests.AcmeClientTests
{
    [TestClass]
    public class TermsOfServiceTests
    {
        [TestMethod]
        [DataRow("tos.pdf", "application/octet-stream", ".pdf")]
        [DataRow("TOS.PDF", null, ".pdf")]
        [DataRow("\"tos.pdf\"", null, ".pdf")]
        [DataRow("tos.txt", null, ".txt")]
        [DataRow("tos.html", null, ".txt", true)]
        [DataRow("", "text/html", ".txt", true)]
        [DataRow("terms", "application/pdf", ".pdf")]
        [DataRow("v1.2", "text/plain", ".txt")]
        [DataRow("tos.exe", "text/html", ".txt", true)]
        [DataRow("tos.exe", "application/octet-stream", null)]
        [DataRow("evil.renewal.json", "application/json", null)]
        [DataRow("settings.json", null, null)]
        [DataRow("tos.pdf:stream.exe", null, null)]
        [DataRow(null, null, null)]
        public void FileName(string? serverFileName, string? mediaType, string? extension, bool html = false)
        {
            var terms = new TermsOfService(new Uri("https://www.simple-acme.com/"), serverFileName, mediaType, []);
            var name = terms.FileName;
            Assert.AreEqual(html, terms.IsHtml);
            if (extension == null)
            {
                Assert.IsNull(name);
            }
            else
            {
                Assert.MatchesRegex(@"^terms-of-service-\d{4}-\d{2}-\d{2}\" + extension + "$", name);
            }
        }

        /// <summary>
        /// The server should not be able to choose the name of the file
        /// </summary>
        [TestMethod]
        [DataRow("evil.renewal.json", "application/json", null)]
        [DataRow("evil.renewal.json", "text/plain", ".txt")]
        [DataRow("tos.pdf", "application/pdf", ".pdf")]
        [DataRow("tos.html", "text/html", ".txt")]
        public async Task Download(string serverFileName, string mediaType, string? extension)
        {
            var root = Path.Combine(Infrastructure.Directory.Temp().FullName, Guid.NewGuid().ToString());
            var settings = new MockSettingsService(new Settings
            {
                Client = new ClientSettings { ConfigurationPath = root }
            });
            Directory.CreateDirectory(settings.Client.ConfigurationPath);
            try
            {
                using var handler = new TosHandler(serverFileName, mediaType);
                var manager = CreateManager(handler, new Mock.Services.LogService(false), settings, MockContainer.TestScope());

                // Terms are not accepted
                await Assert.ThrowsExactlyAsync<Exception>(() => manager.GetClient(RunLevel.Unattended));

                var files = Directory.GetFileSystemEntries(settings.Client.ConfigurationPath).Select(Path.GetFileName).ToArray();
                var expected = extension == null ? [] : new[] { $"terms-of-service-{DateTime.Now:yyyy-MM-dd}{extension}" };
                CollectionAssert.AreEqual(expected, files);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        /// <summary>
        /// Error pages are not the terms of service
        /// </summary>
        [TestMethod]
        public async Task ErrorPage()
        {
            using var handler = new TosHandler("tos.html", "text/html", HttpStatusCode.NotFound);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("https://www.simple-acme.com/") };
            var client = new AcmeProtocolClient(http, new Mock.Services.LogService(false))
            {
                Directory = new() { Meta = new() { TermsOfService = "https://www.simple-acme.com/tos.html" } }
            };
            var exception = await Assert.ThrowsExactlyAsync<Exception>(client.GetTermsOfServiceAsync);
            Assert.IsInstanceOfType<HttpRequestException>(exception.InnerException);
        }

        /// <summary>
        /// The user still has to agree when there is no local copy of the terms
        /// </summary>
        [TestMethod]
        [DataRow(RunLevel.Unattended, "", "", false)]
        [DataRow(RunLevel.Unattended, "--accepttos", "", true)]
        [DataRow(RunLevel.Interactive, "", "n", false)]
        [DataRow(RunLevel.Interactive, "", "y", true)]
        [DataRow(RunLevel.Unattended, "", "", false, HttpStatusCode.OK)]
        public async Task NoLocalCopy(RunLevel runLevel, string commandLine, string answer, bool registers, HttpStatusCode status = HttpStatusCode.NotFound)
        {
            var root = Path.Combine(Infrastructure.Directory.Temp().FullName, Guid.NewGuid().ToString());
            var settings = new MockSettingsService(new Settings
            {
                Client = new ClientSettings { ConfigurationPath = root }
            });
            // A folder with the same name prevents the file from being saved
            Directory.CreateDirectory(Path.Combine(settings.Client.ConfigurationPath, $"terms-of-service-{DateTime.Now:yyyy-MM-dd}.txt"));
            try
            {
                using var handler = new TosHandler("tos.html", "text/html", status);
                var log = new Mock.Services.LogService(false);
                var manager = CreateManager(handler, log, settings, MockContainer.TestScope([answer, "test@example.com"], commandLine));

                // Our fake server doesn't support actual registration
                await Assert.ThrowsAsync<Exception>(() => manager.GetClient(runLevel));

                Assert.Contains("Error getting terms of service", log.ErrorMessages);
                Assert.AreEqual(registers, handler.Requests.Contains("/nonce"));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static AcmeClientManager CreateManager(HttpMessageHandler handler, Mock.Services.LogService log, ISettings settings, ILifetimeScope scope) => new(
            scope.Resolve<IInputService>(),
            scope.Resolve<ArgumentsParser>(),
            log,
            log,
            settings,
            scope.Resolve<AccountManager>(new TypedParameter(typeof(ISettings), settings)),
            new HandlerProxy(handler),
            scope.Resolve<AcmeCredentialReader>());

        private sealed class TosHandler(string fileName, string mediaType, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
        {
            public ConcurrentQueue<string> Requests { get; } = new();

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests.Enqueue(request.RequestUri!.AbsolutePath);
                var directory = request.RequestUri.AbsolutePath == "/";
                var content = directory ?
                    new StringContent(
                        $$$"""{"newNonce":"https://www.simple-acme.com/nonce","meta":{"termsOfService":"https://www.simple-acme.com/{{{fileName}}}"}}""",
                        Encoding.UTF8, "application/json") :
                    new StringContent("content", Encoding.UTF8, mediaType);
                return Task.FromResult(new HttpResponseMessage(directory ? HttpStatusCode.OK : status) { Content = content });
            }
        }

        private sealed class HandlerProxy(HttpMessageHandler handler) : IProxyService
        {
            public SslProtocols SslProtocols { get; set; }
            public WindowsProxyUsePolicy ProxyType => throw new NotImplementedException();
            public void Disable() => throw new NotImplementedException();
            public Task<HttpClient> GetHttpClient(bool checkSsl = true) => Task.FromResult(new HttpClient(handler, false));
            public Task<HttpMessageHandler> GetHttpMessageHandler() => throw new NotImplementedException();
            public Task<IWebProxy?> GetWebProxy() => throw new NotImplementedException();
        }
    }
}
