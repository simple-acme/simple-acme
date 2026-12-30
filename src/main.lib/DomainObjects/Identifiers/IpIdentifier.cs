using System;
using System.Linq;
using System.Net;

namespace PKISharp.WACS.DomainObjects.Identifiers
{
    public class IpIdentifier : Identifier
    {
        public IPAddress IP { get; init; }

        public IpIdentifier(IPAddress value) : base(value.ToString(), IdentifierType.IpAddress) => IP = value;

        public IpIdentifier(string value) : base(value, IdentifierType.IpAddress)
        {
            if (IPAddress.TryParse(value, out var parsed))
            {
                Value = parsed.ToString();
                IP = parsed;
                return;
            }
            if (value.StartsWith('#'))
            {
                var hex = value.TrimStart('#');
                try
                {
                    var bytes = Enumerable.Range(0, hex.Length / 2).Select(x => Convert.ToByte(hex.Substring(x * 2, 2), 16)).ToArray();
                    var ip = new IPAddress(bytes);
                    Value = ip.ToString();
                    IP = ip;
                    return;
                }
                catch {}
            }
            throw new ArgumentException("Value is not recognized as a valid IP address");
        }
    }

}
