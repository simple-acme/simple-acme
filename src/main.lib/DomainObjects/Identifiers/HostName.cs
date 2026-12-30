using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PKISharp.WACS.DomainObjects.Identifiers
{
    /// <summary>
    /// Represent a potentially international hostname, which can be represented
    /// in Unicode or Punycode. The Unicode representation is used for display purposes
    /// while the Punycode representation is used for certificate requests.
    /// </summary>
    [DebuggerDisplay("{Unicode}")]
    public partial class HostName : IEquatable<HostName>, IComparable, IComparable<HostName>
    {
        /// <summary>
        /// We parse wildcards, which do not meet UseStd3AsciiRules requirement
        /// </summary>
        private static readonly IdnMapping _idn = new() { UseStd3AsciiRules = false };
        public static readonly HostName Empty = new(string.Empty, string.Empty) { IsEmpty = true };

        public static HostName Parse(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return Empty;
            }
            if (value == "*")
            {
                return Empty;
            }
            value = value.TrimEnd('.');
            try
            {
                var punycode = _idn.GetAscii(value.ToLowerInvariant());
                var unicode = _idn.GetUnicode(punycode).ToLowerInvariant();
                return new HostName(unicode, punycode);
            }
            catch
            {
                // If normalization fails, fall back to the raw
                // input and hope for the best :)

                // This could happen for host names that are not
                // valid according to the IDNA2008 standard, but are
                // still used in practice.
                return new HostName(value, value);
            }
        }

        private HostName(string unicode, string punycode)
        {
            Unicode = unicode;
            Punycode = punycode;
            UnicodeDomain = IsWildcard ? Unicode[2..] : Unicode;
            PunycodeDomain = IsWildcard ? Punycode[2..] : Punycode;
        }
        public bool IsEmpty { get; private set; }
        public bool IsCommon => IsValid && Punycode.Length <= Constants.MaxCommonName;
        public bool IsWildcard => Unicode.StartsWith("*.");
        public bool IsValid => IsDnsName(PunycodeDomain);
        public string Unicode { get; private set; }
        public string Punycode { get; private set; }
        public string UnicodeDomain { get; private set; }
        public string PunycodeDomain { get; private set; }
        public override string ToString() => Unicode;
        public override bool Equals(object? obj) => (obj as HostName) == this;
        public override int GetHashCode() => ToString().GetHashCode();
        public bool Equals(HostName? other) => other == this;
        public int CompareTo(object? obj) => ToString().CompareTo((obj as HostName)?.ToString());
        public int CompareTo(HostName? other) => ToString().CompareTo(other?.ToString());
        public static bool operator ==(HostName? a, HostName? b) => string.Equals(a?.ToString(), b?.ToString());
        public static bool operator !=(HostName? a, HostName? b) => !(a == b);
        public static implicit operator HostName(string v) => Parse(v);

        /// <summary>
        /// Test if a value is a DNS name made up exclusively of ASCII letters, digits,
        /// hyphens and underscores, separated by single dots. Internationalised names
        /// are expected in their punycode form.
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public static bool IsDnsName([NotNullWhen(true)] string? value) =>
            !string.IsNullOrEmpty(value) &&
            value.Length <= 253 &&
            value[0] != '-' &&
            DnsNameRegex().IsMatch(value);

        [GeneratedRegex(@"^[A-Za-z0-9_-]{1,63}(\.[A-Za-z0-9_-]{1,63})*\z")]
        private static partial Regex DnsNameRegex();
    }
}
