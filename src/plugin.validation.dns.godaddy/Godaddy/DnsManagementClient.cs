using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

namespace PKISharp.WACS.Plugins.ValidationPlugins.Godaddy
{
    public class DnsRecord
    {
        [JsonProperty("type")]
        public string? Type { get; set; }

        [JsonProperty("name")]
        public string? Name { get; set; }

        [JsonProperty("data")]
        public string? Data { get; set; }

        [JsonProperty("ttl")]
        public int Ttl { get; set; }
    }

    public class DnsManagementClient
    {
        private readonly HttpClient _client;

        private DnsManagementClient(HttpClient client)
        {
            client.BaseAddress = new Uri("https://api.godaddy.com/");
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            _client = client;
        }

        public DnsManagementClient(string apiKey, string apiSecret, HttpClient client) : this(client)
        {
            if (!string.IsNullOrWhiteSpace(apiSecret))
            {
                client.DefaultRequestHeaders.Add("Authorization", $"sso-key {apiKey}:{apiSecret}");
            }
            else
            {
                client.DefaultRequestHeaders.Add("Authorization", $"sso-key {apiKey}");
            }
        }

        internal DnsManagementClient(string pat, HttpClient client) : this(client)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pat);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pat);
        }

        private static string RecordsUrl(string domain) => $"v3/domains/zones/{domain}/dns-records";

        internal async Task<string> CreateTxtRecord(string domain, string name, string value)
        {
            var record = new DnsRecord { Type = "TXT", Name = name, Data = value, Ttl = 600 };
            using var content = new StringContent(JsonConvert.SerializeObject(record), Encoding.UTF8, "application/json");
            using var response = await _client.PostAsync(RecordsUrl(domain), content);
            response.EnsureSuccessStatusCode();
            var created = JObject.Parse(await response.Content.ReadAsStringAsync());
            var id = (string?)created["recordId"];
            if (string.IsNullOrWhiteSpace(id) || id is "." or "..")
            {
                throw new InvalidOperationException("GoDaddy returned no usable record ID. Check for a leftover TXT record before retrying.");
            }
            return id;
        }

        internal async Task DeleteRecordById(string domain, string id)
        {
            using var response = await _client.DeleteAsync($"{RecordsUrl(domain)}/{Uri.EscapeDataString(id)}");
            if (response.StatusCode != HttpStatusCode.NotFound)
            {
                response.EnsureSuccessStatusCode();
            }
        }

        public async Task<List<DnsRecord>> GetRecords(string domain, string identifier, RecordType type)
        {
            var typeTxt = type.ToString();
            var buildApiUrl = $"v1/domains/{domain}/records/{typeTxt}/{identifier}";
            var response = await _client.GetAsync(buildApiUrl);
            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                return [];
            }
            var content = await response.Content.ReadAsStringAsync();
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return JsonConvert.DeserializeObject<List<DnsRecord>>(content) ?? [];
            }
            else
            {
                throw new Exception(content);
            }
        }

        public async Task CreateRecord(string domain, string identifier, RecordType type, string value)
        {
            var patchData = new List<DnsRecord>()
            {
                new()
                {
                    Type = type.ToString(),
                    Name = identifier,
                    Data = value,
                    Ttl = 600
                }
            };
            var serializedObject = JsonConvert.SerializeObject(patchData);
            var httpContent = new StringContent(serializedObject, Encoding.UTF8, "application/json");
            var buildApiUrl = $"v1/domains/{domain}/records";
            var response = await _client.PatchAsync(buildApiUrl, httpContent);
            if (response.StatusCode == HttpStatusCode.OK || response.StatusCode == HttpStatusCode.NoContent)
            {
                _ = await response.Content.ReadAsStringAsync();
            }
            else
            {
                var content = await response.Content.ReadAsStringAsync();
                throw new Exception(content);
            }
        }

        public async Task<bool> DeleteRecord(string domain, string identifier, RecordType type, string? value = null)
        {
            var existing = await GetRecords(domain, identifier, type);
            if (existing.Count == 0)
            {
                return true;
            }
            if (existing.Count > 1 || (value != null && !string.Equals(existing[0].Data, value, StringComparison.Ordinal)))
            {
                return false;
            }

            var typeTxt = type.ToString();
            var buildApiUrl = $"v1/domains/{domain}/records/{typeTxt}/{identifier}";
            var response = await _client.DeleteAsync(buildApiUrl);
            if (response.StatusCode == HttpStatusCode.OK || response.StatusCode == HttpStatusCode.NoContent)
            {
                _ = await response.Content.ReadAsStringAsync();
                return true;
            }
            else
            {
                var content = await response.Content.ReadAsStringAsync();
                throw new Exception(content);
            }
        }
    }
}
