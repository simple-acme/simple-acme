using Microsoft.VisualStudio.TestTools.UnitTesting;
using PKISharp.WACS.Configuration.Settings;
using PKISharp.WACS.Configuration.Settings.Types;
using PKISharp.WACS.Configuration.Settings.Types.Notification;
using PKISharp.WACS.Services;
using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace PKISharp.WACS.UnitTests.Tests.SettingsTests
{
    [TestClass]
    public class PublicSuffixListTests
    {
        [TestMethod]
        [DataRow("host01.sub._acme.example.com", "example.com")]
        [DataRow("host01.sub.acme.example.com", "example.com")]
        [DataRow("sub._acme.example.com", "example.com")]
        [DataRow("_acme.example.com", "example.com")]
        [DataRow("example.com", "example.com")]
        [DataRow("eXaMplE.com", "example.com")]
        [DataRow("frisör.com", "frisör.com")]
        [DataRow("xn--frisr-mua.com", "xn--frisr-mua.com")]
        [DataRow("XN--frisr-mua.com", "xn--frisr-mua.com")]
        public void Nager(string? full, string? registerable)
        {
            var log = new Mock.Services.LogService();
            var proxy = new Mock.Services.ProxyService();
            var settings = new Mock.Services.MockSettingsService(new Settings
            {
                Acme = new AcmeSettings { PublicSuffixListUri = "" }
            });
            var x = new DomainParseService(log, proxy, settings);
            x.Initialize().Wait();
            var ret = x.GetRegisterableDomain(full!);
            Assert.AreEqual(registerable, ret);
        }

        [TestMethod]
        public void Basic()
        {
            var globalSettings = new Settings
            {
                Acme = new AcmeSettings()
                {
                    PublicSuffixListUri = "https://publicsuffix.org/list/public_suffix_list.dat"
                }
            };
            var x = new InheritSettings(globalSettings);
            Assert.AreEqual(new Uri("https://publicsuffix.org/list/public_suffix_list.dat"), x.Acme.PublicSuffixListUri);
        }

        [TestMethod]
        public void Specific()
        {
            var globalSettings = new Settings
            {
                Acme = new AcmeSettings()
                {
                    PublicSuffixListUri = "https://localhost:4943/public_suffix_list.dat"
                }
            };
            var x = new InheritSettings(globalSettings);
            Assert.AreEqual(new Uri("https://localhost:4943/public_suffix_list.dat"), x.Acme.PublicSuffixListUri);
        }

        [TestMethod]
        public void Default()
        {
            var globalSettings = new Settings();
            var x = new InheritSettings(globalSettings);
            Assert.AreEqual(new Uri("https://publicsuffix.org/list/public_suffix_list.dat"), x.Acme.PublicSuffixListUri);
        }

        [TestMethod]
        public void Empty()
        {
            var globalSettings = new Settings
            {
                Acme = new AcmeSettings()
                {
                    PublicSuffixListUri = ""
                }
            };
            var x = new InheritSettings(globalSettings);
            Assert.IsNull(x.Acme.PublicSuffixListUri);
        }

        [TestMethod]
        public void OverruledEmptyVale()
        {
            var globalSettings = new Settings
            {
                Acme = new AcmeSettings()
                {
                    PublicSuffixListUri = ""
                }
            };
            var localSettings = new Settings
            {
                Acme = new AcmeSettings()
                {
                    PublicSuffixListUri = "https://publicsuffix.org/list/public_suffix_list.dat"
                }
            };
            var x = new InheritSettings(localSettings, globalSettings);
            Assert.AreEqual(new Uri("https://publicsuffix.org/list/public_suffix_list.dat"), x.Acme.PublicSuffixListUri);
        }

        [TestMethod]
        public void OverruledDefault()
        {
            var globalSettings = new Settings();
            var localSettings = new Settings
            {
                Acme = new AcmeSettings()
                {
                    PublicSuffixListUri = "https://localhost"
                }
            };
            var x = new InheritSettings(localSettings, globalSettings);
            Assert.AreEqual(new Uri("https://localhost"), x.Acme.PublicSuffixListUri);
        }

        [TestMethod]
        public void OverruledDefault2()
        {
            var localSettings = new Settings();
            var globalSettings = new Settings
            {
                Acme = new AcmeSettings()
                {
                    PublicSuffixListUri = "https://localhost"
                }
            };
            var x = new InheritSettings(localSettings, globalSettings);
            Assert.AreEqual(new Uri("https://localhost"), x.Acme.PublicSuffixListUri);
        }

        [TestMethod]
        public void OverruledDefault3()
        {
            var globalSettings = new Settings();
            var localSettings = new Settings
            {
                Acme = new AcmeSettings()
                {
                    PublicSuffixListUri = ""
                }
            };
            var x = new InheritSettings(localSettings, globalSettings); 
            Assert.IsNull(x.Acme.PublicSuffixListUri);
        }

        [TestMethod]
        public void ThreeLevel()
        {
            var globalSettings = new Settings();
            var localSettings = new Settings
            {
                Acme = new AcmeSettings()
                {
                    PublicSuffixListUri = "https://localhost"
                }
            };
            var renewallSettings = new Settings
            {
                Acme = new AcmeSettings()
                {
                    PublicSuffixListUri = ""
                }
            };
            var x = new InheritSettings(renewallSettings, localSettings, globalSettings); 
            Assert.IsNull(x.Acme.PublicSuffixListUri);
        }
    }

    [TestClass]
    public class PolicySettingsTests
    {
        [TestMethod]
        public void AppliesDottedPolicyValue()
        {
            var settings = new Settings();

            Assert.IsTrue(PolicySettings.ApplyValue(settings, "Acme.DefaultBaseUri", "https://policy.example/directory"));
            Assert.AreEqual(new Uri("https://policy.example/directory"), settings.Acme?.DefaultBaseUri);
        }

        [TestMethod]
        public void AppliesDwordAsBool()
        {
            var settings = new Settings();

            Assert.IsTrue(PolicySettings.ApplyValue(settings, "Acme.PostAsGet", 0));
            Assert.AreEqual(false, settings.Acme?.PostAsGet);
        }

        [TestMethod]
        public void IgnoresUnknownSetting()
        {
            var settings = new Settings();

            Assert.IsFalse(PolicySettings.ApplyValue(settings, "Acme.UnknownPolicyValue", "value"));
        }

        [TestMethod]
        public void AppliesStringArrayPolicyValue()
        {
            var settings = new Settings();

            Assert.IsTrue(PolicySettings.ApplyValue(
                settings,
                "Validation.Dns.Servers",
                new[] { "1.1.1.1", "8.8.8.8" }));
            CollectionAssert.AreEqual(
                new[] { "1.1.1.1", "8.8.8.8" },
                settings.Validation?.Dns?.Servers?.ToArray());
        }

        [TestMethod]
        public void GeneratesEdgeStyleTemplates()
        {
            var output = Path.Combine(
                Infrastructure.Directory.Temp().FullName,
                "policy-template-test");
            if (Directory.Exists(output))
            {
                Directory.Delete(output, true);
            }

            var service = new PolicyTemplateService(
                new Mock.Services.LogService(false));
            service.Generate(output);

            var admx = XDocument.Load(
                Path.Combine(output, "simple-acme.admx"));
            var adml = XDocument.Load(
                Path.Combine(output, "en-US", "simple-acme.adml"));

            Assert.IsTrue(admx.Descendants().Any(x =>
                x.Name.LocalName == "policy"));
            Assert.IsTrue(admx.Descendants().Any(x =>
                x.Name.LocalName == "boolean"));
            Assert.IsTrue(admx.Descendants().Any(x =>
                x.Name.LocalName == "decimal"));
            Assert.IsTrue(admx.Descendants().Any(x =>
                x.Name.LocalName == "text"));
            Assert.IsTrue(admx.Descendants().Any(x =>
                x.Name.LocalName == "list"));
            Assert.IsTrue(adml.Descendants().Any(x =>
                x.Name.LocalName == "textBox"));
            Assert.IsTrue(File.Exists(
                Path.Combine(output, "simple-acme.admx.zip")));
        }

        [TestMethod]
        public void ServerSettingsOverridePolicyInheritance()
        {
            var json = new Settings
            {
                Acme = new AcmeSettings { PublicSuffixListUri = "https://json.example/list" }
            };
            var machinePolicy = new Settings
            {
                Acme = new AcmeSettings { PublicSuffixListUri = "https://machine.example/list" }
            };
            var userPolicy = new Settings
            {
                Acme = new AcmeSettings { PublicSuffixListUri = "https://user.example/list" }
            };
            var server = new Settings
            {
                Acme = new AcmeSettings { PublicSuffixListUri = "https://server.example/list" }
            };

            var inherited = new InheritSettings(json);
            inherited = inherited.MergeTyped(machinePolicy, inherited.BaseUri);
            inherited = inherited.MergeTyped(userPolicy, inherited.BaseUri);
            inherited = inherited.MergeTyped(server, inherited.BaseUri);

            Assert.AreEqual(
                new Uri("https://server.example/list"),
                inherited.Acme.PublicSuffixListUri);
        }

        [TestMethod]
        public void UserPolicyOverridesMachinePolicy()
        {
            var json = new Settings();
            var machinePolicy = new Settings
            {
                Acme = new AcmeSettings { PublicSuffixListUri = "https://machine.example/list" }
            };
            var userPolicy = new Settings
            {
                Acme = new AcmeSettings { PublicSuffixListUri = "https://user.example/list" }
            };

            var inherited = new InheritSettings(json);
            inherited = inherited.MergeTyped(machinePolicy, inherited.BaseUri);
            inherited = inherited.MergeTyped(userPolicy, inherited.BaseUri);

            Assert.AreEqual(
                new Uri("https://user.example/list"),
                inherited.Acme.PublicSuffixListUri);
        }
    }

    [TestClass]
    public class EmailSettingsTests
    {
        [TestMethod]
        public void SmtpLocalDomainDefaultsToNull()
        {
            var settings = new InheritSettings(new Settings());

            Assert.IsNull(settings.Notification.Email!.SmtpLocalDomain);
        }

        [TestMethod]
        public void SmtpLocalDomainCanBeConfigured()
        {
            var globalSettings = new Settings
            {
                Notification = new NotificationSettings
                {
                    Email = new EmailSettings
                    {
                        SmtpLocalDomain = "mail.example.com"
                    }
                }
            };
            var settings = new InheritSettings(globalSettings);

            Assert.AreEqual("mail.example.com", settings.Notification.Email!.SmtpLocalDomain);
        }
    }
}
