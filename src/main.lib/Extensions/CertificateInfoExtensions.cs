using Org.BouncyCastle.Security;
using PKISharp.WACS.DomainObjects;
using PKISharp.WACS.DomainObjects.Identifiers;
using PKISharp.WACS.Plugins.Interfaces;
using PKISharp.WACS.Services;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
namespace PKISharp.WACS.Extensions
{
    public static class CertificateInfoExtensions
    {
        /// <summary>
        /// Default name for files created from this certificate. Only names that we have
        /// asked for are eligible, because the server doesn't get to pick the file name.
        /// </summary>
        /// <param name="ci"></param>
        /// <param name="nameInfo"></param>
        /// <returns></returns>
        public static string GetFileName(this ICertificateInfo ci, IFriendlyNameInfo nameInfo)
        {
            var requested = nameInfo.Identifiers;
            var match = ci.CommonName != null && requested.Contains(ci.CommonName) ?
                ci.CommonName :
                ci.SanNames.OfType<DnsIdentifier>().FirstOrDefault(requested.Contains) ??
                ci.SanNames.FirstOrDefault(requested.Contains) ??
                requested.First();
            return match.Name;
        }

        /// <summary>
        /// Get PFX archive as MemoryStream
        /// </summary>
        /// <param name="ci"></param>
        /// <param name="password"></param>
        /// <returns></returns>
        public static MemoryStream PfxStream(this ICertificateInfo ci, string? password = null)
        {
            var stream = new MemoryStream();
            ci.Collection.Store.Save(stream, (password ?? "").ToCharArray(), new SecureRandom());
            stream.Seek(0, SeekOrigin.Begin);
            return stream;
        }

        /// <summary>
        /// Get PFX archive as byte array
        /// </summary>
        /// <param name="ci"></param>
        /// <param name="password"></param>
        /// <returns></returns>
        public static byte[] PfxBytes(this ICertificateInfo ci, string? password = null) => PfxStream(ci, password).ToArray();

        /// <summary>
        /// Save PFX archive to disk location
        /// </summary>
        /// <param name="ci"></param>
        /// <param name="path"></param>
        /// <param name="password"></param>
        /// <returns></returns>
        public static async Task<FileInfo> PfxSave(this ICertificateInfo ci, string path, string? password = null)
        {
            var fi = new FileInfo(path);
            using var stream = PfxStream(ci, password);
            await fi.PrivateSave(stream);
            fi.Refresh();
            return fi;
        }

        /// <summary>
        /// Get archive as .NET object
        /// </summary>
        /// <param name="ci"></param>
        /// <returns></returns>
        public static X509Certificate2Collection AsCollection(this ICertificateInfo ci, X509KeyStorageFlags flags, ILogService log, ISettings settings, string? password = null)
        {
            try
            {
                return X509CertificateLoader.LoadPkcs12Collection(ci.PfxBytes(password), password, flags,
                    new Pkcs12LoaderLimits()
                    {
                        PreserveKeyName = true,
                        PreserveCertificateAlias = true,
                        PreserveUnknownAttributes = true,
                        PreserveStorageProvider = false
                    });
            }
            catch (Pkcs12LoadLimitExceededException ex)
            {
                if (settings.Security.AllowDangerousCertificateReparse)
                {
                    log.Warning(ex, "Initial parse failed due to loader limits, dangerous reparse enabled...");
                    return X509CertificateLoader.LoadPkcs12Collection(ci.PfxBytes(password), password, flags,
                        new Pkcs12LoaderLimits(Pkcs12LoaderLimits.DangerousNoLimits)
                        {
                            PreserveKeyName = true,
                            PreserveCertificateAlias = true,
                            PreserveUnknownAttributes = true,
                            PreserveStorageProvider = false
                        });
                }
                throw;
            }
        }

        /// <summary>
        /// Get the root certificate from the Operating System
        /// </summary>
        /// <param name="ci"></param>
        /// <returns></returns>
        public static X509Certificate2? GetRoot(this ICertificateInfo ci)
        {
            // If the root is included in the certificate
            // as provided by the CA, we can just use that
            if (ci.Root != null)
            {
                return X509CertificateLoader.LoadCertificate(ci.Root.GetEncoded());
            }

            // ...otherwise let the operating system try
            // build the chain to the root
            var starting = ci.Intermediates.LastOrDefault() ?? ci.Leaf;
            using var chain = new X509Chain();
            var netCertificate = X509CertificateLoader.LoadCertificate(starting.GetEncoded());
            try
            {
                _ = chain.Build(netCertificate);
            }
            catch (CryptographicException)
            {
                // The operating system can refuse to process certificates of
                // a type that it doesn't know (e.g. Merkle Tree Certificates),
                // in which case there is no root to be found either
                return null;
            }
            if (chain.ChainElements.Count > 1 &&
                !chain.ChainStatus.Any(status => (status.Status & X509ChainStatusFlags.PartialChain) != 0))
            { 
                return chain.ChainElements.Last().Certificate;
            }
            return null;
        }
    }
}
