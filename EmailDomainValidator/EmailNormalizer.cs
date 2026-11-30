using System.Collections.Frozen;

namespace EmailDomainValidator
{
    /// <summary>
    /// Utility for canonicalizing email addresses to detect provider aliases and prevent duplicate account abuse
    /// (e.g., <c>j.o.h.n+trial2@googlemail.com</c> -&gt; <c>john@gmail.com</c>).
    /// </summary>
    public static class EmailNormalizer
    {
        private static readonly FrozenSet<string> DotInsensitiveDomains = new[]
        {
            "gmail.com",
            "googlemail.com"
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        private static readonly FrozenDictionary<string, string> DomainAliases =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["googlemail.com"] = "gmail.com"
            }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Normalizes an email address into its canonical form:
        /// lowercases and trims the address, converts IDN domains to ASCII Punycode,
        /// resolves known provider domain aliases (e.g. <c>googlemail.com</c> -&gt; <c>gmail.com</c>),
        /// optionally strips <c>+tag</c> sub-addressing, and optionally removes dots for dot-insensitive providers (Gmail).
        /// </summary>
        /// <param name="email">The input email address.</param>
        /// <param name="stripSubaddressing">When true (default), removes <c>+...</c> tags from the local part.</param>
        /// <param name="stripProviderDots">When true (default), removes <c>.</c> from the local part for dot-insensitive providers (Gmail).</param>
        /// <returns>The normalized canonical email string, or an empty string if input is null/whitespace.</returns>
        public static string Normalize(
            string email,
            bool stripSubaddressing = true,
            bool stripProviderDots = true)
        {
            if (string.IsNullOrWhiteSpace(email))
                return string.Empty;

            var trimmed = email.Trim();
            int atIndex = trimmed.LastIndexOf('@');
            if (atIndex <= 0 || atIndex >= trimmed.Length - 1)
                return trimmed.ToLowerInvariant();

            if (!EmailDomainValidatorService.TryGetDomain(trimmed, out var domain))
                return trimmed.ToLowerInvariant();

            var local = trimmed[..atIndex].Trim().ToLowerInvariant();

            if (stripSubaddressing)
            {
                int plusIndex = local.IndexOf('+');
                if (plusIndex > 0)
                    local = local[..plusIndex];
            }

            if (stripProviderDots && DotInsensitiveDomains.Contains(domain))
            {
                local = local.Replace(".", string.Empty);
            }

            if (DomainAliases.TryGetValue(domain, out var canonicalDomain))
            {
                domain = canonicalDomain;
            }

            return $"{local}@{domain}";
        }
    }
}
