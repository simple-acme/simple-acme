using ACMESharp.Protocol;
using ACMESharp.Protocol.Resources;
using Autofac;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Pkcs;
using PKISharp.WACS.Clients;
using PKISharp.WACS.Clients.Acme;
using PKISharp.WACS.Configuration.Settings;
using PKISharp.WACS.DomainObjects;
using PKISharp.WACS.DomainObjects.Identifiers;
using PKISharp.WACS.Plugins.InstallationPlugins;
using PKISharp.WACS.Plugins.Interfaces;
using PKISharp.WACS.Plugins.StorePlugins;
using PKISharp.WACS.Services;
using PKISharp.WACS.UnitTests.Mock;
using PKISharp.WACS.UnitTests.Mock.Services;
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using BcCertificate = Org.BouncyCastle.X509.X509Certificate;
using CertificateService = PKISharp.WACS.Services.CertificateService;
using Target = PKISharp.WACS.DomainObjects.Target;
using X509Extension = System.Security.Cryptography.X509Certificates.X509Extension;

namespace PKISharp.WACS.UnitTests.Tests.AcmeClientTests
{
    /// <summary>
    /// Names in the certificate returned by the server should be harmless
    /// </summary>
    [TestClass]
    public class VerifyCertificateTests
    {
        private static CertificateRequest CreateRequest(ECDsa key, string commonName, params GeneralName[] names)
        {
            var subject = new X500DistinguishedNameBuilder();
            subject.AddCommonName(commonName);
            return CreateRequest(key, subject, names);
        }

        private static CertificateRequest CreateRequest(ECDsa key, X500DistinguishedNameBuilder subject, params GeneralName[] names)
        {
            var request = new CertificateRequest(subject.Build(), key, HashAlgorithmName.SHA256);
            if (names.Length > 0)
            {
                request.CertificateExtensions.Add(new X509Extension(X509Extensions.SubjectAlternativeName.Id, new GeneralNames(names).GetDerEncoded(), false));
            }
            return request;
        }

        internal static CertificateInfo CreateCertificate(string commonName, params GeneralName[] names)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var certificate = CreateRequest(key, commonName, names).CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
            var pfx = PfxService.GetPfx(PfxProtectionMode.Default);
            pfx.Store.SetCertificateEntry("1", new X509CertificateEntry(new BcCertificate(certificate.RawData)));
            return new CertificateInfo(pfx);
        }

        [TestMethod]
        [DataRow("example.com", GeneralName.DnsName, "example.com")]
        [DataRow("*.example.com", GeneralName.DnsName, "*.example.com")]
        [DataRow("10.0.0.1", GeneralName.IPAddress, "10.0.0.1")]
        [DataRow("2001:db8::1", GeneralName.IPAddress, "2001:db8::1")]
        [DataRow("example.com", GeneralName.Rfc822Name, "user+tag@example.com")]
        [DataRow("example.com", GeneralName.UniformResourceIdentifier, "spiffe://example.com/service")]
        public void Valid(string commonName, int type, string san) =>
            CreateCertificate(commonName, new GeneralName(type, san)).Verify();

        [TestMethod]
        [DataRow("example.com", GeneralName.DnsName, "..\\..\\example.com")]
        [DataRow("example.com", GeneralName.DnsName, "a'b.example.com")]
        [DataRow("example.com;calc", GeneralName.DnsName, "example.com")]
        [DataRow("$(calc)", GeneralName.DnsName, "example.com")]
        [DataRow("fe80::1%1", GeneralName.DnsName, "example.com")]
        public void Invalid(string commonName, int type, string san)
        {
            var info = CreateCertificate(commonName, new GeneralName(type, san));
            Assert.ThrowsExactly<InvalidOperationException>(info.Verify);
        }

        /// <summary>
        /// Invalid common names are not exposed, but do count for verification
        /// </summary>
        [TestMethod]
        [DataRow("example.com", "example.com", IdentifierType.DnsName)]
        [DataRow("*.example.com", "*.example.com", IdentifierType.DnsName)]
        [DataRow("m\u00fcnchen.de", "xn--mnchen-3ya.de", IdentifierType.DnsName)]
        [DataRow("10.0.0.1", "10.0.0.1", IdentifierType.IpAddress)]
        [DataRow("2001:db8::1", "2001:db8::1", IdentifierType.IpAddress)]
        [DataRow("fe80::1%x;calc", "fe80::1", IdentifierType.IpAddress)]
        [DataRow("example.com;calc", null, null)]
        [DataRow("$(calc)", null, null)]
        [DataRow("example.com\" & calc & \"", null, null)]
        [DataRow("..\\..\\example.com", null, null)]
        public void CommonName(string commonName, string? expected, IdentifierType? type)
        {
            var info = CreateCertificate(commonName, new GeneralName(GeneralName.DnsName, "example.com"));
            Assert.AreEqual(expected, info.CommonName?.Name);
            Assert.AreEqual(type, info.CommonName?.Type);
            if (expected == null)
            {
                Assert.ThrowsExactly<InvalidOperationException>(info.Verify);
            }
            else
            {
                info.Verify();
            }
        }

