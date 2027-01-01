using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace PKISharp.WACS.Services.Encryption
{
    /// <summary>
    /// Use the Windows DPAPI to encrypt/decrypt configuration data/passwords.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal class DpApiProtector : IProtector
    {
        public byte[] Protect(byte[] clearText) => ProtectedData.Protect(clearText, null, DataProtectionScope.LocalMachine);
        public byte[] Unprotect(byte[] encryptedText) => ProtectedData.Unprotect(encryptedText, null, DataProtectionScope.LocalMachine);
    }
}
