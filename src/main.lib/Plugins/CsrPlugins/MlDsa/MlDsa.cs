using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using PKISharp.WACS.Plugins.Base.Capabilities;
using PKISharp.WACS.Plugins.Base.Factories;
using PKISharp.WACS.Plugins.Interfaces;
using PKISharp.WACS.Services;
using PKISharp.WACS.Services.Serialization;
using System;

namespace PKISharp.WACS.Plugins.CsrPlugins
{
    /// <summary>
    /// Post-quantum signature keys, as specified by FIPS 204 and RFC 9881
    /// </summary>
    [IPlugin.Plugin1<
        MlDsaOptions, CsrPluginOptionsFactory<MlDsaOptions, MlDsaArguments>,
        DefaultCapability, WacsJsonPlugins, MlDsaArguments>
        ("baa375b4-f554-4cac-8030-6c667d9a4ba5",
        "MLDSA", "Generate an ML-DSA (post-quantum) public/private key pair")]
    internal class MlDsa(
        ILogService log,
        ISettings settings,
        ProtectedStringFactory psFactory,
        MlDsaOptions options) : CsrPlugin<MlDsaOptions>(log, settings, psFactory, options)
    {
        internal override AsymmetricCipherKeyPair GenerateNewKeyPair()
        {
            var parameters = GetParameters();
            _log.Verbose("Generating private key using parameter set {name}", parameters.Name);
            var generator = new MLDsaKeyPairGenerator();
            generator.Init(new MLDsaKeyGenerationParameters(new SecureRandom(), parameters));
            return generator.GenerateKeyPair();
        }

        /// <summary>
        /// There is no "traditional" format for ML-DSA that describes a key
        /// pair, only PKCS#8, which is read back as just the private key
        /// </summary>
        /// <param name="pem"></param>
        /// <returns></returns>
        internal override AsymmetricCipherKeyPair? ParseKeyPair(string pem)
        { 
            var parameters = PemService.ParsePem<MLDsaPrivateKeyParameters>(pem);
            return parameters == null ?
                null :
                new AsymmetricCipherKeyPair(parameters.GetPublicKey(), parameters);
        }

        /// <summary>
        /// Parameter set to generate the key for
        /// </summary>
        /// <returns></returns>
        private MLDsaParameters GetParameters()
        {
            var config = _settings.Csr.MlDsa.ParameterSet;
            switch (config?.Trim().ToUpperInvariant())
            {
                case "ML-DSA-44":
                    return MLDsaParameters.ml_dsa_44;
                case "ML-DSA-65":
                    return MLDsaParameters.ml_dsa_65;
                case "ML-DSA-87":
                    return MLDsaParameters.ml_dsa_87;
                default:
                    throw new InvalidOperationException($"Unknown ML-DSA parameter set {config}");
            }
        }

        /// <summary>
        /// The signature algorithm is fully determined by the key, which might
        /// have been generated before the configured parameter set was changed
        /// </summary>
        /// <param name="privateKey"></param>
        /// <returns></returns>
        public override string GetSignatureAlgorithm(AsymmetricKeyParameter privateKey) =>
            ((MLDsaPrivateKeyParameters)privateKey).Parameters.Name;
    }
}
