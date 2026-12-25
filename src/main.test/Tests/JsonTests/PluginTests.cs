using Autofac;
using Autofac.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PKISharp.WACS.DomainObjects;
using PKISharp.WACS.Plugins.ValidationPlugins;
using PKISharp.WACS.Plugins.ValidationPlugins.Dns;
using PKISharp.WACS.Plugins.ValidationPlugins.Http;
using PKISharp.WACS.Services;
using PKISharp.WACS.Services.Encryption;
using PKISharp.WACS.Services.Serialization;
using PKISharp.WACS.UnitTests.Mock.Services;
using System;
using System.Text.Json;

namespace PKISharp.WACS.UnitTests.Tests.JsonTests
{
    [TestClass]
    public class PluginTests
    {
        private static ILifetimeScope? _container;
        private static IPluginService? _plugin;
        private static ILogService? _log;

        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            var builder = new ContainerBuilder();
            var log = new Mock.Services.LogService();
            var assembly = new AssemblyService(log);
            var plugin = new PluginService(log, assembly);  
            _ = builder.RegisterType<MockSettingsService>().As<ISettings>();
            _ = builder.RegisterInstance(assembly).As<AssemblyService>().SingleInstance();
            _ = builder.RegisterInstance(log).As<ILogService>();
            _ = builder.RegisterType<FtpJson>();
            _ = builder.RegisterType<AcmeJson>();
            _ = builder.RegisterType<GodaddyJson>();
            _ = builder.RegisterType<ProtectedStringFactory>().SingleInstance();
            _ = builder.RegisterType<MockProtector>().As<IProtector>().SingleInstance();

            _ = builder.RegisterInstance(plugin).As<IPluginService>().SingleInstance();
            _ = builder.Register(c => (ISharingLifetimeScope)c.Resolve<ILifetimeScope>()).As<ISharingLifetimeScope>().ExternallyOwned();
            WacsJson.Configure(builder);
            _container = builder.Build();
            _plugin = _container.Resolve<IPluginService>();
            _log = _container.Resolve<ILogService>();
        }

        private static Renewal Deserialize(string json)
        {
            var wacsJson = _container!.Resolve<WacsJson>();
            var renewal = JsonSerializer.Deserialize(json, wacsJson.Renewal);
            Assert.IsNotNull(renewal);
            return renewal;
        }

        [TestMethod]
        public void GodaddyCredentialsRoundTrip()
        {
            var factory = _container!.Resolve<ProtectedStringFactory>();
            var json = _container!.Resolve<WacsJson>();
            var renewal = new Renewal
            {
                TargetPluginOptions = new Plugins.TargetPlugins.ManualOptions(),
                ValidationPluginOptions = new GodaddyOptions { Pat = factory.Create("test-personal-token") }
            };
            var saved = JsonSerializer.Serialize(renewal, json.Renewal);
            Assert.DoesNotContain("test-personal-token", saved);
            var restored = (GodaddyOptions)Deserialize(saved).ValidationPluginOptions!;
            Assert.AreEqual("test-personal-token", restored.Pat?.Value);
            Assert.IsNull(restored.ApiKey);

            renewal.ValidationPluginOptions = new GodaddyOptions
            {
                ApiKey = factory.Create("test-key"),
                ApiSecret = factory.Create("test-secret")
            };
            saved = JsonSerializer.Serialize(renewal, json.Renewal);
            Assert.Contains("\"SecretSafe\"", saved);
            restored = (GodaddyOptions)Deserialize(saved).ValidationPluginOptions!;
            Assert.IsNull(restored.Pat);
            Assert.AreEqual("test-key", restored.ApiKey?.Value);
            Assert.AreEqual("test-secret", restored.ApiSecret?.Value);
        }

