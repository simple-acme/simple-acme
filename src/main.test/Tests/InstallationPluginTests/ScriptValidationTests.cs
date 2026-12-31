using ACMESharp.Authorizations;
using ACMESharp.Protocol.Resources;
using Autofac;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PKISharp.WACS.Clients;
using PKISharp.WACS.Context;
using PKISharp.WACS.DomainObjects;
using PKISharp.WACS.DomainObjects.Identifiers;
using PKISharp.WACS.Plugins;
using PKISharp.WACS.Plugins.Base;
using PKISharp.WACS.Plugins.Base.Options;
using PKISharp.WACS.Plugins.Interfaces;
using PKISharp.WACS.Plugins.ValidationPlugins.Any;
using PKISharp.WACS.Services;
using PKISharp.WACS.UnitTests.Mock;
using PKISharp.WACS.UnitTests.Mock.Services;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace PKISharp.WACS.UnitTests.Tests.InstallationPluginTests
{
    [TestClass]
    public class ScriptValidationTests
    {
        /// <summary>
        /// Invalid identifiers are refused for all types of challenges
        /// </summary>
        [TestMethod]
        [DataRow("dns", "example.com;calc")]
        [DataRow("dns", "$(calc)")]
        [DataRow("dns", "-example.com")]
        public async Task InvalidIdentifier(string type, string value)
        {
            var log = new Mock.Services.LogService(false);
            var settings = new MockSettingsService();
            var options = new ScriptOptions() { Script = "x.ps1" };
            var plugin = new Script(options, null!, log, new ScriptClient(log, settings), null!, null!, null!, settings);

            var testScope = MockContainer.TestScope();
            var meta = testScope.Resolve<IPluginService>().GetPlugins(Steps.Validation).First();
            var target = new Target(new DnsIdentifier("example.com"));
            var builder = new ContainerBuilder();
            builder.RegisterInstance(new PluginBackend<IValidationPlugin, IValidationPluginCapability, ValidationPluginOptions>(
                meta, plugin, new ScriptValidationCapability(target), options));
            using var scope = builder.Build();

            var order = new OrderContext(scope, new Order(new Renewal(), target), RunLevel.Unattended);
            var authorization = new AcmeAuthorization { Identifier = new AcmeIdentifier { Type = type, Value = value } };
            var context = new ValidationContext(scope, new(new(order, authorization, ""), target.Parts.First(), options, meta));
            foreach (var details in new IChallengeValidationDetails[] { new Dns01ChallengeValidationDetails(), new Http01ChallengeValidationDetails() })
            {
                context.ChallengeDetails = details;
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => plugin.PrepareChallenge(context));
            }
            Assert.HasCount(2, log.ErrorMessages);
        }

        /// <summary>
        /// Only quote the file name if that's not been done by the user already
        /// </summary>
        [TestMethod]
        [DataRow("x {FileName}", "x \"{FileName}\"")]
        [DataRow("{FileName} x", "\"{FileName}\" x")]
        [DataRow("x {filename} \"y\" {FileName} {Token}", "x \"{filename}\" \"y\" \"{FileName}\" {Token}")]
        [DataRow("it's {FileName}", "it's \"{FileName}\"")]
        [DataRow("x \"{FileName}\" y", null)]
        [DataRow("x '{FileName}' y", null)]
        [DataRow("x \"a {FileName} b\" y", null)]
        [DataRow("x 'a {FileName} b' y", null)]
        [DataRow("x -y:{FileName} C:\\{FileName} {FileName}.txt", null)]
        [DataRow("create {Identifier} {RecordName} {Token}", null)]
        public void QuoteFileName(string input, string? expected) =>
            Assert.AreEqual(expected ?? input, Script.QuoteFileName(input));

        /// <summary>
        /// File names starting with a dash should not be seen as a parameter by Powershell 
        /// </summary>
        [TestMethod]
        [OSCondition(OperatingSystems.Windows)]
        public async Task FileNameIsNotAParameter()
        {
            var file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.ps1");
            await File.WriteAllTextAsync(file, "param($First, $Second, [switch]$Evil)\nWrite-Output \"$First|$Second|$Evil\"");
            try
            {
                var client = new ScriptClient(new Mock.Services.LogService(false), new MockSettingsService());
                var arguments = Script.QuoteFileName("{FileName} \"a {FileName} b\"").Replace("{FileName}", "-Evil");
                var result = await client.RunScript(file, arguments);
                Assert.AreEqual("-Evil|a -Evil b|False", result.Output?.Trim());
            }
            finally
            {
                File.Delete(file);
            }
        }
    }
}
