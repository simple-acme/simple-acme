using Microsoft.VisualStudio.TestTools.UnitTesting;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.X509;
using PKISharp.WACS.Configuration.Settings;
using PKISharp.WACS.Configuration.Settings.Types;
using PKISharp.WACS.Configuration.Settings.Types.Csr;
using PKISharp.WACS.DomainObjects;
using PKISharp.WACS.DomainObjects.Identifiers;
using PKISharp.WACS.Extensions;
using PKISharp.WACS.Plugins.CsrPlugins;
using PKISharp.WACS.Plugins.Interfaces;
using PKISharp.WACS.Services;
using PKISharp.WACS.Services.Serialization;
using PKISharp.WACS.UnitTests.Mock.Services;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LogService = PKISharp.WACS.UnitTests.Mock.Services.LogService;
using Target = PKISharp.WACS.DomainObjects.Target;

namespace PKISharp.WACS.UnitTests.Tests.CsrPluginTests
{
    [TestClass]
    public class MlDsaTests
    {
        private const string Host = "www.example.com";

        private static MlDsa Plugin(string? parameterSet)
        {
            var log = new LogService(false);
            var settings = new MockSettingsService(new Settings()
            {
                Csr = new CsrSettings()
                {
                    MlDsa = new MlDsaSettings() { ParameterSet = parameterSet }
                }
            });
            return new MlDsa(log, settings, new ProtectedStringFactory(new MockProtector(), log), new MlDsaOptions());
        }

        private static async Task<Pkcs10CertificationRequest> Csr(ICsrPlugin plugin, string? keyPath = null)
        {
            var identifier = new DnsIdentifier(Host);
            var csr = await plugin.GenerateCsr(new Target("test", identifier, [new TargetPart([identifier])]), keyPath);
            // Parse again to test what the server will receive
            return new Pkcs10CertificationRequest(csr.GetDerEncoded());
        }

        [TestMethod]
        [DataRow("ML-DSA-44", "2.16.840.1.101.3.4.3.17", 1312)]
        [DataRow("ML-DSA-65", "2.16.840.1.101.3.4.3.18", 1952)]
        [DataRow("ML-DSA-87", "2.16.840.1.101.3.4.3.19", 2592)]
        [DataRow("ml-dsa-87", "2.16.840.1.101.3.4.3.19", 2592)]
        [DataRow(null, "2.16.840.1.101.3.4.3.18", 1952)]
        public async Task ParameterSets(string? parameterSet, string oid, int keyLength)
        {
            var csr = await Csr(Plugin(parameterSet));
            var info = csr.GetCertificationRequestInfo();
            Assert.IsTrue(csr.Verify());
            // RFC 9881: same identifier for key and signature, without parameters
            Assert.AreEqual(oid, csr.SignatureAlgorithm.Algorithm.Id);
            Assert.IsNull(csr.SignatureAlgorithm.Parameters);
            Assert.AreEqual(oid, info.SubjectPublicKeyInfo.Algorithm.Algorithm.Id);
            Assert.IsNull(info.SubjectPublicKeyInfo.Algorithm.Parameters);
            Assert.AreEqual(keyLength, info.SubjectPublicKeyInfo.PublicKey.GetBytes().Length);
            var san = GeneralNames.FromExtensions(csr.GetRequestedExtensions(), X509Extensions.SubjectAlternativeName);
            Assert.AreEqual(Host, san.GetNames().Single().Name.ToString());
        }

        [TestMethod]
        [DataRow("unknown")]
        [DataRow("")]
        public async Task InvalidParameterSet(string parameterSet) =>
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Csr(Plugin(parameterSet)));

        /// <summary>
        /// Used for --reuse-privatekey
        /// </summary>
        [TestMethod]
        [DataRow("ML-DSA-44", "ML-DSA-44")]
        [DataRow("ML-DSA-65", "ML-DSA-65")]
        [DataRow("ML-DSA-87", "ML-DSA-87")]
        [DataRow("ML-DSA-44", "ML-DSA-87")]
        public async Task ReuseKey(string first, string second)
        {
            var keyPath = Path.GetTempFileName();
            File.Delete(keyPath);
            try
            {
                var original = await Csr(Plugin(first), keyPath);
                var renewed = await Csr(Plugin(second), keyPath);
                Assert.IsTrue(renewed.Verify());
                Assert.AreEqual(original.GetPublicKey(), renewed.GetPublicKey());
            }
            finally
            {
                File.Delete(keyPath);
            }
        }

        /// <summary>
        /// Key cached by another plugin should not be used
        /// </summary>
        [TestMethod]
        public async Task ReplaceOtherKeyType()
        {
            var keyPath = Path.GetTempFileName();
            File.Delete(keyPath);
            try
            {
                var log = new LogService(false);
                await Csr(new Ec(log, new MockSettingsService(), new ProtectedStringFactory(new MockProtector(), log), new EcOptions()), keyPath);
                var csr = await Csr(Plugin(null), keyPath);
                Assert.IsInstanceOfType<MLDsaPublicKeyParameters>(csr.GetPublicKey());
            }
            finally
            {
                File.Delete(keyPath);
            }
        }

        /// <summary>
        /// Everything that happens to the key after issuance:
        /// saving and loading .pfx (cache) and .pem files
        /// </summary>
        [TestMethod]
        [DataRow("ML-DSA-44", PfxProtectionMode.Legacy)]
        [DataRow("ML-DSA-65", PfxProtectionMode.Aes256)]
        [DataRow("ML-DSA-87", PfxProtectionMode.Aes256)]
        public async Task StoreKey(string parameterSet, PfxProtectionMode mode)
        {
            var keys = await Plugin(parameterSet).GetKeys();
            var privateKey = (MLDsaPrivateKeyParameters)keys.Private;
            var generator = new X509V3CertificateGenerator();
            generator.SetSerialNumber(BigInteger.One);
            generator.SetIssuerDN(new X509Name($"CN={Host}"));
            generator.SetSubjectDN(new X509Name($"CN={Host}"));
            generator.SetNotBefore(DateTime.UtcNow.AddDays(-1));
            generator.SetNotAfter(DateTime.UtcNow.AddDays(1));
            generator.SetPublicKey(keys.Public);
            generator.AddExtension(X509Extensions.SubjectAlternativeName, false, new GeneralNames(new GeneralName(GeneralName.DnsName, Host)));
            var certificate = new X509CertificateEntry(generator.Generate(new Asn1SignatureFactory(parameterSet, privateKey)));

            var pfx = PfxService.GetPfx(mode);
            pfx.Store.SetKeyEntry("test", new AsymmetricKeyEntry(privateKey), [certificate]);
            var info = new CertificateInfo(pfx);
            var reloaded = PfxService.GetPfx(mode);
            reloaded.Store.Load(info.PfxStream("password"), "password".ToCharArray());
            AssertKey(privateKey, new CertificateInfo(reloaded).PrivateKey);

            var pem = PemService.GetPem(privateKey);
            Assert.StartsWith("-----BEGIN PRIVATE KEY-----", pem);
            AssertKey(privateKey, PemService.ParsePem<MLDsaPrivateKeyParameters>(pem));
        }

        private static void AssertKey(MLDsaPrivateKeyParameters expected, object? actual)
        {
            Assert.IsInstanceOfType<MLDsaPrivateKeyParameters>(actual);
            CollectionAssert.AreEqual(expected.GetEncoded(), ((MLDsaPrivateKeyParameters)actual).GetEncoded());
        }
    }
}
