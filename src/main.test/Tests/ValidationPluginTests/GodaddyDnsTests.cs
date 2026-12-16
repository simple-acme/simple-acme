using Autofac;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using PKISharp.WACS.Clients.DNS;
using PKISharp.WACS.Configuration.Settings;
using PKISharp.WACS.Configuration.Settings.Types;
using PKISharp.WACS.Plugins.ValidationPlugins;
using PKISharp.WACS.Services;
using PKISharp.WACS.Services.Encryption;
using PKISharp.WACS.Services.Serialization;
using PKISharp.WACS.UnitTests.Mock.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PKISharp.WACS.UnitTests.Tests.ValidationPluginTests
{
    [TestClass]
    public class GodaddyDnsTests
    {
        [TestMethod]
        public async Task CreateAndDeletePreservesExistingTxtRecordsAtSameName()
        {
            using var context = await GodaddyTestContext.CreateAsync(
                new FakeRecord("TXT", "@", "v=spf1 include:secureserver.net ~all", 3600));

            var record = context.MakeRecord("example.com", "challenge-token-1");

            var created = await context.Validation.CreateRecord(record);
            Assert.IsTrue(created);

            // Existing SPF record must not be overwritten by CreateRecord
            var txtRecords = context.Handler.GetRecords("TXT", "@");
            Assert.AreEqual(2, txtRecords.Count, "CreateRecord must append the challenge record without replacing existing TXT records.");
            Assert.IsTrue(txtRecords.Any(r => r.Data == "v=spf1 include:secureserver.net ~all"), "Existing SPF TXT record must be preserved.");
            Assert.IsTrue(txtRecords.Any(r => r.Data == "challenge-token-1"), "Challenge TXT record must be created.");
            Assert.IsTrue(context.Handler.Requests.Any(r => r.Method == HttpMethod.Patch && r.Path == "/v1/domains/example.com/records"));
            Assert.IsFalse(context.Handler.Requests.Any(r => r.Method == HttpMethod.Put));

            // Cleanup must skip DELETE when other TXT records exist at the same name
            await context.Validation.DeleteRecord(record);

            txtRecords = context.Handler.GetRecords("TXT", "@");
            Assert.IsTrue(txtRecords.Any(r => r.Data == "v=spf1 include:secureserver.net ~all"), "Existing SPF TXT record must not be deleted during cleanup.");
            Assert.IsFalse(context.Handler.Requests.Any(r => r.Method == HttpMethod.Delete), "DELETE must be skipped when multiple TXT records exist.");
            Assert.IsFalse(context.Log.WarningMessages.IsEmpty, "A warning should be logged when deletion is skipped.");
        }

        [TestMethod]
        public async Task CreateAndDeleteRemovesChallengeRecordWhenOnlyTxtRecord()
        {
            using var context = await GodaddyTestContext.CreateAsync();

            var record = context.MakeRecord("_acme-challenge.example.com", "challenge-token-2");

            var created = await context.Validation.CreateRecord(record);
            Assert.IsTrue(created);

            var txtRecords = context.Handler.GetRecords("TXT", "_acme-challenge");
            Assert.AreEqual(1, txtRecords.Count);
            Assert.AreEqual("challenge-token-2", txtRecords[0].Data);

            await context.Validation.DeleteRecord(record);

            Assert.AreEqual(0, context.Handler.GetRecords("TXT", "_acme-challenge").Count);
            Assert.IsTrue(context.Handler.Requests.Any(r => r.Method == HttpMethod.Get && r.Path == "/v1/domains/example.com/records/TXT/_acme-challenge"));
            Assert.IsTrue(context.Handler.Requests.Any(r => r.Method == HttpMethod.Delete && r.Path == "/v1/domains/example.com/records/TXT/_acme-challenge"));
            Assert.IsTrue(context.Log.WarningMessages.IsEmpty);
        }

        [TestMethod]
        public async Task DeleteSkipsWhenOnlyUnrelatedTxtRecordExists()
        {
            using var context = await GodaddyTestContext.CreateAsync(
                new FakeRecord("TXT", "@", "v=spf1 include:secureserver.net ~all", 3600));

            var record = context.MakeRecord("example.com", "challenge-token-missing");

            await context.Validation.DeleteRecord(record);

            var txtRecords = context.Handler.GetRecords("TXT", "@");
            Assert.AreEqual(1, txtRecords.Count);
            Assert.AreEqual("v=spf1 include:secureserver.net ~all", txtRecords[0].Data);
            Assert.IsFalse(context.Handler.Requests.Any(r => r.Method == HttpMethod.Delete));
            Assert.IsFalse(context.Log.WarningMessages.IsEmpty);
        }

        [TestMethod]
        public async Task DeleteDoesNotSendDeleteWhenNoRecordsExist()
        {
            using var context = await GodaddyTestContext.CreateAsync();

            var record = context.MakeRecord("_acme-challenge.example.com", "challenge-token-3");

            await context.Validation.DeleteRecord(record);

            Assert.IsTrue(context.Handler.Requests.Any(r => r.Method == HttpMethod.Get && r.Path == "/v1/domains/example.com/records/TXT/_acme-challenge"));
            Assert.IsFalse(context.Handler.Requests.Any(r => r.Method == HttpMethod.Delete));
            Assert.IsTrue(context.Log.WarningMessages.IsEmpty);
        }

        [TestMethod]
        public async Task DeleteSkipsWhenGetRecordsFails()
        {
            using var context = await GodaddyTestContext.CreateAsync(
                new FakeRecord("TXT", "@", "v=spf1 include:secureserver.net ~all", 3600));
            context.Handler.FailGetWith = HttpStatusCode.InternalServerError;

            var record = context.MakeRecord("example.com", "challenge-token-4");

            await context.Validation.DeleteRecord(record);

            Assert.IsFalse(context.Handler.Requests.Any(r => r.Method == HttpMethod.Delete));
            Assert.AreEqual(1, context.Handler.GetRecords("TXT", "@").Count);
            Assert.IsFalse(context.Log.WarningMessages.IsEmpty);
        }

        private sealed class FakeRecord(string type, string name, string data, int ttl)
        {
            [JsonProperty("type")]
            public string Type { get; set; } = type;
            [JsonProperty("name")]
            public string Name { get; set; } = name;
            [JsonProperty("data")]
            public string Data { get; set; } = data;
            [JsonProperty("ttl")]
            public int Ttl { get; set; } = ttl;
        }

        private sealed class GodaddyTestContext : IDisposable
        {
            private readonly IContainer _container;
            public Mock.Services.LogService Log { get; }
            public FakeGodaddyHandler Handler { get; }
            public GodaddyDnsValidation Validation { get; }

            private GodaddyTestContext(IContainer container, Mock.Services.LogService log, FakeGodaddyHandler handler, GodaddyDnsValidation validation)
            {
                _container = container;
                Log = log;
                Handler = handler;
                Validation = validation;
            }

            public static async Task<GodaddyTestContext> CreateAsync(params FakeRecord[] initialRecords)
            {
                var log = new Mock.Services.LogService();
                var handler = new FakeGodaddyHandler(initialRecords);
                var proxy = new TestProxyService(handler);
                var settings = new MockSettingsService(new Settings
                {
                    Acme = new AcmeSettings { PublicSuffixListUri = null }
                });
                var domainParser = new DomainParseService(new Mock.Services.LogService(), new Mock.Services.ProxyService(), settings);
                await domainParser.Initialize();

                var psFactory = new ProtectedStringFactory(new MockProtector(), log);
                var options = new GodaddyOptions
                {
                    ApiKey = psFactory.Create("test-key"),
                    ApiSecret = psFactory.Create("test-secret")
                };

                var builder = new ContainerBuilder();
                var container = builder.Build();
                var input = new Mock.Services.InputService([]);
                var ssm = new SecretServiceManager(container, input, new PluginService(log, new MockAssemblyService(log)), log);
                var validation = new GodaddyDnsValidation(null!, log, settings, domainParser, options, ssm, proxy);

                return new GodaddyTestContext(container, log, handler, validation);
            }

            public DnsValidation<GodaddyDnsValidation>.DnsValidationRecord MakeRecord(string authorityDomain, string value) =>
                new(null!, new DnsLookupResult(authorityDomain, []), value);

            public void Dispose()
            {
                Validation.Dispose();
                Handler.Dispose();
                _container.Dispose();
            }
        }

        private sealed class FakeGodaddyHandler(IEnumerable<FakeRecord> initialRecords) : HttpMessageHandler
        {
            private readonly List<FakeRecord> _records = [.. initialRecords];
            public List<(HttpMethod Method, string Path, string? Body)> Requests { get; } = [];
            public HttpStatusCode? FailGetWith { get; set; }

            public List<FakeRecord> GetRecords(string type, string name) =>
                _records.Where(r => r.Type == type && r.Name == name).ToList();

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var path = request.RequestUri?.AbsolutePath ?? "";
                var body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : null;
                Requests.Add((request.Method, path, body));

                var segments = path.Trim('/').Split('/');
                // v1/domains/{domain}/records/{type}/{name}
                if (request.Method == HttpMethod.Get && segments.Length == 6 && segments[3] == "records")
                {
                    if (FailGetWith.HasValue)
                    {
                        return new HttpResponseMessage(FailGetWith.Value)
                        {
                            Content = new StringContent("""{"message":"Internal error"}""", Encoding.UTF8, "application/json")
                        };
                    }
                    var matches = GetRecords(segments[4], segments[5]);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonConvert.SerializeObject(matches), Encoding.UTF8, "application/json")
                    };
                }

                // PUT v1/domains/{domain}/records/{type}/{name} replaces all records of that type & name
                if (request.Method == HttpMethod.Put && segments.Length == 6 && segments[3] == "records")
                {
                    var type = segments[4];
                    var name = segments[5];
                    var incoming = JsonConvert.DeserializeObject<List<FakeRecord>>(body ?? "[]") ?? [];
                    _records.RemoveAll(r => r.Type == type && r.Name == name);
                    foreach (var rec in incoming)
                    {
                        _records.Add(new FakeRecord(type, name, rec.Data, rec.Ttl));
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
                }

                // PATCH v1/domains/{domain}/records appends records without replacing existing ones
                if (request.Method == HttpMethod.Patch && segments.Length == 4 && segments[3] == "records")
                {
                    var incoming = JsonConvert.DeserializeObject<List<FakeRecord>>(body ?? "[]") ?? [];
                    foreach (var rec in incoming)
                    {
                        _records.Add(new FakeRecord(rec.Type, rec.Name, rec.Data, rec.Ttl));
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
                }

                // DELETE v1/domains/{domain}/records/{type}/{name} removes ALL records of that type & name
                if (request.Method == HttpMethod.Delete && segments.Length == 6 && segments[3] == "records")
                {
                    var type = segments[4];
                    var name = segments[5];
                    _records.RemoveAll(r => r.Type == type && r.Name == name);
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
        }

        private sealed class TestProxyService(HttpMessageHandler handler) : IProxyService
        {
            public SslProtocols SslProtocols { get; set; }
            public WindowsProxyUsePolicy ProxyType => throw new NotImplementedException();
            public Task<HttpClient> GetHttpClient(bool checkSsl = true) => Task.FromResult(new HttpClient(handler, false));
            public Task<HttpMessageHandler> GetHttpMessageHandler() => throw new NotImplementedException();
            public Task<IWebProxy?> GetWebProxy() => throw new NotImplementedException();
            public void Disable() => throw new NotImplementedException();
        }
    }
}
