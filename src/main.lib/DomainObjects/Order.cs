using ACMESharp.Protocol;
using PKISharp.WACS.Clients.Acme;
using PKISharp.WACS.DomainObjects.Identifiers;
using PKISharp.WACS.Plugins.Interfaces;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace PKISharp.WACS.DomainObjects
{
    [DebuggerDisplay("CacheKeyPart: {CacheKeyPart}")]
    public class Order(
        Renewal renewal,
        Target target,
        string? cacheKeyPart = null,
        string? friendlyNamePart = null) : IFriendlyNameInfo
    {
        public string? CacheKeyPart { get; } = cacheKeyPart;
        public string? FriendlyNamePart { get; } = friendlyNamePart;
        public string? KeyPath { get; set; }

        /// <summary>
        /// Identifies this order in the cache of the OrderManager
        /// </summary>
        internal string? OrderManagerKey { get; set; }
        public Target Target { get; } = target;
        public Renewal Renewal { get; } = renewal;
        public AcmeOrderDetails? Details { get; set; } = null;

        public IReadOnlyCollection<Identifier> Identifiers => [.. Target.Parts.SelectMany(x => x.Identifiers).Distinct()];

        public bool? Valid => Details == null ?
            null :
            Details.Payload.Status == AcmeClient.OrderValid ||
            Details.Payload.Status == AcmeClient.OrderReady;

        public string FriendlyNameBase
        {
            get
            {
                var friendlyNameBase = Renewal.FriendlyName;
                if (string.IsNullOrEmpty(friendlyNameBase))
                {
                    friendlyNameBase = Target.FriendlyName;
                }
                if (string.IsNullOrEmpty(friendlyNameBase))
                {
                    friendlyNameBase = Target.DisplayName.Value;
                }
                return friendlyNameBase;
            }
        }

        public string GetIntermediate(string? baseName = null) 
        { 
            baseName ??= FriendlyNameBase;
            if (!string.IsNullOrEmpty(FriendlyNamePart))
            {
                return $"{baseName} [{FriendlyNamePart}]";
            }
            return baseName;
        }

    }
}
