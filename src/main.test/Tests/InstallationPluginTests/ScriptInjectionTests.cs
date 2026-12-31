using Autofac;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Org.BouncyCastle.Asn1.X509;
using PKISharp.WACS.Clients;
using PKISharp.WACS.Configuration.Settings;
using PKISharp.WACS.Configuration.Settings.Types;
using PKISharp.WACS.Configuration.Settings.Types.Notification;
using PKISharp.WACS.DomainObjects;
using PKISharp.WACS.Plugins.InstallationPlugins;
using PKISharp.WACS.Plugins.NotificationPlugins;
using PKISharp.WACS.Services;
using PKISharp.WACS.UnitTests.Mock;
using PKISharp.WACS.UnitTests.Mock.Services;
using PKISharp.WACS.UnitTests.Tests.AcmeClientTests;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PKISharp.WACS.UnitTests.Tests.InstallationPluginTests
{
    /// <summary>
    /// Values from external sources should never be interpreted as code
    /// </summary>
    [TestClass]
    public class ScriptInjectionTests
    {
        private const string Pwsh = "C:\\Program Files\\PowerShell\\7\\pwsh.exe";

        /// <summary>
        /// Each of these tries to write "INJECTED" to the output
        /// </summary>
        private static readonly string[] _payloads = [
            "a; Write-Host INJECTED",
            "a'; Write-Host INJECTED; '",
            "a\"; Write-Host INJECTED; \"",
            "a\u2019; Write-Host INJECTED; \u2018",
            "a\u201d; Write-Host INJECTED; \u201c",
            "$(Write-Host INJECTED)",
            "(Write-Host INJECTED)",
            "a`\"; Write-Host INJECTED; `\"",
            "a\\\"; Write-Host INJECTED; \\\"",
            "a}; Write-Host INJECTED; &{",
            "a | Write-Host INJECTED",
            "a\\",
            "a\\\\\"",
            "a`",
            "-Name",
            "\u2013Name",
            "@args",
            "#comment",
            "a, b  c",
            "$env:TEMP %TEMP%",
            "[Manual] www.example.com, (any host) @ 2026/12/31 10:00:00",
            "\ud83d\ude00 \u4f8b\u3048"
        ];

        /// <summary>
        /// Safe values should be safe no matter how the user has quoted them
        /// </summary>
        private const string Quoted = "'{v}' \"{v}\" \"it's {v}\" 'say \"{v}' ('{v}') \"$(echo '{v}')\" \"$(echo \"{v}\")\"";
        private const string Unquoted = "{v} x={v} \"$(echo {v})\" {v}";

        [OSCondition(OperatingSystems.Windows)]
        [TestMethod]
        [DataRow(null, DisplayName = "PSclassic")]
        [DataRow(Pwsh, DisplayName = "PScore")]
        public async Task PowerShellSafeValues(string? executable)
        {
            var log = new Mock.Services.LogService(false);
            var settings = new MockSettingsService(new Settings()
            {
                Script = new ScriptSettings() { PowershellExecutablePath = executable }
            });
            var client = new ScriptClient(log, settings);
            var script = Path.Combine(Infrastructure.Directory.Temp().FullName, $"{Guid.NewGuid()}.ps1");
            File.WriteAllText(script, "\"received $($args.Count)\"");
            try
            {
                var templates = new[] { Quoted, Unquoted };
                foreach (var chunk in _payloads.SelectMany(p => templates.Select(t => (payload: p, template: t))).Chunk(8))
                {
                    await Task.WhenAll(chunk.Select(async x =>
                    {
                        var replacements = new Dictionary<string, string?> { { "v", ScriptClient.SanitizeText(x.payload) } };
                        var parameters = await ScriptClient.ReplaceTokens(x.template, replacements);
                        var result = await client.RunScript(script, parameters);
                        var output = result.Output!.Trim();

                        // Without quotes the script may not be able to start,
                        // but nothing else should happen either
                        var expected = output == "received 7" && x.template == Quoted ||
                            (output == "" || output.StartsWith("received ") && !output.Contains('\n')) && x.template == Unquoted;
                        Assert.IsTrue(expected, $"{parameters} => {output}");
                    }));
                }
            }
            finally
            {
                File.Delete(script);
            }
        }

        [TestMethod]
        [DataRow(null, null)]
        [DataRow("", "")]
        [DataRow("a \"b\" & 'c' | %d% ^e <f> (g) !h! `i` $j;k\r\nl", "a _b_ _ _c_ _ _d_ _e _f_ _g_ _h_ _i_ _j_k__l")]
        [DataRow("http://x.y/z?a=1\"\\", "http://x.y/z?a=1_")]
        [DataRow("D\u00e9j\u00e0 vu \u2019\u201d\u02ba", "D\u00e9j\u00e0 vu ___")]
        [DataRow("\u4f8b\u3048\u30fc", "\u4f8b\u3048\u30fc")]
        [DataRow("[Manual] www.example.com @ 2026/12/31 10:00:00", "[Manual] www.example.com @ 2026/12/31 10:00:00")]
        [DataRow("[IIS] Default Web Site (+3 others)", "[IIS] Default Web Site _+3 others_")]
        public void SanitizeText(string? value, string? expected) =>
            Assert.AreEqual(expected, ScriptClient.SanitizeText(value));

        /// <summary>
        /// The script still runs when the common name is not valid
        /// </summary>
        [OSCondition(OperatingSystems.Windows)]
        [TestMethod]
        public async Task InvalidCommonNameStillRuns()
        {
            var path = Path.Combine(Infrastructure.Directory.Temp().FullName, $"{Guid.NewGuid()}.bat");
            File.WriteAllText(path, "@if not \"%~1\"==\"\" exit /b 1\r\n@if not \"%~2\"==\"x\" exit /b 1\r\n");
            try
            {
                var log = new Mock.Services.LogService(false);
                var client = new ScriptClient(log, new MockSettingsService());
                var options = new ScriptOptions() { Script = path, ScriptParameters = "\"{CertCommonName}\" x" };
                var script = new Script(new Renewal(), options, client, MockContainer.TestScope().Resolve<SecretServiceManager>());
                Assert.IsTrue(await script.Install([], VerifyCertificateTests.CreateCertificate("example.com & calc", new GeneralName(GeneralName.DnsName, "example.com")), null));
            }
            finally
            {
                File.Delete(path);
            }
        }

        /// <summary>
        /// End-to-end test for error messages in batch files
        /// </summary>
        [OSCondition(OperatingSystems.Windows)]
        [TestMethod]
        public async Task BatchNotification()
        {
            var id = Guid.NewGuid();
            var temp = Infrastructure.Directory.Temp().FullName;
            var script = Path.Combine(temp, $"{id}.bat");
            var received = Path.Combine(temp, $"{id}.txt");
            var injected = Path.Combine(temp, $"{id}.injected");
            File.WriteAllText(script, $"@echo %~1> \"{received}\"\r\n");
            try
            {
                var log = new Mock.Services.LogService(false);
                var settings = new MockSettingsService(new Settings()
                {
                    Notification = new NotificationSettings()
                    {
                        Script = new ScriptNotificationSettings() { Path = script, Parameters = "\"{Errors}\"" }
                    }
                });
                var target = new NotificationTargetScript(log, new ScriptClient(log, settings), settings, MockContainer.TestScope().Resolve<SecretServiceManager>());
                await target.SendFailure(new Renewal(), [], [$"oops\" & echo 1 > \"{injected}\" & \"", $"& echo 1 > {injected}"]);
                Assert.IsTrue(File.Exists(received));
                StringAssert.StartsWith(File.ReadAllText(received), "oops_ _ echo 1");
                Assert.IsFalse(File.Exists(injected));
            }
            finally
            {
                File.Delete(script);
                File.Delete(received);
                File.Delete(injected);
            }
        }

        /// <summary>
        /// End-to-end test for unquoted error messages in PowerShell
        /// </summary>
        [OSCondition(OperatingSystems.Windows)]
        [TestMethod]
        public async Task PowerShellNotification()
        {
            var id = Guid.NewGuid();
            var temp = Infrastructure.Directory.Temp().FullName;
            var script = Path.Combine(temp, $"{id}.ps1");
            var received = Path.Combine(temp, $"{id}.txt");
            var injected = Path.Combine(temp, $"{id}.injected");
            File.WriteAllText(script, $"\"$args\" | Out-File '{received}'");
            try
            {
                var log = new Mock.Services.LogService(false);
                var settings = new MockSettingsService(new Settings()
                {
                    Notification = new NotificationSettings()
                    {
                        Script = new ScriptNotificationSettings() { Path = script, Parameters = "{FriendlyName} {Errors}" }
                    }
                });
                var target = new NotificationTargetScript(log, new ScriptClient(log, settings), settings, MockContainer.TestScope().Resolve<SecretServiceManager>());

                // The second message is a valid command, even without special characters
                var command = $"New-Item {injected}";
                await target.SendFailure(new Renewal() { LastFriendlyName = $"x; {command}; y" }, [], ["oops", command]);
                Assert.IsTrue(File.Exists(received));
                Assert.IsFalse(File.Exists(injected));
            }
            finally
            {
                File.Delete(script);
                File.Delete(received);
                File.Delete(injected);
            }
        }
    }
}
