using DnsClient;
using DnsClient.Protocol;
using PKISharp.WACS.DomainObjects.Identifiers;
using PKISharp.WACS.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace PKISharp.WACS.Clients.DNS
{
    public class LookupClientWrapper
    {
        private readonly ILogService _log;
        private readonly LookupClientWrapper _system;
        private readonly IPAddress? _ipAddress;
        private readonly LookupClient _lookupClient;

        private bool? _connected = null;
        public string IpAddress => _ipAddress?.ToString() ?? "[System]";

        /// <summary>
        /// Construct system DNS
        /// </summary>
        /// <param name="logService"></param>
        /// <param name="ipAddress"></param>
        /// <param name="system"></param>
        public LookupClientWrapper(ILogService logService, IEnumerable<IPAddress>? ipAddress)
        {
            _ipAddress = ipAddress?.FirstOrDefault();
            var clientOptions = ipAddress != null && ipAddress.Any() ?
                new LookupClientOptions(ipAddress.ToArray()) :
                new LookupClientOptions();
            clientOptions.UseCache = false;
            _lookupClient = new LookupClient(clientOptions);
            _log = logService;
            _system = this;
        }

        /// <summary>
        /// Regular wrapper for specific name server
        /// </summary>
        /// <param name="logService"></param>
        /// <param name="ipAddress"></param>
        /// <param name="system"></param>
        public LookupClientWrapper(ILogService logService, IPAddress ipAddress, LookupClientWrapper system)
        {
            _ipAddress = ipAddress;
            var clientOptions = new LookupClientOptions(new[] { _ipAddress })
            {
                UseCache = false
            };
            _lookupClient = new LookupClient(clientOptions);
            _log = logService;
            _system = system;
        }

        public async Task<IEnumerable<IPAddress>> GetNameServers(HostName host)
        {
            var nsResponse = await Query(host, QueryType.NS);
            var nsRecords = nsResponse.Answers.NsRecords();
            var cnameRecords = nsResponse.Answers.CnameRecords();
            if (!nsRecords.Any() && !cnameRecords.Any())
            {
                nsRecords = nsResponse.Authorities.OfType<NsRecord>();
            }
            if (nsRecords.Any())
            {
                var nsHosts = nsRecords.Select(n => n.NSDName.Value);
                _log.Verbose("Found nsRecords: {nsRecord}", nsHosts);
                return GetIpAddresses(nsHosts);
            }
            return [];
        }

        private List<IPAddress> GetIpAddresses(IEnumerable<string> hosts)
        {
            var ret = new List<IPAddress>();    
            foreach (var nsRecord in hosts)
            {
                _log.Verbose("Querying IP for name server {nsRecord}", nsRecord);
                var aResponse = _system._lookupClient.Query(nsRecord, QueryType.A);
                var nameServerIp = aResponse.Answers.ARecords().FirstOrDefault()?.Address;
                if (nameServerIp != null)
                {
                    ret.Add(nameServerIp);
                    _log.Verbose("Name server IP {NameServerIpAddress} identified", nameServerIp);
                }
            }
            return ret;
        }

        /// <summary>
        /// Verify that we can connect to the main server
        /// </summary>
        /// <returns></returns>
        public async Task<bool> Connect()
        {
            if (_connected == null)
            {
                try
                {
                    await GetTxtRecords(HostName.Parse("www.example.com"));
                    _connected = true;
                }
                catch (Exception ex)
                {
                    _log.Warning(ex, "Error connection to {ip}", IpAddress);
                    _connected = false;
                }
            }
            return _connected == true;
        }

        public async Task<IEnumerable<string>> GetTxtRecords(HostName host)
        {
            var txtResult = await Query(host, QueryType.TXT);
            return [.. txtResult.Answers.TxtRecords().
                Where(txtRecord => txtRecord != null).
                SelectMany(txtRecord => txtRecord.EscapedText).
                Where(txtRecord => txtRecord != null).
                OfType<string>()];
        }

        public async Task<IEnumerable<IPAddress>> GetIps(HostName host)
        {
            var ret = new List<IPAddress>();
            var ipv4 = await Query(host, QueryType.A);
            ret.AddRange(ipv4.Answers.ARecords().
                Where(aRecord => aRecord != null).
                Select(aRecord => aRecord.Address).
                Where(ip => ip != null).
                OfType<IPAddress>());
            var ipv6 = await Query(host, QueryType.AAAA);
            ret.AddRange(ipv6.Answers.AaaaRecords().
                Where(aRecord => aRecord != null).
                Select(aRecord => aRecord.Address).
                Where(ip => ip != null).
                OfType<IPAddress>());
            return ret;
        }

        public async Task<HostName?> GetCname(HostName host)
        {
            var cnames = await Query(host, QueryType.CNAME);
            var cnameRecords = cnames.Answers.CnameRecords();
            if (!cnameRecords.Any())
            {
                _log.Verbose("CNAME lookup: no results");
                return null;
            }
            var canonicalName = cnameRecords.First().CanonicalName.Value;
            var ret = HostName.Parse(canonicalName);
            if (!ret.IsValid && !ret.IsWildcard)
            {
                _log.Verbose("CNAME lookup: invalid CNAME: {ret}", ret);
                return null;
            }
            _log.Verbose("CNAME lookup: {host} points to {ret}", host, ret);
            return ret;
        }

        private async Task<IDnsQueryResponse> Query(HostName host, QueryType type)
        {
            _log.Verbose("Query {type} records for {host} @ {server}", type, host, IpAddress);
            var result = await _lookupClient.QueryAsync(host.PunycodeDomain, type);
            if (result.HasError)
            {
                _log.Verbose("Query error: {message}", result.ErrorMessage);
            }
            return result;
        }
    }
}