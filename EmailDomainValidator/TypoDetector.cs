using System.Buffers;
using System.Collections.Frozen;

namespace EmailDomainValidator
{
    /// <summary>
    /// Utility for detecting common domain typos using Damerau-Levenshtein distance against popular email domains.
    /// </summary>
    public static class TypoDetector
    {
        public static readonly string[] PopularDomains =
        [
            "gmail.com", "googlemail.com", "yahoo.com", "ymail.com", "rocketmail.com",
            "hotmail.com", "outlook.com", "live.com", "msn.com",
            "icloud.com", "me.com", "mac.com",
            "aol.com", "aim.com",
            "protonmail.com", "proton.me",
            "zoho.com", "zohomail.com",
            "mail.com", "email.com", "usa.com",
            "gmx.com", "gmx.net", "gmx.de",
            "yandex.com", "yandex.ru", "ya.ru",
            "fastmail.com",
            "comcast.net", "sbcglobal.net", "att.net", "verizon.net", "cox.net", "bellsouth.net",
            "charter.net", "earthlink.net",
            "t-online.de", "web.de", "freenet.de",
            "orange.fr", "free.fr", "sfr.fr", "laposte.net", "wanadoo.fr",
            "libero.it", "virgilio.it", "alice.it",
            "uol.com.br", "bol.com.br", "terra.com.br",
            "mail.ru", "inbox.ru", "list.ru", "bk.ru",
            "qq.com", "163.com", "126.com", "sina.com",
            "rediffmail.com"
        ];

        private static readonly FrozenSet<string> PopularDomainSet =
            PopularDomains.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

#if NET9_0_OR_GREATER
        private static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> PopularDomainSpanLookup =
            PopularDomainSet.GetAlternateLookup<ReadOnlySpan<char>>();
#endif

        /// <summary>
        /// Attempts to find a close match for <paramref name="domain"/> among popular email providers.
        /// Returns null if <paramref name="domain"/> is already an exact match or no close match is found within <paramref name="maxDistance"/>.
        /// </summary>
        public static string? SuggestDomain(string domain, int maxDistance = 2)
        {
            if (string.IsNullOrWhiteSpace(domain) || maxDistance < 1) return null;

            ReadOnlySpan<char> cleanDomain = domain.AsSpan().Trim().TrimEnd('.');
            if (cleanDomain.IsEmpty) return null;

            // O(1) exact-match check
#if NET9_0_OR_GREATER
            if (PopularDomainSpanLookup.Contains(cleanDomain))
                return null;
#else
            var cleanString = cleanDomain.Length == domain.Length ? domain : cleanDomain.ToString();
            if (PopularDomainSet.Contains(cleanString))
                return null;
#endif

            string? bestMatch = null;
            int bestDistance = maxDistance + 1;

            foreach (var popular in PopularDomains)
            {
                if (Math.Abs(cleanDomain.Length - popular.Length) >= bestDistance)
                    continue;

                int dist = DamerauLevenshteinDistance(cleanDomain, popular.AsSpan());
                if (dist < bestDistance)
                {
                    bestDistance = dist;
                    bestMatch = popular;
                    if (bestDistance == 1)
                        return bestMatch; // Cannot beat distance 1 since exact matches were already ruled out
                }
            }

            return bestMatch;
        }

        /// <summary>
        /// Computes the Damerau-Levenshtein distance (insertions, deletions, substitutions, transpositions).
        /// </summary>
        public static int DamerauLevenshteinDistance(string source, string target)
        {
            if (string.IsNullOrEmpty(source)) return string.IsNullOrEmpty(target) ? 0 : target.Length;
            if (string.IsNullOrEmpty(target)) return source.Length;

            return DamerauLevenshteinDistance(source.AsSpan(), target.AsSpan());
        }

        private static int DamerauLevenshteinDistance(ReadOnlySpan<char> source, ReadOnlySpan<char> target)
        {
            int lenSource = source.Length;
            int lenTarget = target.Length;

            if (lenSource == 0) return lenTarget;
            if (lenTarget == 0) return lenSource;
            if (Math.Abs(lenSource - lenTarget) > 3) return int.MaxValue;

            int rowLen = lenTarget + 1;
            int totalInts = rowLen * 3;
            int[]? rented = null;
            Span<int> buffer = totalInts <= 384
                ? stackalloc int[totalInts]
                : (rented = ArrayPool<int>.Shared.Rent(totalInts)).AsSpan(0, totalInts);

            try
            {
                Span<int> prevPrev = buffer.Slice(0, rowLen);
                Span<int> prev = buffer.Slice(rowLen, rowLen);
                Span<int> curr = buffer.Slice(rowLen * 2, rowLen);

                for (int j = 0; j <= lenTarget; j++)
                    prev[j] = j;

                char prevSourceChar = '\0';

                for (int i = 1; i <= lenSource; i++)
                {
                    char sourceChar = char.ToLowerInvariant(source[i - 1]);
                    curr[0] = i;

                    char prevTargetChar = '\0';

                    for (int j = 1; j <= lenTarget; j++)
                    {
                        char targetChar = char.ToLowerInvariant(target[j - 1]);
                        int cost = sourceChar == targetChar ? 0 : 1;

                        int del = prev[j] + 1;
                        int ins = curr[j - 1] + 1;
                        int sub = prev[j - 1] + cost;
                        int best = del < ins ? (del < sub ? del : sub) : (ins < sub ? ins : sub);

                        if (i > 1 && j > 1 && sourceChar == prevTargetChar && prevSourceChar == targetChar)
                        {
                            int trans = prevPrev[j - 2] + cost;
                            if (trans < best) best = trans;
                        }

                        curr[j] = best;
                        prevTargetChar = targetChar;
                    }

                    prevSourceChar = sourceChar;

                    // Rotate rows: prevPrev <- prev, prev <- curr, curr <- old prevPrev
                    var tmp = prevPrev;
                    prevPrev = prev;
                    prev = curr;
                    curr = tmp;
                }

                return prev[lenTarget];
            }
            finally
            {
                if (rented != null)
                    ArrayPool<int>.Shared.Return(rented);
            }
        }
    }
}