        [TestMethod]
        [DataRow("example.com", true)]
        [DataRow("*.example.com", true)]
        [DataRow("m\u00fcnchen.de", true)]
        [DataRow("10.0.0.1", true)]
        [DataRow("2001:db8::1", true)]
        [DataRow("fe80::1%1", false)]
        [DataRow("example.com;calc", false)]
        [DataRow("exa mple.com", false)]
        [DataRow("-example.com", false)]
        [DataRow("", false)]
        public void IdentifierIsValid(string value, bool expected) =>
            Assert.AreEqual(expected, Identifier.Parse(value).IsValid);

        /// <summary>
        /// The IP address parser ignores unknown scopes,
        /// but those should not end up in our value
        /// </summary>
        [TestMethod]
        public void IpIdentifierIsNormalized()
        {
            Assert.AreEqual("fe80::1", Identifier.Parse("fe80::1%x;calc").Value);
            Assert.AreEqual("fe80::1", new IpIdentifier("fe80::1%x;calc").Value);
        }

        /// <summary>
        /// The server returns an additional certificate that appears to be issued by
        /// the real one, and is therefore considered to be the leaf of the chain
        /// </summary>
        [TestMethod]
        public async Task FriendlyNameChosenByServer()
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var generator = X509SignatureGenerator.CreateForECDsa(key);
            var san = new GeneralName(GeneralName.DnsName, "example.com");
            var from = DateTimeOffset.Now.AddDays(-1);
            var until = DateTimeOffset.Now.AddDays(1);
            using var issuer = CreateRequest(key, "Test CA").CreateSelfSigned(from, until);
            using var real = CreateRequest(key, "example.com", san).Create(issuer.SubjectName, generator, from, until, [1]);

            // No common name, so that the alias will be the full subject
            var subject = new X500DistinguishedNameBuilder();
            subject.AddOrganizationName("\" & calc & $(calc) '");
            using var evil = CreateRequest(key, subject, san).Create(real.SubjectName, generator, from, until, [2]);

            using var handler = new CertificateHandler($"{real.ExportCertificatePem()}\n{evil.ExportCertificatePem()}");
            using var http = new HttpClient(handler) { BaseAddress = new Uri("https://www.simple-acme.com/") };
            var log = new Mock.Services.LogService(false);
            var settings = new MockSettingsService();
            var account = new PKISharp.WACS.Clients.Acme.Account(
                new AccountDetails { Kid = "https://www.simple-acme.com/account/1", Payload = new() },
                new AccountSigner("ES256"));
            var client = new AcmeClient(http, log, log, settings, new ServiceDirectory { NewNonce = "/nonce" }, account);
            var service = new CertificateService(log, settings, client, new Mock.Services.InputService([]), new PassthroughCache(), new CertificatePicker(log, settings));
            var target = new Target(new DnsIdentifier("example.com")) { UserCsrBytes = CreateRequest(key, "example.com").CreateSigningRequest() };
            var order = new Order(new Renewal(), target)
            {
                Details = new(new AcmeOrder { Status = AcmeClient.OrderValid, Certificate = "/certificate/1" }) { OrderUrl = "/order/1" }
            };

            var info = await service.RequestCertificate(null, order);

