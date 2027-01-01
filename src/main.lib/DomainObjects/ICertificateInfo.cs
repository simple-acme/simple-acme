using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.X509;
using PKISharp.WACS.DomainObjects.Identifiers;
using PKISharp.WACS.Services;
using System;
using System.Collections.Generic;

namespace PKISharp.WACS.DomainObjects
{
    public interface ICertificateInfo
    {
        /// <summary>
        /// Entire collection, equivalent to the full PFX archive
        /// </summary>
        PfxWrapper Collection { get; }

        /// <summary>
        /// The leaf certificate
        /// </summary>
        X509Certificate Leaf { get; }

        /// <summary>
        /// The intermediate certificate chain, in the correct 
        /// order excluding the leaf certificate and the root 
        /// certificate.
        /// </summary>
        IEnumerable<X509Certificate> Intermediates { get; }

        /// <summary>
        /// The root certificate
        /// </summary>
        X509Certificate? Root { get; }

        /// <summary>
        /// Private key in Bouncy Castle format
        /// </summary>
        AsymmetricKeyParameter? PrivateKey { get; }

        /// <summary>
        /// The common name / subject name, null when
        /// it's missing or not a valid identifier
        /// </summary>
        Identifier? CommonName { get; }

        /// <summary>
        /// The Subject Alternative Names (up to 100 for Let's Encrypt)
        /// that are also validate identifiers to be used with this
        /// certificate.
        /// </summary>
        IEnumerable<Identifier> SanNames { get; }

        /// <summary>
        /// FriendlyName
        /// </summary>
        string FriendlyName { get; }

        /// <summary>
        /// Leaf certificate hash
        /// </summary>
        byte[] GetHash();

        /// <summary>
        /// Leaf certificate thumbprint
        /// </summary>
        string Thumbprint { get; }

        /// <summary>
        /// Make sure that all identifiers in the certificate (including the
        /// common name) are well-formed, because they may be used in file
        /// names, script parameters, etc.
        /// </summary>
        /// <exception cref="InvalidOperationException"></exception>
        void Verify();
    }
}