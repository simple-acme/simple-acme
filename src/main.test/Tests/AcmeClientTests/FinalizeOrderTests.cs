using ACMESharp.Protocol;
using ACMESharp.Protocol.Resources;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PKISharp.WACS.Clients.Acme;
using PKISharp.WACS.Configuration.Settings;
using PKISharp.WACS.Configuration.Settings.Types;
using PKISharp.WACS.DomainObjects;
using PKISharp.WACS.DomainObjects.Identifiers;
using PKISharp.WACS.UnitTests.Mock.Services;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Services = PKISharp.WACS.Services;

namespace PKISharp.WACS.UnitTests.Tests.AcmeClientTests
{
    [TestClass]
    public class FinalizeOrderTests
    {
        private const string OrderPath = "/order/1";
        private const string FinalizePath = OrderPath + "/finalize";
        private const string CertificatePath = "/certificate/1";
        private const string OrderReady = """{"status":"ready","finalize":"/order/1/finalize"}""";
        private const string OrderValid = """{"status":"valid","certificate":"/certificate/1"}""";

        [TestMethod]
        public async Task SubmitsCsrBeforePollingAnAuthorizedOrder()
        {
            using var handler = new ScriptedHandler(
                (FinalizePath, HttpStatusCode.OK, OrderValid));
            using var http = new HttpClient(handler);

            var result = await CreateClient(http).SubmitCsr(PendingOrder(), [1, 2, 3]);

            Assert.AreEqual(AcmeClient.OrderValid, result.Payload.Status);
            Assert.AreEqual(CertificatePath, result.Payload.Certificate);
            Assert.AreEqual(0, handler.RemainingResponses);
        }

        [TestMethod]
        public async Task PollsAndRetriesWhenTheServerReportsOrderNotReady()
        {
            using var handler = new ScriptedHandler(
                (FinalizePath, HttpStatusCode.Forbidden, """{"type":"urn:ietf:params:acme:error:orderNotReady"}"""),
                (OrderPath, HttpStatusCode.OK, """{"status":"pending","finalize":"/order/1/finalize"}"""),
                (OrderPath, HttpStatusCode.OK, OrderReady),
                (FinalizePath, HttpStatusCode.OK, """{"status":"processing","finalize":"/order/1/finalize"}"""),
                (OrderPath, HttpStatusCode.OK, OrderValid));
            using var http = new HttpClient(handler);

            var result = await CreateClient(http).SubmitCsr(PendingOrder(), [1, 2, 3]);

            Assert.AreEqual(AcmeClient.OrderValid, result.Payload.Status);
            Assert.AreEqual(0, handler.RemainingResponses);
        }

        [TestMethod]
        [DataRow(true, false, null)]
        [DataRow(false, false, "public key does not match the CSR")]
        [DataRow(true, true, "certificate has expired")]
        public async Task ChecksTheDownloadedLeafBeforeCaching(bool sameKey, bool expired, string? error)
        {
            using var csrKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var csr = new CertificateRequest("CN=example.com", csrKey, HashAlgorithmName.SHA256);
            var issuance = new CertificateRequest("CN=example.com", sameKey ? csrKey : otherKey, HashAlgorithmName.SHA256);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName("example.com");
            issuance.CertificateExtensions.Add(names.Build());
            var now = DateTimeOffset.UtcNow;
            using var certificate = issuance.CreateSelfSigned(now.AddDays(-2), now.AddDays(expired ? -1 : 1));
            using var handler = new ScriptedHandler((CertificatePath, HttpStatusCode.OK, certificate.ExportCertificatePem()));
            using var http = new HttpClient(handler);
            var log = new LogService();
            var settings = new MockSettingsService();
            var cache = new RecordingCacheService();
            var service = new Services.CertificateService(log, settings, CreateClient(http), new InputService([]),
                cache, new Services.CertificatePicker(log, settings));
            var target = new Target(new DnsIdentifier("example.com")) { UserCsrBytes = csr.CreateSigningRequest() };
            var order = new Order(new Renewal(), target)
            {
                Details = new(new AcmeOrder { Status = AcmeClient.OrderValid, Certificate = CertificatePath })
            };

            if (error is null)
            {
                var result = await service.RequestCertificate(null, order);
                Assert.AreEqual(certificate.Thumbprint, result.Thumbprint);
                Assert.IsTrue(cache.CertificateStored);
            }
            else
            {
                var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestCertificate(null, order));
                StringAssert.Contains(exception.Message, error);
                Assert.IsFalse(cache.CertificateStored);
            }
        }

        private static AcmeClient CreateClient(HttpClient http)
        {
            var log = new LogService();
            var settings = new MockSettingsService(new Settings
            {
                Acme = new AcmeSettings { RetryInterval = 0 }
            });
            var account = new PKISharp.WACS.Clients.Acme.Account(
                new AccountDetails { Kid = "https://www.simple-acme.com/account/1", Payload = new() },
                new AccountSigner("ES256"));
            return new AcmeClient(http, log, log, settings, new ServiceDirectory { NewNonce = "/nonce" }, account);
        }

        private static AcmeOrderDetails PendingOrder() =>
            new(new AcmeOrder { Status = AcmeClient.OrderPending, Finalize = FinalizePath }) { OrderUrl = OrderPath };

        private sealed class RecordingCacheService : CacheService, Services.ICacheService
        {
            public bool CertificateStored { get; private set; }
            public new Task StoreCsr(Order order, string csr) => Task.CompletedTask;
            public new Task<ICertificateInfo> StorePfx(Order order, CertificateOption option)
            {
                CertificateStored = true;
                return Task.FromResult(option.WithoutPrivateKey);
            }
        }

        private sealed class ScriptedHandler(params (string Path, HttpStatusCode Status, string Body)[] responses)
            : HttpMessageHandler
        {
            private readonly Queue<(string Path, HttpStatusCode Status, string Body)> _responses = new(responses);
            public int RemainingResponses => _responses.Count;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/nonce")
                {
                    var nonceResponse = new HttpResponseMessage(HttpStatusCode.NoContent);
                    nonceResponse.Headers.Add("Replay-Nonce", "bm9uY2U");
                    return Task.FromResult(nonceResponse);
                }

                Assert.AreEqual(HttpMethod.Post, request.Method);
                Assert.IsTrue(_responses.TryDequeue(out var response), $"Unexpected request to {path}");
                Assert.AreEqual(response.Path, path);
                var mediaType = response.Status == HttpStatusCode.OK ? "application/json" : "application/problem+json";
                var result = new HttpResponseMessage(response.Status)
                {
                    Content = new StringContent(response.Body, Encoding.UTF8)
                };
                result.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
                result.Headers.Add("Replay-Nonce", "bm9uY2U");
                return Task.FromResult(result);
            }
        }
    }
}