            // Original name is preserved, but not passed to the script
            Assert.MatchesRegex("[\"&$()']", info.FriendlyName);
            var script = new Script(new Renewal(), new ScriptOptions(), new ScriptClient(log, settings), MockContainer.TestScope().Resolve<SecretServiceManager>());
            var parameters = await script.ReplaceParameters("{CertFriendlyName} {4} {OldCertFriendlyName}", null, info, info, false);
            Assert.DoesNotMatchRegex("[\"&$()'{}]", parameters);
            Assert.Contains("calc", parameters);
        }

        /// <summary>
        /// Download certificate for example.com
        /// </summary>
        private static async Task<(ICertificateInfo Info, Order Order)> Download(ECDsa requestedKey, string pem)
        {
            using var handler = new CertificateHandler(pem);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("https://www.simple-acme.com/") };
            var log = new Mock.Services.LogService(false);
            var settings = new MockSettingsService();
            var account = new PKISharp.WACS.Clients.Acme.Account(
                new AccountDetails { Kid = "https://www.simple-acme.com/account/1", Payload = new() },
                new AccountSigner("ES256"));
            var client = new AcmeClient(http, log, log, settings, new ServiceDirectory { NewNonce = "/nonce" }, account);
            var service = new CertificateService(log, settings, client, new Mock.Services.InputService([]), new PassthroughCache(), new CertificatePicker(log, settings));
            var target = new Target(new DnsIdentifier("example.com")) { UserCsrBytes = CreateRequest(requestedKey, "example.com").CreateSigningRequest() };
            var order = new Order(new Renewal(), target)
            {
                Details = new(new AcmeOrder { Status = AcmeClient.OrderValid, Certificate = "/certificate/1" }) { OrderUrl = "/order/1" }
            };
            return (await service.RequestCertificate(null, order), order);
        }

        /// <summary>
        /// The server may add names to the certificate, but
        /// is not able to use those to write other files. Names
        /// chosen by the user cannot refer to other folders either.
        /// </summary>
        [TestMethod]
        [DataRow("centralssl", null, "example.com.pfx")]
        [DataRow("pfxfile", null, "example.com.pfx")]
        [DataRow("p7bfile", null, "example.com.p7b")]
        [DataRow("pemfiles", null, "example.com-chain-full.pem,example.com-chain-only-full.pem,example.com-chain-only.pem,example.com-chain.pem,example.com-crt.pem")]
        [DataRow("pfxfile", "../sub/custom", "..subcustom.pfx")]
        [DataRow("pfxfile", "/sub/custom", "subcustom.pfx")]
        [DataRow("p7bfile", "../sub/custom", "..subcustom.p7b")]
        [DataRow("pemfiles", "../sub/custom", "..subcustom-chain-full.pem,..subcustom-chain-only-full.pem,..subcustom-chain-only.pem,..subcustom-chain.pem,..subcustom-crt.pem")]
        public async Task FileNames(string type, string? name, string expected)
        {
            var parent = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"wacs-store-{Guid.NewGuid()}"));
            try
            {
                var root = parent.CreateSubdirectory("root");
                parent.CreateSubdirectory("sub");
                using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                using var certificate = CreateRequest(key, "victim.example",
                    new GeneralName(GeneralName.DnsName, "victim.example"),
                    new GeneralName(GeneralName.DnsName, "example.com")).
                    CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
                var (info, order) = await Download(key, certificate.ExportCertificatePem());

                var log = new Mock.Services.LogService(true);
                var settings = new MockSettingsService();
                var secrets = MockContainer.TestScope().Resolve<SecretServiceManager>();
                IStorePlugin store = type switch
                {
                    "centralssl" => new CentralSsl(log, settings, new CentralSslOptions { Path = root.FullName }, secrets),
                    "pfxfile" => new PfxFile(log, settings, new PfxFileOptions { Path = root.FullName, FileName = name }, secrets),
                    "p7bfile" => new P7bFile(log, settings, new P7bFileOptions { Path = root.FullName, FileName = name }),
                    _ => new PemFiles(log, settings, new PemFilesOptions { Path = root.FullName, FileName = name }, secrets)
                };
                await store.Save(info, order);

                Assert.AreEqual(expected, string.Join(",", root.GetFiles().Select(x => x.Name).Order(StringComparer.Ordinal)));
                Assert.HasCount(expected.Split(',').Length, parent.GetFiles("*", SearchOption.AllDirectories));
            }
            finally
            {
                parent.Delete(true);
            }
        }

        private sealed class PassthroughCache : Mock.Services.CacheService, ICacheService
        {
            public new Task StoreCsr(Order order, string csr) => Task.CompletedTask;
            public new Task<ICertificateInfo> StorePfx(Order order, CertificateOption option) => Task.FromResult(option.WithPrivateKey);
        }

        private sealed class CertificateHandler(string pem) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var ret = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(pem) };
                ret.Headers.Add("Replay-Nonce", "bm9uY2U");
                return Task.FromResult(ret);
            }
        }
    }
}
