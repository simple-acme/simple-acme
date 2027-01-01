using PKISharp.WACS.Clients.DNS;
using PKISharp.WACS.Configuration;
using PKISharp.WACS.DomainObjects.Identifiers;
using PKISharp.WACS.Extensions;
using PKISharp.WACS.Services;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace PKISharp.WACS.Plugins.ValidationPlugins.Dns
{
    internal partial class AcmeDnsClient
    {
        private readonly IProxyService _proxy;
        private readonly LookupClientProvider _dnsClient;
        private readonly ILogService _log;
        private readonly string _dnsConfigPath;
        private readonly Uri _baseUri;
        private readonly NetworkCredentialOptions? _credential;
        private readonly SecretServiceManager _secretService;
        private readonly IInputService? _input;
        private readonly ISettings _settings;   

        public AcmeDnsClient(LookupClientProvider dnsClient, IProxyService proxy, ILogService log,
                             ISettings settings, IInputService? input, Uri baseUri,
                             NetworkCredentialOptions? credential, SecretServiceManager secretService)
        {
            _settings = settings;
            _baseUri = baseUri;
            _credential = credential;
            _secretService = secretService;
            _proxy = proxy;
            _dnsClient = dnsClient;
            _log = log;
            _input = input;
            var configDir = new DirectoryInfo(settings.Client.ConfigurationPath);
            var legacyPath = Path.Combine(configDir.FullName, "acme-dns", _baseUri.CleanUri());
            var legacyDirectory = new DirectoryInfo(legacyPath);
            if (!legacyDirectory.Exists)
            {
                // Go up one level so that multiple ACME servers
                // can share the same acme-dns registrations
                var parentPath = Path.Combine(configDir.Parent!.FullName, "acme-dns", _baseUri.CleanUri());
                var parentDirectory = new DirectoryInfo(parentPath);
                if (!parentDirectory.Exists)
                {
                    parentDirectory.Create();
                }
                _dnsConfigPath = parentPath;
            }
            else
            {
                _dnsConfigPath = legacyPath;
            }
            _log.Debug("Using {path} for acme-dns configuration", _dnsConfigPath);
        }

        /// <summary>
        /// Check for existing registration linked to the domain, or create a new one
        /// </summary>
        /// <param name="domain"></param>
        public async Task<bool> EnsureRegistration(HostName domain, bool interactive)
        {
            var oldReg = RegistrationForDomain(domain);
            if (oldReg == null)
            {
  
                if (interactive && _input != null)
                {
                    _log.Information($"Creating new acme-dns registration for domain {domain}");
                    var newReg = await Register();
                    if (newReg != null)
                    {
                        // Verify correctness
                        _input.CreateSpace();
                        _input.Show("Domain", domain.ToString());
                        _input.Show("Record", $"_acme-challenge.{domain.PunycodeDomain}");
                        _input.Show("Type", "CNAME");
                        _input.Show("Content", newReg.Fulldomain + ".");
                        _input.Show("Note", "Some DNS control panels add the final dot automatically. Only one is required.");
                        if (!await _input.Wait("Please press <Enter> after you've created and verified the record"))
                        {
                            _log.Warning("User aborted");
                            return false;
                        }
                        if (await VerifyRegistration(domain, HostName.Parse(newReg.Fulldomain), interactive))
                        {
                            await FileInfoExtensions.SafeWrite(FileForDomain(domain), JsonSerializer.Serialize(newReg, AcmeJson.Default.RegisterResponse));
                            return true;
                        }
                    }
                }
                else
                {
                    _log.Error("No previous acme-dns registration found for domain {domain}", domain);
                }
            }
            else
            {
                _log.Information($"Existing acme-dns registration for domain {domain} found");
                _log.Information($"Record: _acme-challenge.{domain.PunycodeDomain}");
                _log.Information("CNAME: " + oldReg.Fulldomain);
                return await VerifyRegistration(domain, HostName.Parse(oldReg.Fulldomain), interactive);
            }
            return false;
        }

        private async Task<bool> VerifyRegistration(HostName domain, HostName fullDomain, bool interactive)
        {
            do
            {
                if (await VerifyCname(domain, fullDomain))
                {
                    return true;
                }
                else if (interactive && _input != null)
                {
                    if (!await _input.PromptYesNo("Press 'Y' or <Enter> to retry, or 'N' to skip this step.", true))
                    {
                        _log.Warning("Verification of acme-dns configuration skipped.");
                        return true;
                    }
                } 
                else
                {
                    return false;
                }
            }
            while (true);
        }
        /// <summary>
        /// Verify configuration
        /// </summary>
        /// <param name="domain"></param>
        /// <param name="expected"></param>
        /// <returns></returns>
        private async Task<bool> VerifyCname(HostName domain, HostName expected)
        {
            try
            {
                var authority = await _dnsClient.GetAuthority(domain, false);
                var result = authority.Nameservers.ToList();
                _log.Debug("Configuration will now be checked at name servers: {address}",
                    string.Join(", ", result.Select(x => x.IpAddress)));

                // Parallel queries
                var answers = await Task.WhenAll(result.Select(client => client.GetCname(HostName.Parse($"_acme-challenge.{domain.PunycodeDomain}"))));

                // Loop through results
                for (var i = 0; i < result.Count; i++)
                {
                    var currentClient = result[i];
                    var currentResult = answers[i];
                    if (expected == currentResult)
                    {
                        _log.Verbose("Verification of CNAME record successful at server {server}", currentClient.IpAddress);
                    }
                    else
                    {
                        _log.Warning("Verification failed, {domain} found value {found} but expected {expected} at server {server}", 
                            $"_acme-challenge.{domain.PunycodeDomain}",
                            currentResult?.ToString() ?? "(null)", 
                            expected, 
                            currentClient.IpAddress);
                        return false;
                    }
                }
                _log.Information("Verification of acme-dns configuration successful.");
                return true;
            } 
            catch (Exception ex)
            {
                _log.Error(ex, "Unable to verify acme-dns configuration.");
                return false;
            }
        }

        private string FileForDomain(HostName domain)
        {
            var path = Path.Combine(_dnsConfigPath, $"{domain.PunycodeDomain.CleanPath()}.json");
            if (File.Exists(path))
            {
                return path;
            }
            var legacyPath = Path.Combine(_dnsConfigPath, $"{domain.UnicodeDomain.CleanPath()}.json");
            return File.Exists(legacyPath) ? legacyPath : path;
        }

        private RegisterResponse? RegistrationForDomain(HostName domain)
        {
            var file = FileForDomain(domain);
            if (!File.Exists(file))
            {
                return null;
            }
            try
            {
                var text = File.ReadAllText(file);
                return JsonSerializer.Deserialize(text, AcmeJson.Default.RegisterResponse);
            }
            catch
            {
                _log.Error($"Unable to read acme-dns registration from {file}");
                return null;
            }
        }

        private async Task<RegisterResponse?> Register()
        {
            using var client = await Client();
            try
            {
                var response = await client.PostAsync($"register", new StringContent(""));
                return JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(), AcmeJson.Default.RegisterResponse);
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Error creating acme-dns registration");
                return null;
            }
        }

        public async Task<bool> Update(HostName domain, string token)
        {
            var reg = RegistrationForDomain(domain);
            if (reg == null)
            {
                _log.Error("No registration found for domain {domain}", domain);
                return false;
            }
            if (reg.Fulldomain == null)
            {
                _log.Error("Registration for domain {domain} appears invalid", domain);
                return false;
            }
            if (_settings.Validation.Dns.PreValidation.Enabled)
            {
                if (!await VerifyCname(domain, HostName.Parse(reg.Fulldomain)))
                {
                    _log.Warning("Registration for domain {domain} appears invalid", domain);
                }
            }
            using var client = await Client();
            client.DefaultRequestHeaders.Add("X-Api-User", reg.UserName);
            client.DefaultRequestHeaders.Add("X-Api-Key", reg.Password);
            var request = new UpdateRequest()
            {
                Subdomain = reg.Subdomain,
                Token = token
            };
            try
            {
                _log.Debug("Sending update request to acme-dns server at {baseUri} for domain {domain}", _baseUri, domain);
                await client.PostAsync(
                    $"update", 
                    new StringContent(
                        JsonSerializer.Serialize(request, AcmeJson.Default.UpdateRequest), 
                        Encoding.UTF8, 
                        "application/json"));
                return true;
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Error sending update request to acme-dns server at {baseUri} for domain {domain}", _baseUri, domain);
                return false;
            }
        }

        /// <summary>
        /// Construct common WebClient
        /// </summary>
        /// <returns></returns>
        private async Task<HttpClient> Client()
        {
            var httpClient = await _proxy.GetHttpClient();
            var uri = _baseUri;
            httpClient.BaseAddress = uri;
            string? userInfo = null;
            if (_credential != null)
            {
                if (string.IsNullOrWhiteSpace(_credential.UserName) || _credential.UserName.Contains(':'))
                {
                    throw new ArgumentException("Basic Authentication requires a username without ':'.");
                }
                var credential = await _credential.GetCredential(_secretService);
                userInfo = $"{credential.UserName}:{credential.Password}";
            }
            else if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                userInfo = Uri.UnescapeDataString(uri.UserInfo);
            }
            if (userInfo != null)
            {
                var authInfo = Convert.ToBase64String(Encoding.UTF8.GetBytes(userInfo));
                var authHeader = new AuthenticationHeaderValue("Basic", authInfo);
                httpClient.DefaultRequestHeaders.Authorization = authHeader;
            }
            return httpClient;
        }

    }
}