using System.Collections.Generic;

namespace PKISharp.WACS.Configuration.Settings.Types.Csr
{
    public interface IMlDsaSettings
    {
        /// <summary>
        /// The parameter set to use for ML-DSA certificates.
        /// </summary>
        string ParameterSet { get; }
    }

    internal class InheritMlDsaSettings(params IEnumerable<MlDsaSettings?> chain) : InheritSettings<MlDsaSettings>(chain), IMlDsaSettings
    {
        public string ParameterSet => Get(x => x.ParameterSet) ?? "ML-DSA-65";
    }

    public class MlDsaSettings
    {
        [SettingsValue(
            Default = "ML-DSA-65",
            Warning = "Note that most certificate providers and clients do not support ML-DSA yet.",
            Description = "The parameter set to use for ML-DSA (post-quantum) certificates. This should be one of <code>\"ML-DSA-44\"</code>, <code>\"ML-DSA-65\"</code> or <code>\"ML-DSA-87\"</code>.")]
        public string? ParameterSet { get; set; }
    }
}
