using Autofac;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Org.BouncyCastle.Asn1.X509;
using PKISharp.WACS.Clients;
using PKISharp.WACS.DomainObjects;
using PKISharp.WACS.Extensions;
using PKISharp.WACS.Plugins.NotificationPlugins;
using PKISharp.WACS.Services;
using PKISharp.WACS.UnitTests.Mock;
using PKISharp.WACS.UnitTests.Mock.Services;
using PKISharp.WACS.UnitTests.Tests.AcmeClientTests;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using InputService = PKISharp.WACS.Services.InputService;
using LogService = PKISharp.WACS.Services.LogService;

namespace PKISharp.WACS.UnitTests.Tests.NotificationTests
{
    /// <summary>
    /// Text provided by the server should not have any special meaning
    /// </summary>
    [TestClass]
    public class UntrustedTextTests
    {
        private const string Evil = "real\u001b]0;owned\u0007\u202e\r\n [EROR] forged";

        /// <summary>
        /// Capture everything that is printed to the screen
        /// </summary>
        private static string Print(Action<LogService> action, out string[] lines)
        {
            var original = Console.Out;
            using var writer = new StringWriter();
            Console.SetOut(writer);
            try
            {
                var log = new LogService(true, false);
                action(log);
                lines = [.. log.Lines.Select(x => x.Message)];
            }
            finally
            {
                Console.SetOut(original);
            }
            return writer.ToString();
        }

        private static void AssertClean(string output)
        {
            Assert.Contains("real", output);
            Assert.Contains("forged", output);
            Assert.DoesNotContain("\u001b", output);
            Assert.DoesNotContain("\u0007", output);
            Assert.DoesNotContain("\u202e", output);
            Assert.DoesNotContain("\n [EROR] forged", output);
        }

        [TestMethod]
        public void LogValue() => AssertClean(Print(x => x.Error("Test {message}", Evil), out _));

        [TestMethod]
        public void LogObject() => AssertClean(Print(x => x.Error("Test {@message}", new { Evil }), out _));

        [TestMethod]
        public void LogList() => AssertClean(Print(x => x.Error("Test {message}", [new[] { Evil }]), out _));

        [TestMethod]
        public void LogException() => AssertClean(Print(x => x.Error(new Exception("Outer", new AggregateException(new Exception(Evil))), "Test"), out _));

        [TestMethod]
        public void LogNotification()
        {
            Print(x => x.Error("Test {message}", Evil), out var lines);
            AssertClean(string.Join("\n", lines));
        }

        /// <summary>
        /// Regular messages are not affected
        /// </summary>
        [TestMethod]
        public void LogHarmless()
        {
            var output = Print(x => {
                x.Information("First\nSecond {name} {number}", "m\u00fcnchen\t\u4f8b\u5b50", 5);
                x.Information("{value}", "one\ntwo\n");
            }, out _);
            Assert.Contains("First\nSecond m\u00fcnchen\t\u4f8b\u5b50 5", output);
            Assert.Contains($"one{Environment.NewLine}  | two{Environment.NewLine}", output);
        }

        [TestMethod]
        public void ConsoleColors()
        {
            Assert.AreEqual($"{InputService.Green}a{InputService.Reset}?[8mb", LogSanitizer.Text($"{InputService.Green}a{InputService.Reset}\u001b[8mb", InputService.Green, InputService.Reset));
            Assert.AreEqual("a?b\r\nc", LogSanitizer.Text("a\rb\r\nc"));
        }

        [TestMethod]
        public async Task EmailHosts()
        {
            var file = new FileInfo(Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.pfx"));
            try
            {
                await VerifyCertificateTests.CreateCertificate("example.com",
                    new GeneralName(GeneralName.DnsName, "example.com"),
                    new GeneralName(GeneralName.UniformResourceIdentifier, "x:<a href=//evil.example>click</a>")).PfxSave(file.FullName);

                var scope = MockContainer.TestScope();
                var target = new NotificationTargetEmail(
                    scope.Resolve<ILogService>(),
                    scope.Resolve<IPluginService>(),
                    scope.Resolve<EmailClient>(),
                    scope.Resolve<DueDateStaticService>(),
                    new Cache(file),
                    new MockSettingsService());
                var renewal = new Renewal();
                renewal.History.Add(new RenewResult() { Date = DateTime.Now, OrderResults = [new OrderResult("main") { Success = true }] });
                Assert.AreEqual("example.com, x:&lt;a href=//evil.example&gt;click&lt;/a&gt;", target.NotificationHosts(renewal));
            }
            finally
            {
                file.Delete();
            }
        }

        private sealed class Cache(FileInfo file) : Mock.Services.CacheService, ICacheService
        {
            public new CertificateInfoCache? PreviousInfo(Renewal renewal, string order) => new(file, "");
        }
    }
}