        [TestMethod]
        public void DeserializeTargetCorrect()
        {
            foreach (var target in _plugin!.GetPlugins(Steps.Source))
            {
                var input = @$"{{
                              ""TargetPluginOptions"": {{
                                ""Plugin"": ""{target.Id}""
                              }}
                            }}";
                var renewal = Deserialize(input);
                Assert.IsInstanceOfType(renewal.TargetPluginOptions, target.Options);
                Assert.AreEqual(_plugin.GetPlugin(renewal.TargetPluginOptions), target);
            }
        }

        [TestMethod]
        public void DeserializeTargetIncorrect()
        {
            var input = @$"{{
                              ""TargetPluginOptions"": {{
                                ""Plugin"": ""incorrect""
                              }}
                            }}";
            var renewal = Deserialize(input);
            Assert.IsNull(renewal.TargetPluginOptions);
        }

        [TestMethod]
        public void DeserializeValidationCorrect()
        {
            foreach (var plugin in _plugin!.GetPlugins(Steps.Validation))
            {
                var input = @$"{{
                              ""ValidationPluginOptions"": {{
                                ""Plugin"": ""{plugin.Id}""
                              }}
                            }}";
                var renewal = Deserialize(input);
                _log!.Information(plugin.Backend.Name);
                Assert.IsInstanceOfType(renewal.ValidationPluginOptions, plugin.Options);
                Assert.AreEqual(_plugin.GetPlugin(renewal.ValidationPluginOptions).Backend, plugin.Backend);
            }
        }

        [TestMethod]
        public void DeserializeCsrCorrect()
        {
            foreach (var plugin in _plugin!.GetPlugins(Steps.Csr))
            {
                var input = @$"{{
                              ""CsrPluginOptions"": {{
                                ""Plugin"": ""{plugin.Id}""
                              }}
                            }}";
                var renewal = Deserialize(input);
                _log!.Information(plugin.Backend.Name);
                Assert.IsInstanceOfType(renewal.CsrPluginOptions, plugin.Options);
                Assert.AreEqual(_plugin.GetPlugin(renewal.CsrPluginOptions!), plugin);
            }
        }

        [TestMethod]
        public void DeserializeOrderCorrect()
        {
            foreach (var plugin in _plugin!.GetPlugins(Steps.Order))
            {
                var input = @$"{{
                              ""OrderPluginOptions"": {{
                                ""Plugin"": ""{plugin.Id}""
                              }}
                            }}";
                var renewal = Deserialize(input);
                _log!.Information(plugin.Backend.Name);
                Assert.IsInstanceOfType(renewal.OrderPluginOptions, plugin.Options);
                Assert.AreEqual(_plugin.GetPlugin(renewal.OrderPluginOptions!), plugin);
            }
        }

        [TestMethod]
        public void DeserializeStoreCorrectSingle()
        {
            foreach (var plugin in _plugin!.GetPlugins(Steps.Store))
            {
                var input = @$"{{
                              ""StorePluginOptions"": {{
                                ""Plugin"": ""{plugin.Id}""
                              }}
                            }}";
                var renewal = Deserialize(input);
                _log!.Information(plugin.Backend.Name);
                Assert.IsInstanceOfType(renewal.StorePluginOptions[0], plugin.Options);
                Assert.AreEqual(_plugin.GetPlugin(renewal.StorePluginOptions[0]!), plugin);
            }
        }

        [TestMethod]
        public void DeserializeStoreCorrectArray()
        {
            foreach (var plugin in _plugin!.GetPlugins(Steps.Store))
            {
                var input = @$"{{
                              ""StorePluginOptions"": [{{
                                ""Plugin"": ""{plugin.Id}""
                              }}]
                            }}";
                var renewal = Deserialize(input);
                _log!.Information(plugin.Backend.Name);
                Assert.IsInstanceOfType(renewal.StorePluginOptions[0], plugin.Options);
                Assert.AreEqual(_plugin.GetPlugin(renewal.StorePluginOptions[0]!), plugin);
            }
        }

        [TestMethod]
        public void DeserializeInstallationCorrectArray()
        {
            foreach (var plugin in _plugin!.GetPlugins(Steps.Installation))
            {
                var input = @$"{{
                              ""InstallationPluginOptions"": [{{
                                ""Plugin"": ""{plugin.Id}""
                              }}]
                            }}";
                var renewal = Deserialize(input);
                _log!.Information(plugin.Backend.Name);
                Assert.IsInstanceOfType(renewal.InstallationPluginOptions[0], plugin.Options);
                Assert.AreEqual(_plugin.GetPlugin(renewal.InstallationPluginOptions[0]!), plugin);
            }
        }
    }
}
