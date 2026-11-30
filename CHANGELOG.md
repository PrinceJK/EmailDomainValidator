# Changelog

All notable changes to **EmailDomainValidator** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## [2.2.0] - 2026-11-30

### Added
- **Email Canonicalization (`NormalizeEmail`)**: Added `EmailNormalizer.Normalize(...)`, `IEmailDomainValidator.NormalizeEmail(...)`, `EmailValidator.NormalizeEmail(...)`, and `ValidationResult.NormalizedEmail` to normalize provider aliases (`+tag` sub-addressing, Gmail dot-insensitivity, and `googlemail.com` → `gmail.com`).
- **Built-in Runtime Auto-Refresh**: Added `services.AddEmailDomainValidatorAutoRefresh(...)` backed by a `PeriodicTimer` `BackgroundService`, plus `EmailValidatorOptions.DefaultBlocklistUrl`, `BlocklistRefreshInterval`, and `RefreshBlocklistOnStartup`.
- **DNS Cache Stampede Protection**: Concurrent async DNS lookups for the same uncached domain now coalesce into a single shared in-flight DNS query while honoring per-caller cancellation tokens.
- **Negative DNS Caching**: Added `EmailValidatorOptions.NegativeCacheTtl` (defaults to 5 minutes) so transient DNS failures do not cache negatively for the full positive `CacheTtl` (1 hour).
- **Observability**:
  - Added zero-dependency `System.Diagnostics.Metrics` instrumentation via `EmailValidatorMetrics` (`MeterName = "EmailDomainValidator"`) for OpenTelemetry, Prometheus, and Application Insights.
  - Added optional `ILogger<EmailDomainValidatorService>` with AOT-compatible `[LoggerMessage]` structured events for DNS errors and blocklist refreshes.
- **Benchmark Suite**: Added `EmailDomainValidator.Benchmarks` (`BenchmarkDotNet`) to measure latency and memory allocations across hot paths.

### Changed
- **48x Faster `TypoDetector`**: Replaced 2D heap-allocated `int[,]` arrays with a 3-row `stackalloc` Damerau-Levenshtein buffer + `O(1)` `FrozenSet` exact-match short-circuiting (cutting typo suggestion allocations from ~21 KB to 40 B and full cached validation allocations from ~18 KB to 432 B).
- Separated fast offline unit tests (`dotnet test --filter "Category!=Integration"`) from live DNS tests tagged with `[Trait("Category", "Integration")]`.

---

## [2.1.1] - 2026-11-30

### Fixed
- **Isolated DI Cache**: `AddEmailDomainValidator()` now gives `EmailDomainValidatorService` its own dedicated bounded `MemoryCache` honoring `CacheSizeLimit` instead of sharing the application's global `IMemoryCache`.
- **`HttpClient` Lifecycle**: Injected `IHttpClientFactory` into the singleton service rather than capturing a single `HttpClient` instance.
- **Option List Normalization**: Normalized `BlockedDomains` and `AllowedDomains` into case-insensitive `FrozenSet<string>`s and normalized `BlockedTlds` with a leading `.` so `"top"` no longer falsely matches domains like `laptop.com`.
- **`[ValidateEmailDomain]` Alignment**: The DataAnnotation attribute now enforces custom `BlockedDomains`, `AllowedDomains`, and `BlockedTlds` configured on the DI-registered validator.
- **Resource Disposal**: `EmailDomainValidatorService` now implements `IDisposable`, disposing internally created cache and HTTP client instances cleanly.
- **Configured Blocklist URL Overload**: Wired `EmailValidatorOptions.BlocklistUpdateUrl` into a parameterless `UpdateBlocklistAsync(CancellationToken)` overload.

### Security
- **SSRF Redirect Hardening**: Disabled automatic HTTP redirects and added per-hop redirect validation (up to 5 hops) plus post-response URI validation.
- **Expanded Restricted IP Filtering**: Blocked IPv6 Unique Local Addresses (`fc00::/7`), `::`, multicast, CGNAT (`100.64.0.0/10`), and reserved/multicast IPv4 ranges.
- **Strict Byte Streaming Cap**: Enforced `MaxBlocklistSizeBytes` on raw network stream bytes via `BoundedReadStream` to protect against UTF-8 multi-byte amplification and single-line memory bombs.

### Changed
- Enabled `<IsAotCompatible>true</IsAotCompatible>`, `<IsTrimmable>true</IsTrimmable>`, Source Link metadata, `MIT` license expression, and `.snupkg` symbol packaging.
- Switched NuGet publishing workflow to **OIDC Trusted Publishing** (`NuGet/login@v1`).
- Updated embedded disposable blocklist to **10,400+ domains** via weekly GitHub Actions automation.

---

## [2.1.0] - 2026-09-28

### Added
- **Domain Typo Detection (`TypoDetector`)**: Damerau-Levenshtein distance matching across 50+ popular email providers, exposed via `SuggestDomainCorrection` and `ValidationResult.SuggestedEmail` / `SuggestedDomain`.
- **ASP.NET Core `[ValidateEmailDomain]` DataAnnotation**: Declarative validation attribute with automatic DI resolution and static fallback.
- **B2B Corporate Email Enforcement**: Added `IsFreeWebmail`, `IsRoleBasedEmail`, `AllowFreeWebmail`, and `AllowRoleBasedEmails`.
- **Custom Whitelists, Blacklists & TLD Filtering**: Added `AllowedDomains`, `BlockedDomains`, and `BlockedTlds` options and corresponding `ValidationFailureReason` enum values.
- **High-Throughput Streaming Batch Validation**: Added `ValidateBatchAsync` returning `IAsyncEnumerable<ValidationResult>` using `System.Threading.Channels` and bounded concurrency.
- **Automated Weekly Blocklist Sync**: Added `.github/workflows/update-blocklist.yml` to automatically sync upstream disposable domains and open PRs.

### Changed
- Expanded embedded disposable blocklist from 5,413 to 9,185 domains.
- Converted `README.md` header and badges to pure CommonMark for clean rendering on NuGet.org and GitHub.

---

## [2.0.0] - 2026-09-28

### Added
- Multi-targeting for **.NET 8.0 (LTS)** and **.NET 10.0**.
- Dependency Injection support (`IEmailDomainValidator`, `EmailDomainValidatorService`, `AddEmailDomainValidator`).
- Async API (`ValidateEmailAsync`, `ValidateEmailWithResultAsync`, `HasValidMxRecordsAsync`, `UpdateBlocklistAsync`).
- Rich `ValidationResult` with `ValidationFailureReason` and implicit `bool` conversion.
- Subdomain evasion protection (`BlockDisposableSubdomains`), RFC 7505 Null MX support (`RejectNullMx`), and RFC 5321 A/AAAA fallback (`AllowAddressRecordFallback`).

### Security
- Added SSRF protection (HTTPS enforcement and loopback/private/cloud-metadata IP blocking) for remote blocklist updates.
- Added bounded `MemoryCache` size limits (`CacheSizeLimit`), DNS timeouts (`DnsTimeout`), ReDoS regex timeouts, and download size limits (`MaxBlocklistSizeBytes`).

### Changed
- Renamed static class from `EmailDomainValidator` to `EmailValidator` to avoid namespace collision.
- Migrated disposable blocklist storage to .NET 8+ `FrozenSet<string>` and regex matching to source-generated `[GeneratedRegex]`.

---

## [1.0.0] - Initial Release

### Added
- Basic email syntax validation, embedded disposable email blocklist, and synchronous DNS MX lookup.
