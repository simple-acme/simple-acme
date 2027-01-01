using PKISharp.WACS.DomainObjects.Identifiers;
using System.Collections.Generic;

namespace PKISharp.WACS.Plugins.Interfaces
{
    public interface IFriendlyNameInfo
    {
        /// <summary>
        /// Get the intermediate friendly name, which is a combination 
        /// of the fixed base (which may be overruled by the caller) 
        /// and the optional OrderPart. 
        /// </summary>
        /// <param name="baseName"></param>
        /// <returns></returns>
        public string GetIntermediate(string? baseName = null);

        /// <summary>
        /// Identifiers that were requested by the user. The certificate is created
        /// by the server and might contain other ones, so those should not be used
        /// to decide which files are written.
        /// </summary>
        public IReadOnlyCollection<Identifier> Identifiers { get; }
    }
}
