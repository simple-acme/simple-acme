using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.RegularExpressions;

namespace PKISharp.WACS.Extensions
{
    /// <summary>
    /// Validation and normalisation for values that originate outside the local
    /// configuration, such as ACME server responses, DNS answers and certificate
    /// contents.
    /// </summary>
    public static partial class ExternalValue
    {
        /// <summary>
        /// Maximum length of a DNS name in presentation format without the trailing dot
        /// </summary>
        private const int MaxDnsNameLength = 253;

        /// <summary>
        /// Test if a value is a DNS name made up exclusively of ASCII letters, digits,
        /// hyphens and underscores, separated by single dots. Internationalised names
        /// are expected in their punycode form.
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public static bool IsDnsName([NotNullWhen(true)] string? value) =>
            !string.IsNullOrEmpty(value) &&
            value.Length <= MaxDnsNameLength &&
            value[0] != '-' &&
            DnsNameRegex().IsMatch(value);

        [GeneratedRegex(@"^[A-Za-z0-9_-]{1,63}(\.[A-Za-z0-9_-]{1,63})*\z")]
        private static partial Regex DnsNameRegex();
    }
}
