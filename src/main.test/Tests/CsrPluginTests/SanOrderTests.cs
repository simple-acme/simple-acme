using Microsoft.VisualStudio.TestTools.UnitTesting;
using Org.BouncyCastle.Asn1.X509;
using PKISharp.WACS.DomainObjects;
using PKISharp.WACS.DomainObjects.Identifiers;
using PKISharp.WACS.Plugins.CsrPlugins;
using PKISharp.WACS.Plugins.Interfaces;
using PKISharp.WACS.Services.Serialization;
using PKISharp.WACS.UnitTests.Mock.Services;
using System.Linq;
using System.Threading.Tasks;
using Target = PKISharp.WACS.DomainObjects.Target;

namespace PKISharp.WACS.UnitTests.Tests.CsrPluginTests
{
    [TestClass]
    public class SanOrderTests
    {
        /// <summary>
        /// Generate a CSR and return the names in its SAN extension
        /// </summary>
        /// <param name="commonName"></param>
        /// <param name="parts">Comma separated identifiers for each target part</param>
        /// <returns></returns>
        private static async Task<string> GetSan(string? commonName, params string[] parts)
        {
            var log = new LogService(false);
            var psFactory = new ProtectedStringFactory(new MockProtector(), log);
            ICsrPlugin plugin = new Ec(log, new MockSettingsService(), psFactory, new EcOptions());
            var target = new Target(
                "test",
                commonName == null ? null : new DnsIdentifier(commonName),
                [.. parts.Select(p => new TargetPart(p.Split(',').Select(Identifier.Parse)))]);
            var csr = await plugin.GenerateCsr(target, null);
            var san = GeneralNames.FromExtensions(
                csr.GetRequestedExtensions(),
                X509Extensions.SubjectAlternativeName);
            return string.Join(",", san.GetNames().Select(n => n.TagNo == GeneralName.IPAddress ? "ip" : n.Name.ToString()));
        }

        [TestMethod]
        [DataRow("c.example.com", "a.example.com,b.example.com,c.example.com", "c.example.com,a.example.com,b.example.com")]
        [DataRow("C.example.com", "a.example.com,c.example.com", "c.example.com,a.example.com")]
        [DataRow("bücher.example.com", "a.example.com,xn--bcher-kva.example.com", "xn--bcher-kva.example.com,a.example.com")]
        [DataRow("b.example.com", "10.0.0.1,a.example.com,b.example.com", "b.example.com,ip,a.example.com")]
        public async Task CommonNameFirst(string commonName, string identifiers, string expected) =>
            Assert.AreEqual(expected, await GetSan(commonName, identifiers));

        [TestMethod]
        public async Task CommonNameInOtherPart() =>
            Assert.AreEqual(
                "c.example.com,b.example.com,a.example.com",
                await GetSan("c.example.com", "b.example.com,a.example.com", "a.example.com,c.example.com"));

        [TestMethod]
        [DataRow("b.example.com")]
        [DataRow("missing.example.com")]
        [DataRow(null)]
        public async Task OrderUnchanged(string? commonName) =>
            Assert.AreEqual(
                "b.example.com,c.example.com,a.example.com",
                await GetSan(commonName, "b.example.com,c.example.com,a.example.com"));
    }
}
