using Autofac;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PKISharp.WACS.Plugins.ValidationPlugins.Dns;
using PKISharp.WACS.Services;
using PKISharp.WACS.UnitTests.Mock;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace PKISharp.WACS.UnitTests.Tests.ValidationPluginTests
{
    [TestClass]
    public class GodaddyOptionsTests
    {
        private static GodaddyOptionsFactory Factory(ILifetimeScope scope) => new(scope.Resolve<ArgumentsInputService>());

        [TestMethod]
        public async Task PatIsASecretAndDoesNotRequireClassicCredentials()
        {
            using var scope = MockContainer.TestScope(commandLine: "--pat test-pat");
            var factory = Factory(scope);
            var options = await factory.Default();
            Assert.IsNotNull(options);
            Assert.AreEqual("test-pat", options.Pat?.Value);
            Assert.IsNull(options.ApiKey);
            Assert.IsNull(options.ApiSecret);
            var (argument, _) = factory.Describe(options).Single();
            Assert.AreEqual("pat", argument.ArgumentName);
            Assert.IsTrue(argument.Secret);
        }

        [TestMethod]
        public async Task ClassicCredentialsStillWork()
        {
            using var scope = MockContainer.TestScope(commandLine: "--apikey test-key --apisecret test-secret");
            var options = await Factory(scope).Default();
            Assert.IsNotNull(options);
            Assert.IsNull(options.Pat);
            Assert.AreEqual("test-key", options.ApiKey?.Value);
            Assert.AreEqual("test-secret", options.ApiSecret?.Value);
        }

        [TestMethod]
        [DataRow("--apikey")]
        [DataRow("--apisecret")]
        public async Task CannotMixCredentials(string argument)
        {
            using var scope = MockContainer.TestScope(commandLine: $"--pat test-pat {argument} classic");
            await Assert.ThrowsAsync<ArgumentException>(() => Factory(scope).Default());
        }

        [TestMethod]
        [DataRow("", "--pat")]
        [DataRow("--apikey test-key", "--apisecret")]
        [DataRow("--apisecret test-secret", "--apikey")]
        public async Task MissingCredentialsAreRejected(string arguments, string missing)
        {
            using var scope = MockContainer.TestScope(commandLine: arguments);
            var error = await Assert.ThrowsAsync<Exception>(() => Factory(scope).Default());
            Assert.Contains(missing, error.Message);
        }

        [TestMethod]
        public async Task InteractivePatUsesSecretPrompt()
        {
            using var scope = MockContainer.TestScope(["y", "1", "test-pat", "n"]);
            var options = await Factory(scope).Aquire(scope.Resolve<IInputService>(), RunLevel.Interactive);
            Assert.AreEqual("test-pat", options?.Pat?.Value);
        }

        [TestMethod]
        public async Task InteractiveClassicCredentialsStillWork()
        {
            using var scope = MockContainer.TestScope(["n", "1", "test-key", "n", "1", "test-secret", "n"]);
            var options = await Factory(scope).Aquire(scope.Resolve<IInputService>(), RunLevel.Interactive);
            Assert.IsNotNull(options);
            Assert.IsNull(options.Pat);
            Assert.AreEqual("test-key", options.ApiKey?.Value);
            Assert.AreEqual("test-secret", options.ApiSecret?.Value);
        }
    }
}
