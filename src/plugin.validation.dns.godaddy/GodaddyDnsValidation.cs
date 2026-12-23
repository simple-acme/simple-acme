using PKISharp.WACS.Clients.DNS;
using PKISharp.WACS.Plugins.Base.Capabilities;
using PKISharp.WACS.Plugins.Interfaces;
using PKISharp.WACS.Plugins.ValidationPlugins.Dns;
using PKISharp.WACS.Plugins.ValidationPlugins.Godaddy;
using PKISharp.WACS.Services;
using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Threading.Tasks;

namespace PKISharp.WACS.Plugins.ValidationPlugins
{
    [IPlugin.Plugin1<
        GodaddyOptions, GodaddyOptionsFactory, 
        DnsValidationCapability, GodaddyJson, GodaddyArguments>
        ("966c4c3d-1572-44c7-9134-5e2bc8fa021d", 
        "GoDaddy", "Create verification records in GoDaddy DNS",
        External = true)]
    internal class GodaddyDnsValidation(
        LookupClientProvider dnsClient,
        ILogService logService,
        ISettings settings,
        DomainParseService domainParser,
        GodaddyOptions options,
        SecretServiceManager ssm,
        IProxyService proxyService) : DnsValidation<GodaddyDnsValidation, DnsManagementClient>(dnsClient, logService, settings, proxyService)
    {
        // Different challenges can share a name. Keep the ID with the exact challenge we created.
        private readonly ConcurrentDictionary<DnsValidationRecord, string> _recordIds = new();

        protected override async Task<DnsManagementClient> CreateClient(HttpClient httpClient)
        {
            if (options.Pat != null)
            {
                return new(await ssm.EvaluateSecret(options.Pat) ?? "", httpClient);
            }
            return new(
                await ssm.EvaluateSecret(options.ApiKey) ?? "",
                await ssm.EvaluateSecret(options.ApiSecret) ?? "",
                httpClient);
        }

        public override async Task<bool> CreateRecord(DnsValidationRecord record)
        {
            try
            {
                var domain = domainParser.GetRegisterableDomain(record.Authority.Domain);
                var recordName = RelativeRecordName(domain, record.Authority.Domain);
                var client = await GetClient();
                if (options.Pat != null)
                {
                    _recordIds[record] = await client.CreateTxtRecord(domain, recordName, record.Value);
                }
                else
                {
                    await client.CreateRecord(domain, recordName, RecordType.TXT, record.Value);
                }
                return true;
            }
            catch (Exception ex)
            {
                _log.Warning(ex, $"Unable to create record at Godaddy");
                return false;
            }
        }

        public override async Task DeleteRecord(DnsValidationRecord record)
        {
            if (options.Pat != null)
            {
                if (_recordIds.TryGetValue(record, out var id))
                {
                    var zone = domainParser.GetRegisterableDomain(record.Authority.Domain);
                    var client = await GetClient();
                    await client.DeleteRecordById(zone, id);
                    _recordIds.TryRemove(record, out _);
                }
                return;
            }

            try
            {
                var domain = domainParser.GetRegisterableDomain(record.Authority.Domain);
                var recordName = RelativeRecordName(domain, record.Authority.Domain);
                var client = await GetClient();
                if (!await client.DeleteRecord(domain, recordName, RecordType.TXT, record.Value))
                {
                    _log.Warning(
                        "Skipping deletion of {type} record {recordName} in {domain} because other records exist at this name. Please remove {value} manually.",
                        RecordType.TXT,
                        recordName,
                        domain,
                        record.Value);
                }
            }
            catch (Exception ex)
            {
                _log.Warning(ex, $"Unable to delete record from Godaddy");
            }
        }
    }
}
