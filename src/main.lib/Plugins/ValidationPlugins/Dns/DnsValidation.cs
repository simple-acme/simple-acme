using ACMESharp.Authorizations;
using PKISharp.WACS.Clients.DNS;
using PKISharp.WACS.Context;
using PKISharp.WACS.DomainObjects.Identifiers;
using PKISharp.WACS.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace PKISharp.WACS.Plugins.ValidationPlugins
{
    /// <summary>
    /// Base implementation for DNS-01 validation plugins
    /// </summary>reee
    public abstract class DnsValidation<TPlugin>(
        LookupClientProvider dnsClient,
        ILogService log,
        ISettings settings) : Validation<Dns01ChallengeValidationDetails>
    {
        protected readonly LookupClientProvider _dnsClient = dnsClient;
        protected readonly ILogService _log = log;
        protected readonly ISettings _settings = settings;
        private readonly ConcurrentBag<DnsValidationRecord> _recordsCreated = [];

        /// <summary>
        /// Prepare to add a new DNS record
        /// </summary>
        /// <param name="context"></param>
        /// <param name="challenge"></param>
        /// <returns></returns>
        public override async Task<bool> PrepareChallenge(ValidationContext context, Dns01ChallengeValidationDetails challenge)
        {
            // Check for substitute domains
            var host = HostName.Parse(challenge.DnsRecordName);
            if (!host.IsValid)
            {
                _log.Error("[{identifier}] The issued challenge {challenge} is not a valid DNS record name", context.Label, challenge.DnsRecordName);
                throw new InvalidOperationException();
            }
            var authority = await _dnsClient.GetAuthority(host, followCnames: _settings.Validation.Dns.Substitution.Enabled);
            var success = false;
            while (!success)
            {
                _log.Debug("[{identifier}] Attempting to create DNS record under {authority}...", context.Label, authority.HostName);
                var record = new DnsValidationRecord(context, authority, challenge.DnsRecordValue);
                success = await CreateRecord(record);
                if (!success)
                {
                    _log.Debug("[{identifier}] Failed to create record under {authority}", context.Label, authority.HostName);
                    authority = authority.From ?? throw new Exception($"[{context.Label}] Unable to prepare for challenge answer");
                } 
                else
                {
                    _log.Information("[{identifier}] Record {value} successfully created", context.Label, record.Value);
                    _recordsCreated.Add(record);
                }
            }
            return true;
        }

        /// <summary>
        /// Default commit function, doesn't do anything because 
        /// default doesn't do parallel operation
        /// </summary>
        /// <returns></returns>
        public override sealed async Task Commit()
        {
            // Wait for changes to be saved
            await SaveChanges();

            // Verify that the record was created successfully and wait for possible
            // propagation/caching/TTL issues to resolve themselves naturally
            if (_settings.Validation.Dns.PreValidation.Enabled)
            {
                var validationTasks = _recordsCreated.Select(ValidateRecord);
                await Task.WhenAll(validationTasks);
            }
            if (_settings.Validation.Dns.PropagationDelay > 0)
            {
                _log.Information("Waiting {n} seconds for global DNS propagation...", _settings.Validation.Dns.PropagationDelay);
                await Task.Delay(_settings.Validation.Dns.PropagationDelay * 1000);
            }
        }

        /// <summary>
        /// Typically the changes will already be saved by 
        /// PrepareChallenge, but for those plugins that support
        /// parallel operation, this may be overridden to handle
        /// persistance
        /// </summary>
        /// <returns></returns>
        public virtual Task SaveChanges() => Task.CompletedTask;

        /// <summary>
        /// Check the TXT value from all known authoritative DNS servers
        /// </summary>
        /// <param name="record"></param>
        /// <returns></returns>
        protected async Task<bool> PreValidate(DnsValidationRecord record)
        {
            var success = 0;
            var testClients = new List<LookupClientWrapper>();
            try
            {
                _log.Debug("[{identifier}] Looking for TXT value {DnsRecordValue}...", record.Context.Label, record.Value);
                    
                if (_settings.Validation.Dns.TryAuthoritativeServers)
                {
                    testClients.AddRange(record.Authority.Nameservers);
                }
                if (!_settings.Validation.Dns.TryAuthoritativeServers ||_settings.Validation.Dns.PreValidation.CheckLocal)
                {
                    testClients.Add(_dnsClient.GetSystemClient());
                }
                // De-duplicate the list of clients, because the Nameservers property may
                // also contain the system client, if we were not allowed or able to connect
                // to the authoritative servers.
                testClients = [.. testClients.Distinct()];

                foreach (var client in testClients)
                {
                    _log.Debug("[{identifier}] [{ip}] Getting TXT records...", record.Context.Label, client.IpAddress);
                    var answers = await client.GetTxtRecords(record.Authority.HostName);
                    if (!answers.Any())
                    {
                        _log.Warning("[{identifier}] [{ip}] No TXT records found", record.Context.Label, client.IpAddress);
                        continue;
                    }
                    if (!answers.Contains(record.Value))
                    {
                        _log.Debug("[{identifier}] [{ip}] Found {answers}", record.Context.Label, client.IpAddress, answers);
                        _log.Warning("[{identifier}] [{ip}] Incorrect TXT record(s) found", record.Context.Label, client.IpAddress);
                        continue;
                    }
                    _log.Debug("[{identifier}] [{ip}] looks good", record.Context.Label, client.IpAddress);
                    success++;
                }
            }
            catch (Exception ex)
            {
                _log.Error(ex, "[{identifier}] Preliminary validation failed", record.Context.Label);
                return false;
            }
            if (success == testClients.Count)
            {
                _log.Information("[{identifier}] Preliminary validation succeeded", record.Context.Label);
                return true;
            }
            if (success >= 1)
            {
                _log.Information("[{identifier}] Preliminary validation failed on {n}/{m} nameservers", record.Context.Label, success, testClients.Distinct().Count());
            } 
            else
            {
                _log.Information("[{identifier}] Preliminary validation failed on all nameservers", record.Context.Label);
            }
            return false;
        }

        /// <summary>
        /// Delete record when we're done
        /// </summary>
        public override sealed async Task CleanUp()
        {
            foreach (var record in _recordsCreated)
            {
                try
                {
                    _log.Information("[{identifier}] Cleaning up DNS record {value}", record.Context.Label, record.Value);
                    await DeleteRecord(record);
                }
                catch (Exception ex)
                {
                    _log.Warning(ex, "[{identifier}] Error deleting record {value}", record.Context.Label, record.Value);
                }
            }
            await Finalize();
            _recordsCreated.Clear();
            _log.Debug("Finished DNS record cleanup");
        }

        /// <summary>
        /// Typically the changes will already be undone by 
        /// Finalize, but for those plugins that support
        /// parallel operation, this may be overridden 
        /// </summary>
        /// <returns></returns>
        public virtual Task Finalize() => Task.CompletedTask;

        /// <summary>
        /// Validate a record as being correctly created an sychronised, runs during/after the commit state
        /// </summary>
        /// <param name="record"></param>
        /// <returns></returns>
        private async Task ValidateRecord(DnsValidationRecord record)
        {
            var retry = 0;
            var maxRetries = _settings.Validation.Dns.PreValidation.RetryCount;
            var retrySeconds = _settings.Validation.Dns.PreValidation.RetryInterval;
            while (true)
            {
                if (await PreValidate(record))
                {
                    break;
                }
                else
                {
                    retry += 1;
                    if (retry > maxRetries)
                    {
                        _log.Information("[{identifier}] It looks like validation is going to fail, but we will try now anyway...", record.Context.Label);
                        break;
                    }
                    else
                    {
                        _log.Information("[{identifier}] Will retry in {s} seconds (retry {i}/{j})...", record.Context.Label, retrySeconds, retry, maxRetries);
                        await Task.Delay(retrySeconds * 1000);
                    }
                }
            }
        }

        /// <summary>
        /// Delete validation record
        /// </summary>
        /// <param name="recordName">Name of the record</param>
        public virtual Task DeleteRecord(DnsValidationRecord record) => Task.CompletedTask;

        /// <summary>
        /// Create validation record
        /// </summary>
        /// <param name="recordName">Name of the record</param>
        /// <param name="token">Contents of the record</param>
        public abstract Task<bool> CreateRecord(DnsValidationRecord record);

        /// <summary>
        /// Match DNS zone to use from a list of all zones
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="candidates"></param>
        /// <param name="recordName"></param>
        /// <returns></returns>
        public T? FindBestMatch<T>(Dictionary<string, T> candidates, string recordName) where T: class
        {
            var result = candidates.Keys.Select(key =>
            {
                var fit = 0;
                var name = key.TrimEnd('.');
                if (string.Equals(recordName, name, StringComparison.InvariantCultureIgnoreCase) || 
                    recordName.EndsWith("." + name, StringComparison.InvariantCultureIgnoreCase))
                {
                    // If there is a zone for a.b.c.com (4) and one for c.com (2)
                    // then the former is a better (more specific) match than the
                    // latter, so we should use that
                    fit = name.Split('.').Length;
                    _log.Verbose("Zone {name} scored {fit} points", key, fit);
                }
                else
                {
                    _log.Verbose("Zone {name} not matched", key);
                }
                return new { 
                    key, 
                    value = candidates[key],
                    fit
                };
            }).
            Where(x => x.fit > 0).
            OrderByDescending(x => x.fit).
            FirstOrDefault();

            if (result != null)
            {
                _log.Debug("Picked {name} as best match", result.key);
                return result.value;
            } 
            else
            {
                _log.Error("No match found");
                return null;
            }
        }

        /// <summary>
        /// Match DNS zone to use from a list of all zones
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="candidates"></param>
        /// <param name="recordName"></param>
        /// <returns></returns>
        public T? FindBestMatch<T>(Dictionary<HostName, T> candidates, HostName recordName) where T : class => 
            FindBestMatch(
                candidates.ToDictionary(x => x.Key.PunycodeDomain, x => x.Value),
                recordName.PunycodeDomain);

        /// <summary>
        /// Translate full host name to zone relative name
        /// 
        /// recordName: _acme-challenge.sub.domain.com
        /// zone: domain.com
        /// return: _acme-challenge.sub
        /// 
        /// recordName: domain.com
        /// zone: domain.com
        /// return: @
        /// </summary>
        /// <param name="zone"></param>
        /// <param name="recordName"></param>
        /// <returns></returns>
        public static string RelativeRecordName(string zone, string recordName)
        {
            var index = recordName.LastIndexOf(zone);
            if (index == -1) {
                throw new InvalidOperationException($"Cannot create {recordName} in zone {zone}");
            }
            var ret = recordName[..index].TrimEnd('.');
            return string.IsNullOrEmpty(ret) ? "@" : ret;
        }

        /// <summary>
        /// Overload for strongly typed HostNames
        /// </summary>
        /// <param name="zone"></param>
        /// <param name="recordName"></param>
        /// <returns></returns>
        public static string RelativeRecordName(HostName zone, HostName recordName) => 
            RelativeRecordName(zone.PunycodeDomain, recordName.PunycodeDomain);

        /// <summary>
        /// Keep track of which records are created, so that they can be deleted later
        /// </summary>
        public class DnsValidationRecord(ValidationContext context, DnsLookupResult authority, string value)
        {
            public ValidationContext Context { get; } = context;
            public DnsLookupResult Authority { get; } = authority;
            public string Value { get; } = value;
        }
    }

    public abstract class DnsValidation<TPlugin, TClient>(LookupClientProvider dnsClient, ILogService log, ISettings settings, IProxyService proxy) : 
        DnsValidation<TPlugin>(dnsClient, log, settings), IDisposable 
        where TClient: class
    {
        protected IProxyService _proxy = proxy;

        private HttpClient? _httpClient = default;
        protected async Task<HttpClient> GetHttpClient()
        {
            if (_httpClient == default)
            {
                _httpClient = await _proxy.GetHttpClient();
            }
            return _httpClient;
        }

        private TClient? _cachedClient = default;
        protected async Task<TClient> GetClient()
        {
            if (_cachedClient == default) {
                _log.Debug("Client of type {x} created", typeof(TClient).Name);
                var httpClient = await GetHttpClient();
                _cachedClient = await CreateClient(httpClient);
            }
            return _cachedClient;
        }
        protected internal abstract Task<TClient> CreateClient(HttpClient httpClient);

        public void Dispose()
        {
            if (_cachedClient is IDisposable disposable)
            {
                _log.Debug("Client of type {x} disposed", typeof(TClient).Name);
                disposable?.Dispose();
            }
            _httpClient?.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
