using Microsoft.VisualStudio.TestTools.UnitTesting;
using Org.BouncyCastle.Asn1.X509;
using PKISharp.WACS.Configuration.Settings;
using PKISharp.WACS.Configuration.Settings.Types;
using PKISharp.WACS.Configuration.Settings.Types.Store;
using PKISharp.WACS.DomainObjects;
using PKISharp.WACS.DomainObjects.Identifiers;
using PKISharp.WACS.Extensions;
using PKISharp.WACS.Plugins.Interfaces;
using PKISharp.WACS.Plugins.StorePlugins;
using PKISharp.WACS.Services;
using PKISharp.WACS.UnitTests.Mock;
using PKISharp.WACS.UnitTests.Tests.AcmeClientTests;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Mocks = PKISharp.WACS.UnitTests.Mock.Services;

namespace PKISharp.WACS.UnitTests.Tests.StorePluginTests
{
    /// <summary>
    /// Environment variables are accepted in the path, 
    /// so the files also have to end up in the right place
    /// </summary>
    [TestClass]
    public class PathTests
    {
        private const string Host = "example.com";

        private readonly Mocks.LogService _log = new(true);
        private readonly string _variable = $"WACS_TEST_{Guid.NewGuid():N}";
        private DirectoryInfo _root = null!;
        private DirectoryInfo _store = null!;
        private string ConfiguredPath => Path.Combine($"%{_variable}%", "certs");

        [TestInitialize]
        public void Init()
        {
            _root = Directory.CreateTempSubdirectory("wacs-store-");
            _store = _root.CreateSubdirectory("certs");
            Environment.SetEnvironmentVariable(_variable, _root.FullName);
        }

        [TestCleanup]
        public void Cleanup()
        {
            Environment.SetEnvironmentVariable(_variable, null);
            _root.Delete(true);
        }

        private class NameInfo : IFriendlyNameInfo
        {
            public string GetIntermediate(string? baseName = null) => baseName ?? Host;
            public IReadOnlyCollection<Identifier> Identifiers => [new DnsIdentifier(Host)];
        }

        private static CertificateInfo Certificate() => 
            VerifyCertificateTests.CreateCertificate(Host, new GeneralName(GeneralName.DnsName, Host));

        /// <summary>
        /// Path comes from the renewal or from settings.json
        /// </summary>
        private IStorePlugin Create(string type, bool fromSettings)
        {
            var path = fromSettings ? null : ConfiguredPath;
            var defaultPath = fromSettings ? ConfiguredPath : null;
            var settings = new Mocks.MockSettingsService(new Settings()
            {
                Store = new StoreSettings()
                {
                    CentralSsl = new CentralSslSettings() { DefaultPath = defaultPath },
                    P7bFile = new P7bFileSettings() { DefaultPath = defaultPath },
                    PemFiles = new PemFilesSettings() { DefaultPath = defaultPath },
                    PfxFile = new PfxFileSettings() { DefaultPath = defaultPath }
                }
            });
            var plugins = new PluginService(_log, new Mocks.MockAssemblyService(_log));
            var secrets = new SecretServiceManager(MockContainer.TestScope(), new Mocks.InputService([]), plugins, _log);
            return type switch
            {
                CentralSsl.Trigger => new CentralSsl(_log, settings, new CentralSslOptions() { Path = path }, secrets),
                P7bFile.Trigger => new P7bFile(_log, settings, new P7bFileOptions() { Path = path }),
                PemFiles.Trigger => new PemFiles(_log, settings, new PemFilesOptions() { Path = path }, secrets),
                _ => new PfxFile(_log, settings, new PfxFileOptions() { Path = path }, secrets)
            };
        }

        [TestMethod]
        [DataRow(CentralSsl.Trigger, false, "example.com.pfx")]
        [DataRow(CentralSsl.Trigger, true, "example.com.pfx")]
        [DataRow(P7bFile.Trigger, false, "example.com.p7b")]
        [DataRow(P7bFile.Trigger, true, "example.com.p7b")]
        [DataRow(PemFiles.Trigger, false, "example.com-crt.pem")]
        [DataRow(PemFiles.Trigger, true, "example.com-crt.pem")]
        [DataRow(PfxFile.Trigger, false, "example.com.pfx")]
        [DataRow(PfxFile.Trigger, true, "example.com.pfx")]
        public async Task SaveExpandsVariables(string type, bool fromSettings, string expected)
        {
            var info = await Create(type, fromSettings).Save(Certificate(), new NameInfo());
            Assert.IsTrue(File.Exists(Path.Combine(_store.FullName, expected)));
            // Used for {StorePath} in installation scripts
            Assert.AreEqual(_store.FullName, info?.Path);
        }

        [TestMethod]
        public async Task CentralSslDeleteExpandsVariables()
        {
            var store = Create(CentralSsl.Trigger, false);
            var certificate = Certificate();
            await store.Save(certificate, new NameInfo());
            Assert.IsTrue(_store.EnumerateFiles().Any());
            await store.Delete(certificate, new NameInfo());
            Assert.IsFalse(_store.EnumerateFiles().Any());
        }

        [TestMethod]
        public void ValidPathReturnsExpanded()
        {
            Assert.IsTrue(ConfiguredPath.ValidPath(_log, out var expanded));
            Assert.AreEqual(_store.FullName, expanded);
        }

        [TestMethod]
        [DataRow(null)]
        [DataRow(" ")]
        [DataRow("missing")]
        public void InvalidPathReturnsNothing(string? input)
        {
            var path = input == "missing" ? Path.Combine(ConfiguredPath, input) : input;
            Assert.IsFalse(path.ValidPath(new Mocks.LogService(), out var expanded));
            Assert.IsNull(expanded);
        }
    }
}
