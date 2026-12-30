using PKISharp.WACS.DomainObjects.Identifiers;
using System;
using System.Collections.Generic;

namespace PKISharp.WACS.Clients.DNS
{
    public class DnsLookupResult(HostName domain, IEnumerable<LookupClientWrapper> nameServers, DnsLookupResult? cnameFrom = null)
    {
        public IEnumerable<LookupClientWrapper> Nameservers { get; set; } = nameServers;
        public string Domain { get; set; } = domain.PunycodeDomain;
        public HostName HostName { get; set; } = domain;
        public DnsLookupResult? From { get; set; } = cnameFrom;
    }
}
