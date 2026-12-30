using PKISharp.WACS.DomainObjects.Identifiers;

namespace PKISharp.WACS.Plugins.ValidationPlugins
{
    /// <summary>
    /// Represents a DNS zone found at the provider
    /// </summary>
    class ReferenceZone
    {
        /// <summary>
        /// Name of the zone, e.g. "example.com."
        /// </summary>
        public HostName Name { get; set; } = HostName.Empty;
    }
}
