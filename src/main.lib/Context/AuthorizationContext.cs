using ACMESharp.Protocol.Resources;
using PKISharp.WACS.DomainObjects.Identifiers;

namespace PKISharp.WACS.Context
{
    public class AuthorizationContext(OrderContext order, AcmeAuthorization authorization, string uri)
    {
        public AcmeAuthorization Authorization { get; internal set; } = authorization;
        public OrderContext Order { get; } = order;
        public Identifier Identifier { get; } = Identifier.Parse(authorization);
        public string Uri { get; } = uri;
        public string Label => Identifier is DnsIdentifier dns ? dns.Host.Unicode : Identifier.Value;
    }
}
