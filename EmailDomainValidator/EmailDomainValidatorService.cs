using DnsClient;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace EmailDomainValidator
{
    public partial class EmailDomainValidatorService : IEmailDomainValidator, IDisposable
    {
        private const int MaxBlocklistRedirects = 5;

        private readonly EmailValidatorOptions _options;
        private readonly IMemoryCache _cache;
        private readonly ILookupClient _dnsClient;
        private readonly HttpClient? _httpClient;
        private readonly IHttpClientFactory? _httpClientFactory;
        private readonly ILogger<EmailDomainValidatorService>? _logger;
        private readonly bool _ownsCache;
        private readonly bool _ownsHttpClient;
        private bool _disposed;

        // Per-domain single-flight dictionary preventing DNS cache stampedes under high concurrency
        private readonly ConcurrentDictionary<string, Lazy<Task<bool>>> _inFlightDnsLookups =
            new(StringComparer.OrdinalIgnoreCase);

        // Normalized custom filter sets for case-insensitive O(1) lookups
        private readonly FrozenSet<string>? _blockedDomains;
        private readonly FrozenSet<string>? _allowedDomains;
        private readonly string[]? _blockedTlds;

        // Shared embedded blocklist loaded once lazily
        private static readonly Lazy<FrozenSet<string>> DefaultBlocklist = new(LoadEmbeddedBlocklist);

        // Instance blocklist — initialized with default embedded set, replaced atomically on update
        private volatile FrozenSet<string> _blocklist;

        private static readonly IdnMapping Idn = new();

        private static readonly FrozenSet<string> FreeWebmailDomains = new[]
        {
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
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        private static readonly FrozenSet<string> RoleBasedPrefixes = new[]
        {
            "admin", "administrator", "support", "help", "info", "information",
            "contact", "contact-us", "contactus", "sales", "billing", "invoices",
            "accounts", "accounting", "finance", "payment", "payments",
            "office", "frontdesk", "reception", "press", "media", "pr",
            "security", "privacy", "compliance", "legal",
            "marketing", "advertising", "promo",
            "jobs", "careers", "hr", "recruiting", "talent",
            "postmaster", "hostmaster", "webmaster", "root", "abuse",
            "noreply", "no-reply", "no_reply", "do-not-reply", "donotreply",
            "team", "general", "hello", "inquiry", "inquiries", "feedback", "dev", "tech"
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        [GeneratedRegex(
            @"^[a-zA-Z0-9_%+-]+(\.[a-zA-Z0-9_%+-]+)*@[a-zA-Z0-9-]+(\.[a-zA-Z0-9-]+)*\.[a-zA-Z0-9-]{2,}$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            matchTimeoutMilliseconds: 250)]
        private static partial Regex EmailRegex();

        public EmailDomainValidatorService(
            EmailValidatorOptions? options = null,
            IMemoryCache? cache = null,
            ILookupClient? dnsClient = null,
            HttpClient? httpClient = null,
            ILogger<EmailDomainValidatorService>? logger = null)
            : this(options, cache, dnsClient, httpClient, httpClientFactory: null, logger)
        {
        }

        public EmailDomainValidatorService(
            EmailValidatorOptions? options,
            IMemoryCache? cache,
            ILookupClient? dnsClient,
            IHttpClientFactory? httpClientFactory,
            ILogger<EmailDomainValidatorService>? logger = null)
            : this(options, cache, dnsClient, httpClient: null, httpClientFactory, logger)
        {
        }

        private EmailDomainValidatorService(
            EmailValidatorOptions? options,
            IMemoryCache? cache,
            ILookupClient? dnsClient,
            HttpClient? httpClient,
            IHttpClientFactory? httpClientFactory,
            ILogger<EmailDomainValidatorService>? logger)
        {
            _options = options ?? new EmailValidatorOptions();
            _logger = logger;

            if (cache != null)
            {
                _cache = cache;
                _ownsCache = false;
            }
            else
            {
                _cache = new MemoryCache(new MemoryCacheOptions
                {
                    SizeLimit = _options.CacheSizeLimit,
                    CompactionPercentage = 0.2
                });
                _ownsCache = true;
            }

            _dnsClient = dnsClient ?? new LookupClient(new LookupClientOptions
            {
                Timeout = _options.DnsTimeout,
                Retries = 2
            });

            if (httpClient != null)
            {
                _httpClient = httpClient;
                _ownsHttpClient = false;
            }
            else if (httpClientFactory != null)
            {
                _httpClientFactory = httpClientFactory;
                _ownsHttpClient = false;
            }
            else
            {
                _httpClient = new HttpClient(new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    PooledConnectionLifetime = TimeSpan.FromMinutes(15)
                });
                _ownsHttpClient = true;
            }

            _blockedDomains = NormalizeDomainSet(_options.BlockedDomains);
            _allowedDomains = NormalizeDomainSet(_options.AllowedDomains);
            _blockedTlds = NormalizeTlds(_options.BlockedTlds);
            _blocklist = DefaultBlocklist.Value;
        }

        // ── Format ──────────────────────────────────────────────────────────

        public bool IsValidFormat(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return false;
            try
            {
                return EmailRegex().IsMatch(email);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        // ── Disposable ───────────────────────────────────────────────────────

        public bool IsDisposableEmail(string email)
        {
            if (!TryGetDomain(email, out var domain))
                return false;

            return IsDisposableDomain(domain);
        }

        private bool IsDisposableDomain(string domain)
        {
            var blocklist = _blocklist;
            if (blocklist.Contains(domain))
                return true;

            if (_options.BlockDisposableSubdomains)
            {
                var current = domain;
                while (true)
                {
                    int dotIndex = current.IndexOf('.');
                    if (dotIndex < 0 || dotIndex == current.Length - 1) break;
                    current = current[(dotIndex + 1)..];
                    if (blocklist.Contains(current))
                        return true;
                }
            }

            return false;
        }

        // ── Free Webmail, Role-Based, Typo & Normalization ───────────────────

        public bool IsFreeWebmail(string email)
        {
            if (!TryGetDomain(email, out var domain))
                return false;
            return FreeWebmailDomains.Contains(domain);
        }

        public bool IsRoleBasedEmail(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return false;
            int atIndex = email.LastIndexOf('@');
            if (atIndex <= 0) return false;

            var local = email[..atIndex].ToLowerInvariant().Trim();
            int plusIndex = local.IndexOf('+');
            if (plusIndex > 0) local = local[..plusIndex];

            if (RoleBasedPrefixes.Contains(local))
                return true;

            var normalized = local.Replace(".", "").Replace("-", "").Replace("_", "");
            return RoleBasedPrefixes.Contains(normalized);
        }

        public string? SuggestDomainCorrection(string email)
        {
            if (!TryGetDomain(email, out var domain))
                return null;
            return TypoDetector.SuggestDomain(domain, _options.MaxTypoDistance);
        }

        public string NormalizeEmail(string email, bool stripSubaddressing = true, bool stripProviderDots = true)
            => EmailNormalizer.Normalize(email, stripSubaddressing, stripProviderDots);

        // ── MX Records ───────────────────────────────────────────────────────

        /// <summary>
        /// Checks whether the email domain has resolvable MX records (sync).
        /// Note: In ASP.NET Core server applications, prefer using <see cref="HasValidMxRecordsAsync"/>
        /// to avoid blocking threadpool worker threads.
        /// </summary>
        public bool HasValidMxRecords(string email)
        {
            if (!TryGetDomain(email, out var domain))
                return false;

            return HasValidMxRecordsForDomain(domain);
        }

        public async Task<bool> HasValidMxRecordsAsync(string email, CancellationToken cancellationToken = default)
        {
            if (!TryGetDomain(email, out var domain))
                return false;

            return await HasValidMxRecordsForDomainAsync(domain, cancellationToken);
        }

        private bool HasValidMxRecordsForDomain(string domain)
        {
            var cacheKey = CacheKey(domain);
            if (_cache.TryGetValue(cacheKey, out bool cached))
            {
                EmailValidatorMetrics.RecordDnsCacheHit(cached);
                return cached;
            }

            var startTimestamp = Stopwatch.GetTimestamp();
            try
            {
                var result = _dnsClient.Query(domain, QueryType.MX);
                var hasMx = HasAcceptableMxRecords(result);

                if (!hasMx && _options.AllowAddressRecordFallback)
                {
                    var aResult = _dnsClient.Query(domain, QueryType.A);
                    hasMx = aResult.Answers.ARecords().Any();
                    if (!hasMx)
                    {
                        var aaaaResult = _dnsClient.Query(domain, QueryType.AAAA);
                        hasMx = aaaaResult.Answers.AaaaRecords().Any();
                    }
                }

                SetCacheEntry(cacheKey, hasMx);
                EmailValidatorMetrics.RecordDnsLookup(hasMx ? "valid" : "invalid", Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
                return hasMx;
            }
            catch (Exception ex)
            {
                EmailValidatorMetrics.RecordDnsLookup("error", Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
                if (_logger != null)
                    LogDnsLookupError(_logger, domain, ex);
                return false;
            }
        }

        private async Task<bool> HasValidMxRecordsForDomainAsync(string domain, CancellationToken cancellationToken)
        {
            var cacheKey = CacheKey(domain);
            if (_cache.TryGetValue(cacheKey, out bool cached))
            {
                EmailValidatorMetrics.RecordDnsCacheHit(cached);
                return cached;
            }

            // Single-flight coalescing: concurrent callers for the same uncached domain share one DNS query.
            var lazyLookup = _inFlightDnsLookups.GetOrAdd(
                domain,
                static (d, state) => new Lazy<Task<bool>>(
                    () => state.ExecuteDnsLookupAndRemoveAsync(d),
                    LazyThreadSafetyMode.ExecutionAndPublication),
                this);

            try
            {
                return await lazyLookup.Value.WaitAsync(cancellationToken);
            }
            finally
            {
                // Safety cleanup in case task completed synchronously or threw before inner finally ran
                if (lazyLookup.IsValueCreated && lazyLookup.Value.IsCompleted)
                {
                    _inFlightDnsLookups.TryRemove(new KeyValuePair<string, Lazy<Task<bool>>>(domain, lazyLookup));
                }
            }
        }

        private async Task<bool> ExecuteDnsLookupAndRemoveAsync(string domain)
        {
            var cacheKey = CacheKey(domain);
            var startTimestamp = Stopwatch.GetTimestamp();

            try
            {
                // Re-check cache in case a previous flight just populated it
                if (_cache.TryGetValue(cacheKey, out bool cached))
                {
                    EmailValidatorMetrics.RecordDnsCacheHit(cached);
                    return cached;
                }

                var result = await _dnsClient.QueryAsync(domain, QueryType.MX);
                var hasMx = HasAcceptableMxRecords(result);

                if (!hasMx && _options.AllowAddressRecordFallback)
                {
                    var aResult = await _dnsClient.QueryAsync(domain, QueryType.A);
                    hasMx = aResult.Answers.ARecords().Any();
                    if (!hasMx)
                    {
                        var aaaaResult = await _dnsClient.QueryAsync(domain, QueryType.AAAA);
                        hasMx = aaaaResult.Answers.AaaaRecords().Any();
                    }
                }

                SetCacheEntry(cacheKey, hasMx);
                EmailValidatorMetrics.RecordDnsLookup(hasMx ? "valid" : "invalid", Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
                return hasMx;
            }
            catch (Exception ex)
            {
                EmailValidatorMetrics.RecordDnsLookup("error", Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
                if (_logger != null)
                    LogDnsLookupError(_logger, domain, ex);
                return false;
            }
            finally
            {
                _inFlightDnsLookups.TryRemove(domain, out _);
            }
        }

        // ── Validate (bool) ──────────────────────────────────────────────────

        /// <summary>
        /// Runs all validation checks synchronously.
        /// Note: In server applications, prefer <see cref="ValidateEmailAsync"/> to prevent thread starvation.
        /// </summary>
        public bool ValidateEmail(string email)
        {
            var result = ValidateEmailWithResult(email);
            return result.IsValid;
        }

        public async Task<bool> ValidateEmailAsync(string email, CancellationToken cancellationToken = default)
        {
            var result = await ValidateEmailWithResultAsync(email, cancellationToken);
            return result.IsValid;
        }

        // ── Validate (ValidationResult) ──────────────────────────────────────

        public ValidationResult ValidateEmailWithResult(string email)
        {
            var preCheck = EvaluatePreMxChecks(
                email,
                allowDisposable: false,
                allowFreeWebmail: _options.AllowFreeWebmail,
                allowRoleBased: _options.AllowRoleBasedEmails);

            ValidationResult result;
            if (preCheck.EarlyFailure != null)
            {
                result = preCheck.EarlyFailure;
            }
            else if (!HasValidMxRecordsForDomain(preCheck.Domain))
            {
                result = ValidationResult.Fail(
                    ValidationFailureReason.NoMxRecords,
                    email,
                    preCheck.SuggestedEmail,
                    preCheck.SuggestedDomain,
                    preCheck.IsDisposable,
                    preCheck.IsFreeWebmail,
                    preCheck.IsRoleBased,
                    preCheck.NormalizedEmail);
            }
            else
            {
                result = ValidationResult.Success(
                    email,
                    preCheck.SuggestedEmail,
                    preCheck.SuggestedDomain,
                    preCheck.IsFreeWebmail,
                    preCheck.IsRoleBased,
                    preCheck.NormalizedEmail);
            }

            EmailValidatorMetrics.RecordValidation(result);
            return result;
        }

        public async Task<ValidationResult> ValidateEmailWithResultAsync(string email, CancellationToken cancellationToken = default)
        {
            var preCheck = EvaluatePreMxChecks(
                email,
                allowDisposable: false,
                allowFreeWebmail: _options.AllowFreeWebmail,
                allowRoleBased: _options.AllowRoleBasedEmails);

            ValidationResult result;
            if (preCheck.EarlyFailure != null)
            {
                result = preCheck.EarlyFailure;
            }
            else if (!await HasValidMxRecordsForDomainAsync(preCheck.Domain, cancellationToken))
            {
                result = ValidationResult.Fail(
                    ValidationFailureReason.NoMxRecords,
                    email,
                    preCheck.SuggestedEmail,
                    preCheck.SuggestedDomain,
                    preCheck.IsDisposable,
                    preCheck.IsFreeWebmail,
                    preCheck.IsRoleBased,
                    preCheck.NormalizedEmail);
            }
            else
            {
                result = ValidationResult.Success(
                    email,
                    preCheck.SuggestedEmail,
                    preCheck.SuggestedDomain,
                    preCheck.IsFreeWebmail,
                    preCheck.IsRoleBased,
                    preCheck.NormalizedEmail);
            }

            EmailValidatorMetrics.RecordValidation(result);
            return result;
        }

        /// <summary>
        /// Runs validation for <see cref="ValidateEmailDomainAttribute"/>, respecting configured custom domain/TLD
        /// lists as well as the attribute's per-property policy flags.
        /// </summary>
        internal ValidationResult ValidateForAttribute(
            string email,
            bool requireMx,
            bool allowDisposable,
            bool allowFreeWebmail,
            bool allowRoleBased)
        {
            bool effectiveAllowFreeWebmail = allowFreeWebmail && _options.AllowFreeWebmail;
            bool effectiveAllowRoleBased = allowRoleBased && _options.AllowRoleBasedEmails;

            var preCheck = EvaluatePreMxChecks(
                email,
                allowDisposable: allowDisposable,
                allowFreeWebmail: effectiveAllowFreeWebmail,
                allowRoleBased: effectiveAllowRoleBased);

            ValidationResult result;
            if (preCheck.EarlyFailure != null)
            {
                result = preCheck.EarlyFailure;
            }
            else if (requireMx && !HasValidMxRecordsForDomain(preCheck.Domain))
            {
                result = ValidationResult.Fail(
                    ValidationFailureReason.NoMxRecords,
                    email,
                    preCheck.SuggestedEmail,
                    preCheck.SuggestedDomain,
                    preCheck.IsDisposable,
                    preCheck.IsFreeWebmail,
                    preCheck.IsRoleBased,
                    preCheck.NormalizedEmail);
            }
            else
            {
                result = new ValidationResult(
                    isValid: true,
                    reason: ValidationFailureReason.None,
                    email: email,
                    suggestedEmail: preCheck.SuggestedEmail,
                    suggestedDomain: preCheck.SuggestedDomain,
                    isDisposable: preCheck.IsDisposable,
                    isFreeWebmail: preCheck.IsFreeWebmail,
                    isRoleBased: preCheck.IsRoleBased,
                    normalizedEmail: preCheck.NormalizedEmail);
            }

            EmailValidatorMetrics.RecordValidation(result);
            return result;
        }

        private readonly record struct PreMxEvaluation(
            string Domain,
            string? NormalizedEmail,
            string? SuggestedDomain,
            string? SuggestedEmail,
            bool IsDisposable,
            bool IsFreeWebmail,
            bool IsRoleBased,
            ValidationResult? EarlyFailure);

        private PreMxEvaluation EvaluatePreMxChecks(
            string email,
            bool allowDisposable,
            bool allowFreeWebmail,
            bool allowRoleBased)
        {
            if (string.IsNullOrWhiteSpace(email) || !IsValidFormat(email) || !TryGetDomain(email, out var domain))
            {
                return new PreMxEvaluation(
                    string.Empty, null, null, null, false, false, false,
                    ValidationResult.Fail(ValidationFailureReason.InvalidFormat, email));
            }

            var normalizedEmail = EmailNormalizer.Normalize(email);
            bool isDisposable = IsDisposableDomain(domain);
            bool isFreeWebmail = FreeWebmailDomains.Contains(domain);
            bool isRoleBased = IsRoleBasedEmail(email);

            string? suggestedDomain = null;
            string? suggestedEmail = null;
            if (_options.EnableTypoSuggestions)
            {
                suggestedDomain = TypoDetector.SuggestDomain(domain, _options.MaxTypoDistance);
                if (suggestedDomain != null)
                {
                    int atIndex = email.LastIndexOf('@');
                    var local = atIndex > 0 ? email[..atIndex] : "";
                    suggestedEmail = $"{local}@{suggestedDomain}";
                }
            }

            // Check blocked TLDs (normalized with leading '.')
            if (_blockedTlds != null)
            {
                foreach (var tld in _blockedTlds)
                {
                    if (domain.EndsWith(tld, StringComparison.OrdinalIgnoreCase))
                    {
                        return new PreMxEvaluation(
                            domain, normalizedEmail, suggestedDomain, suggestedEmail, isDisposable, isFreeWebmail, isRoleBased,
                            ValidationResult.Fail(ValidationFailureReason.BlockedTld, email, suggestedEmail, suggestedDomain, isDisposable, isFreeWebmail, isRoleBased, normalizedEmail));
                    }
                }
            }

            // Check custom blocked domains
            if (_blockedDomains != null && _blockedDomains.Contains(domain))
            {
                return new PreMxEvaluation(
                    domain, normalizedEmail, suggestedDomain, suggestedEmail, isDisposable, isFreeWebmail, isRoleBased,
                    ValidationResult.Fail(ValidationFailureReason.BlockedDomain, email, suggestedEmail, suggestedDomain, isDisposable, isFreeWebmail, isRoleBased, normalizedEmail));
            }

            // Check custom allowed domains (whitelist)
            if (_allowedDomains != null && _allowedDomains.Count > 0 && !_allowedDomains.Contains(domain))
            {
                return new PreMxEvaluation(
                    domain, normalizedEmail, suggestedDomain, suggestedEmail, isDisposable, isFreeWebmail, isRoleBased,
                    ValidationResult.Fail(ValidationFailureReason.DomainNotAllowed, email, suggestedEmail, suggestedDomain, isDisposable, isFreeWebmail, isRoleBased, normalizedEmail));
            }

            // Check disposable
            if (!allowDisposable && isDisposable)
            {
                return new PreMxEvaluation(
                    domain, normalizedEmail, suggestedDomain, suggestedEmail, isDisposable, isFreeWebmail, isRoleBased,
                    ValidationResult.Fail(ValidationFailureReason.DisposableDomain, email, suggestedEmail, suggestedDomain, isDisposable, isFreeWebmail, isRoleBased, normalizedEmail));
            }

            // Check role-based restriction
            if (!allowRoleBased && isRoleBased)
            {
                return new PreMxEvaluation(
                    domain, normalizedEmail, suggestedDomain, suggestedEmail, isDisposable, isFreeWebmail, isRoleBased,
                    ValidationResult.Fail(ValidationFailureReason.RoleBasedEmail, email, suggestedEmail, suggestedDomain, isDisposable, isFreeWebmail, isRoleBased, normalizedEmail));
            }

            // Check free webmail restriction
            if (!allowFreeWebmail && isFreeWebmail)
            {
                return new PreMxEvaluation(
                    domain, normalizedEmail, suggestedDomain, suggestedEmail, isDisposable, isFreeWebmail, isRoleBased,
                    ValidationResult.Fail(ValidationFailureReason.FreeWebmailDomain, email, suggestedEmail, suggestedDomain, isDisposable, isFreeWebmail, isRoleBased, normalizedEmail));
            }

            return new PreMxEvaluation(domain, normalizedEmail, suggestedDomain, suggestedEmail, isDisposable, isFreeWebmail, isRoleBased, null);
        }

        // ── Batch Validation ─────────────────────────────────────────────────

        public async IAsyncEnumerable<ValidationResult> ValidateBatchAsync(
            IEnumerable<string> emails,
            int maxConcurrency = 10,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (emails == null) yield break;

            var channel = Channel.CreateBounded<ValidationResult>(new BoundedChannelOptions(Math.Max(1, maxConcurrency) * 2)
            {
                SingleWriter = false,
                SingleReader = true
            });

            var parallelTask = Task.Run(async () =>
            {
                try
                {
                    var parallelOptions = new ParallelOptions
                    {
                        MaxDegreeOfParallelism = Math.Max(1, maxConcurrency),
                        CancellationToken = cancellationToken
                    };

                    await Parallel.ForEachAsync(emails, parallelOptions, async (email, ct) =>
                    {
                        var result = await ValidateEmailWithResultAsync(email, ct);
                        await channel.Writer.WriteAsync(result, ct);
                    });
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    channel.Writer.TryComplete(ex);
                    return;
                }
                finally
                {
                    channel.Writer.TryComplete();
                }
            }, cancellationToken);

            while (await channel.Reader.WaitToReadAsync(cancellationToken))
            {
                while (channel.Reader.TryRead(out var item))
                {
                    yield return item;
                }
            }

            await parallelTask;
        }

        // ── Blocklist update ─────────────────────────────────────────────────

        public Task UpdateBlocklistAsync(CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(_options.BlocklistUpdateUrl))
            {
                throw new InvalidOperationException(
                    $"Cannot update blocklist without a URL because {nameof(EmailValidatorOptions.BlocklistUpdateUrl)} is not configured.");
            }

            return UpdateBlocklistAsync(_options.BlocklistUpdateUrl, cancellationToken);
        }

        public async Task UpdateBlocklistAsync(string url, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(url))
                throw new ArgumentException("Blocklist URL cannot be null or empty.", nameof(url));

            if (!Uri.TryCreate(url, UriKind.Absolute, out var currentUri))
                throw new ArgumentException($"Invalid blocklist URL format: '{url}'.", nameof(url));

            try
            {
                var client = _httpClientFactory != null
                    ? _httpClientFactory.CreateClient(ServiceCollectionExtensions.HttpClientName)
                    : _httpClient!;

                using var response = await SendWithValidatedRedirectsAsync(client, currentUri, cancellationToken);
                response.EnsureSuccessStatusCode();

                if (response.Content.Headers.ContentLength.HasValue &&
                    response.Content.Headers.ContentLength.Value > _options.MaxBlocklistSizeBytes)
                {
                    throw new InvalidOperationException(
                        $"Blocklist response size ({response.Content.Headers.ContentLength.Value} bytes) exceeds maximum allowed size of {_options.MaxBlocklistSizeBytes} bytes.");
                }

                await using var rawStream = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var boundedStream = new BoundedReadStream(rawStream, _options.MaxBlocklistSizeBytes);
                using var reader = new StreamReader(boundedStream);

                var lines = new List<string>();
                string? line;

                while ((line = await reader.ReadLineAsync(cancellationToken)) != null)
                {
                    var trimmed = line.Trim();
                    if (!string.IsNullOrWhiteSpace(trimmed) && !trimmed.StartsWith("//"))
                    {
                        lines.Add(trimmed);
                    }
                }

                var updated = lines.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
                _blocklist = updated;

                EmailValidatorMetrics.RecordBlocklistUpdate(success: true);
                if (_logger != null)
                    LogBlocklistUpdated(_logger, updated.Count, url);
            }
            catch (Exception ex)
            {
                EmailValidatorMetrics.RecordBlocklistUpdate(success: false);
                if (_logger != null)
                    LogBlocklistUpdateFailed(_logger, url, ex);
                throw;
            }
        }

        private async Task<HttpResponseMessage> SendWithValidatedRedirectsAsync(
            HttpClient client,
            Uri initialUri,
            CancellationToken cancellationToken)
        {
            var currentUri = initialUri;

            for (int redirectCount = 0; redirectCount <= MaxBlocklistRedirects; redirectCount++)
            {
                await ValidateBlocklistUrlAsync(currentUri, cancellationToken);

                using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
                var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                // Defense-in-depth: if an injected HttpClient followed redirects internally, validate the final URI too.
                var finalUri = response.RequestMessage?.RequestUri;
                if (finalUri != null && !Uri.Equals(finalUri, currentUri))
                {
                    try
                    {
                        await ValidateBlocklistUrlAsync(finalUri, cancellationToken);
                    }
                    catch
                    {
                        response.Dispose();
                        throw;
                    }
                }

                if (!IsRedirectStatus(response.StatusCode))
                    return response;

                var location = response.Headers.Location;
                response.Dispose();

                if (location == null)
                    throw new InvalidOperationException("Blocklist server returned a redirect response without a Location header.");

                if (redirectCount == MaxBlocklistRedirects)
                    throw new InvalidOperationException($"Blocklist download exceeded maximum redirect limit ({MaxBlocklistRedirects}).");

                currentUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
            }

            throw new InvalidOperationException($"Blocklist download exceeded maximum redirect limit ({MaxBlocklistRedirects}).");
        }

        private static bool IsRedirectStatus(HttpStatusCode statusCode) => statusCode is
            HttpStatusCode.Moved or
            HttpStatusCode.Found or
            HttpStatusCode.SeeOther or
            HttpStatusCode.TemporaryRedirect or
            HttpStatusCode.PermanentRedirect;

        private async Task ValidateBlocklistUrlAsync(Uri uri, CancellationToken cancellationToken)
        {
            if (_options.AllowInsecureBlocklistUrls) return;

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"Insecure URL scheme '{uri.Scheme}' rejected. Blocklist updates require HTTPS for security.",
                    nameof(uri));
            }

            // SSRF protection: check if host is IP or resolves to restricted IP
            if (IPAddress.TryParse(uri.DnsSafeHost, out var ip))
            {
                if (IsPrivateOrRestrictedIp(ip))
                {
                    throw new ArgumentException(
                        $"Blocklist URL host '{uri.DnsSafeHost}' is a restricted private or link-local address.",
                        nameof(uri));
                }
            }
            else
            {
                try
                {
                    var addresses = await Dns.GetHostAddressesAsync(uri.DnsSafeHost, cancellationToken);
                    if (addresses.Any(IsPrivateOrRestrictedIp))
                    {
                        throw new ArgumentException(
                            $"Blocklist URL host '{uri.DnsSafeHost}' resolves to a restricted private or link-local address.",
                            nameof(uri));
                    }
                }
                catch (ArgumentException)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // If DNS resolution fails, HttpClient will report connection failure
                }
            }
        }

        private static bool IsPrivateOrRestrictedIp(IPAddress ip)
        {
            if (IPAddress.IsLoopback(ip)) return true;

            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            {
                if (ip.Equals(IPAddress.IPv6None) || ip.Equals(IPAddress.IPv6Any)) return true;
                if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return true;

                if (ip.IsIPv4MappedToIPv6)
                {
                    ip = ip.MapToIPv4();
                }
                else
                {
                    byte[] v6Bytes = ip.GetAddressBytes();
                    // fc00::/7 — IPv6 Unique Local Addresses (private)
                    if ((v6Bytes[0] & 0xFE) == 0xFC) return true;
                    return false;
                }
            }

            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                byte[] bytes = ip.GetAddressBytes();
                if (bytes[0] == 0) return true;                                        // 0.0.0.0/8 (This network)
                if (bytes[0] == 10) return true;                                       // 10.0.0.0/8 (Private)
                if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) return true; // 100.64.0.0/10 (CGNAT / Shared)
                if (bytes[0] == 127) return true;                                      // 127.0.0.0/8 (Loopback)
                if (bytes[0] == 169 && bytes[1] == 254) return true;                   // 169.254.0.0/16 (Link-local / Cloud Metadata)
                if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;  // 172.16.0.0/12 (Private)
                if (bytes[0] == 192 && bytes[1] == 168) return true;                   // 192.168.0.0/16 (Private)
                if (bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19)) return true;// 198.18.0.0/15 (Benchmarking)
                if (bytes[0] >= 224) return true;                                      // 224.0.0.0/4 Multicast & 240.0.0.0/4 Reserved/Broadcast
            }

            return false;
        }

        // ── Disposal ─────────────────────────────────────────────────────────

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_ownsCache)
                _cache.Dispose();

            if (_ownsHttpClient)
                _httpClient?.Dispose();

            GC.SuppressFinalize(this);
        }

        // ── Structured Logging ───────────────────────────────────────────────

        [LoggerMessage(
            EventId = 1001,
            Level = LogLevel.Warning,
            Message = "DNS MX lookup failed for domain {Domain}.")]
        private static partial void LogDnsLookupError(ILogger logger, string domain, Exception exception);

        [LoggerMessage(
            EventId = 1002,
            Level = LogLevel.Information,
            Message = "Disposable email blocklist updated with {DomainCount} domains from {BlocklistUrl}.")]
        private static partial void LogBlocklistUpdated(ILogger logger, int domainCount, string blocklistUrl);

        [LoggerMessage(
            EventId = 1003,
            Level = LogLevel.Warning,
            Message = "Failed to update disposable email blocklist from {BlocklistUrl}.")]
        private static partial void LogBlocklistUpdateFailed(ILogger logger, string blocklistUrl, Exception exception);

        // ── Helpers ──────────────────────────────────────────────────────────

        private static string CacheKey(string domain) => $"mx:{domain}";

        private void SetCacheEntry(string cacheKey, bool value)
        {
            var ttl = value ? _options.CacheTtl : _options.NegativeCacheTtl;
            if (ttl <= TimeSpan.Zero) return;

            var entryOptions = new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = ttl,
                Size = 1
            };
            _cache.Set(cacheKey, value, entryOptions);
        }

        public static bool TryGetDomain(string email, out string domain)
        {
            domain = string.Empty;
            if (string.IsNullOrWhiteSpace(email)) return false;
            int atIndex = email.LastIndexOf('@');
            if (atIndex <= 0 || atIndex >= email.Length - 1) return false;

            var rawDomain = email[(atIndex + 1)..].Trim().TrimEnd('.');
            if (rawDomain.Length == 0) return false;

            domain = NormalizeDomain(rawDomain);
            return domain.Length > 0;
        }

        private static string NormalizeDomain(string rawDomain)
        {
            var trimmed = rawDomain.Trim().TrimEnd('.');
            if (trimmed.Length == 0) return string.Empty;

            try
            {
                return Idn.GetAscii(trimmed).ToLowerInvariant();
            }
            catch
            {
                return trimmed.ToLowerInvariant();
            }
        }

        private static FrozenSet<string>? NormalizeDomainSet(ISet<string>? domains)
        {
            if (domains == null || domains.Count == 0)
                return null;

            return domains
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Select(NormalizeDomain)
                .Where(d => d.Length > 0)
                .ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        }

        private static string[]? NormalizeTlds(ISet<string>? tlds)
        {
            if (tlds == null || tlds.Count == 0)
                return null;

            var normalized = tlds
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t =>
                {
                    var clean = t.Trim().ToLowerInvariant();
                    return clean.StartsWith('.') ? clean : "." + clean;
                })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return normalized.Length > 0 ? normalized : null;
        }

        private bool HasAcceptableMxRecords(IDnsQueryResponse result)
        {
            var records = result.Answers.MxRecords();
            if (_options.RejectNullMx)
            {
                return records.Any(mx =>
                {
                    var exchange = mx.Exchange?.Value?.Trim();
                    return !string.IsNullOrEmpty(exchange) && exchange != ".";
                });
            }
            return records.Any();
        }

        private static FrozenSet<string> LoadEmbeddedBlocklist()
        {
            var assembly = Assembly.GetExecutingAssembly();
            const string resourceName = "EmailDomainValidator.disposable_email_blocklist.conf";

            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new FileNotFoundException($"Embedded resource '{resourceName}' not found.");
            using var reader = new StreamReader(stream);

            var lines = reader.ReadToEnd()
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith("//"));

            return lines.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Stream wrapper enforcing a strict raw byte limit to defend against memory bombs and multi-byte UTF-8 amplification.
        /// </summary>
        private sealed class BoundedReadStream : Stream
        {
            private readonly Stream _inner;
            private readonly long _maxBytes;
            private long _bytesRead;

            public BoundedReadStream(Stream inner, long maxBytes)
            {
                _inner = inner;
                _maxBytes = maxBytes;
            }

            public override bool CanRead => _inner.CanRead;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => _bytesRead;
                set => throw new NotSupportedException();
            }

            public override void Flush() => _inner.Flush();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                int read = _inner.Read(buffer, offset, count);
                EnforceLimit(read);
                return read;
            }

            public override int Read(Span<byte> buffer)
            {
                int read = _inner.Read(buffer);
                EnforceLimit(read);
                return read;
            }

            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                int read = await _inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken);
                EnforceLimit(read);
                return read;
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                int read = await _inner.ReadAsync(buffer, cancellationToken);
                EnforceLimit(read);
                return read;
            }

            private void EnforceLimit(int bytesJustRead)
            {
                _bytesRead += bytesJustRead;
                if (_bytesRead > _maxBytes)
                {
                    throw new InvalidOperationException(
                        $"Blocklist download exceeded maximum allowed size of {_maxBytes} bytes.");
                }
            }
        }
    }
}
