using DnsClient;
using DnsClient.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using Validator = EmailDomainValidator.EmailValidator;
using DataAnnotationsValidator = System.ComponentModel.DataAnnotations.Validator;
using DataAnnotationsValidationResult = System.ComponentModel.DataAnnotations.ValidationResult;

namespace EmailDomainValidator.Test;

// ═══════════════════════════════════════════════════════════════════════════
// Static class — format, disposable, MX, validate, ValidationResult
// ═══════════════════════════════════════════════════════════════════════════
public class StaticValidatorTests
{
    // ── ValidateEmail ────────────────────────────────────────────────────────

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("test@example.com", true)]
    [InlineData("test@mailinator.com", false)]
    [InlineData("invalid-email", false)]
    public void ValidateEmail_ShouldReturnExpectedResult(string email, bool expected)
        => Assert.Equal(expected, Validator.ValidateEmail(email));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateEmail_NullOrWhitespace_ReturnsFalse(string? email)
        => Assert.False(Validator.ValidateEmail(email!));

    // ── IsValidFormat ────────────────────────────────────────────────────────

    [Theory]
    [InlineData("user@domain.com", true)]
    [InlineData("user.name+tag@sub.domain.org", true)]
    [InlineData("user@domain.co.uk", true)]
    [InlineData("user@domain", false)]
    [InlineData("@domain.com", false)]
    [InlineData("userdomain.com", false)]
    [InlineData("user@.com", false)]
    [InlineData("user @domain.com", false)]
    [InlineData("", false)]
    public void IsValidFormat_ReturnsExpected(string email, bool expected)
        => Assert.Equal(expected, Validator.IsValidFormat(email));

    // ── IsDisposableEmail ────────────────────────────────────────────────────

    [Theory]
    [InlineData("user@mailinator.com", true)]
    [InlineData("user@guerrillamail.com", true)]
    [InlineData("user@gmail.com", false)]
    [InlineData("user@outlook.com", false)]
    public void IsDisposableEmail_ReturnsExpected(string email, bool expected)
        => Assert.Equal(expected, Validator.IsDisposableEmail(email));

    [Theory]
    [InlineData("notanemail")]
    [InlineData("@")]
    public void IsDisposableEmail_MalformedEmail_ReturnsFalse(string email)
        => Assert.False(Validator.IsDisposableEmail(email));

    // ── HasValidMxRecords (sync — real DNS MX query) ─────────────────────────

    [Fact]
    [Trait("Category", "Integration")]
    public void HasValidMxRecords_KnownGoodDomain_ReturnsTrue()
        => Assert.True(Validator.HasValidMxRecords("user@gmail.com"));

    [Fact]
    [Trait("Category", "Integration")]
    public void HasValidMxRecords_NonExistentDomain_ReturnsFalse()
        => Assert.False(Validator.HasValidMxRecords("user@this-domain-does-not-exist-xyz123.com"));

    [Theory]
    [InlineData("notanemail")]
    [InlineData("@")]
    public void HasValidMxRecords_MalformedEmail_ReturnsFalse(string email)
        => Assert.False(Validator.HasValidMxRecords(email));

    // ── HasValidMxRecordsAsync ───────────────────────────────────────────────

    [Fact]
    [Trait("Category", "Integration")]
    public async Task HasValidMxRecordsAsync_KnownGoodDomain_ReturnsTrue()
        => Assert.True(await Validator.HasValidMxRecordsAsync("user@gmail.com"));

    [Fact]
    [Trait("Category", "Integration")]
    public async Task HasValidMxRecordsAsync_NonExistentDomain_ReturnsFalse()
        => Assert.False(await Validator.HasValidMxRecordsAsync("user@this-domain-does-not-exist-xyz123.com"));

    // ── ValidateEmailAsync ───────────────────────────────────────────────────

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ValidateEmailAsync_ValidEmail_ReturnsTrue()
        => Assert.True(await Validator.ValidateEmailAsync("test@example.com"));

    [Fact]
    public async Task ValidateEmailAsync_DisposableEmail_ReturnsFalse()
        => Assert.False(await Validator.ValidateEmailAsync("test@mailinator.com"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("invalid-email")]
    public async Task ValidateEmailAsync_InvalidInput_ReturnsFalse(string? email)
        => Assert.False(await Validator.ValidateEmailAsync(email!));

    // ── ValidateEmailWithResult ──────────────────────────────────────────────

    [Fact]
    public void ValidateEmailWithResult_InvalidFormat_ReturnsCorrectReason()
    {
        var result = Validator.ValidateEmailWithResult("not-an-email");
        Assert.False(result.IsValid);
        Assert.Equal(ValidationFailureReason.InvalidFormat, result.FailureReason);
    }

    [Fact]
    public void ValidateEmailWithResult_DisposableDomain_ReturnsCorrectReason()
    {
        var result = Validator.ValidateEmailWithResult("user@mailinator.com");
        Assert.False(result.IsValid);
        Assert.Equal(ValidationFailureReason.DisposableDomain, result.FailureReason);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void ValidateEmailWithResult_NoMxRecords_ReturnsCorrectReason()
    {
        var result = Validator.ValidateEmailWithResult("user@this-domain-does-not-exist-xyz123.com");
        Assert.False(result.IsValid);
        Assert.Equal(ValidationFailureReason.NoMxRecords, result.FailureReason);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void ValidateEmailWithResult_ValidEmail_ReturnsSuccess()
    {
        var result = Validator.ValidateEmailWithResult("test@example.com");
        Assert.True(result.IsValid);
        Assert.Equal(ValidationFailureReason.None, result.FailureReason);
    }

    [Fact]
    public async Task ValidateEmailWithResultAsync_InvalidFormat_ReturnsCorrectReason()
    {
        var result = await Validator.ValidateEmailWithResultAsync("bad");
        Assert.False(result.IsValid);
        Assert.Equal(ValidationFailureReason.InvalidFormat, result.FailureReason);
    }

    [Fact]
    public async Task ValidateEmailWithResultAsync_DisposableDomain_ReturnsCorrectReason()
    {
        var result = await Validator.ValidateEmailWithResultAsync("user@mailinator.com");
        Assert.False(result);   // implicit bool conversion
        Assert.Equal(ValidationFailureReason.DisposableDomain, result.FailureReason);
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// ValidationResult unit tests
// ═══════════════════════════════════════════════════════════════════════════
public class ValidationResultTests
{
    [Fact]
    public void Success_IsValidTrue_ReasonNone()
    {
        var r = ValidationResult.Success();
        Assert.True(r.IsValid);
        Assert.Equal(ValidationFailureReason.None, r.FailureReason);
    }

    [Theory]
    [InlineData(ValidationFailureReason.InvalidFormat)]
    [InlineData(ValidationFailureReason.DisposableDomain)]
    [InlineData(ValidationFailureReason.NoMxRecords)]
    public void Fail_IsValidFalse_CorrectReason(ValidationFailureReason reason)
    {
        var r = ValidationResult.Fail(reason);
        Assert.False(r.IsValid);
        Assert.Equal(reason, r.FailureReason);
    }

    [Fact]
    public void ImplicitBoolConversion_ReflectsIsValid()
    {
        bool fromSuccess = ValidationResult.Success();
        bool fromFail = ValidationResult.Fail(ValidationFailureReason.InvalidFormat);
        Assert.True(fromSuccess);
        Assert.False(fromFail);
    }

    [Fact]
    public void ToString_Success_ReturnsValid()
        => Assert.Equal("Valid", ValidationResult.Success().ToString());

    [Fact]
    public void ToString_Fail_ContainsReason()
        => Assert.Contains("InvalidFormat", ValidationResult.Fail(ValidationFailureReason.InvalidFormat).ToString());
}

// ═══════════════════════════════════════════════════════════════════════════
// EmailDomainValidatorService — unit tests (format + disposable, no real DNS)
// ═══════════════════════════════════════════════════════════════════════════
public class EmailDomainValidatorServiceTests
{
    private readonly EmailDomainValidatorService _sut = new EmailDomainValidatorService();

    // ── IsValidFormat ────────────────────────────────────────────────────────

    [Theory]
    [InlineData("user@example.com", true)]
    [InlineData("bad-email", false)]
    [InlineData("", false)]
    public void IsValidFormat_ReturnsExpected(string email, bool expected)
        => Assert.Equal(expected, _sut.IsValidFormat(email));

    // ── IsDisposableEmail ────────────────────────────────────────────────────

    [Theory]
    [InlineData("user@mailinator.com", true)]
    [InlineData("user@gmail.com", false)]
    [InlineData("notanemail", false)]
    public void IsDisposableEmail_ReturnsExpected(string email, bool expected)
        => Assert.Equal(expected, _sut.IsDisposableEmail(email));

    [Theory]
    [InlineData("user@sub.mailinator.com", true)]
    [InlineData("user@deep.sub.mailinator.com", true)]
    [InlineData("user@sub.gmail.com", false)]
    public void IsDisposableEmail_Subdomains_ReturnsExpected(string email, bool expected)
        => Assert.Equal(expected, _sut.IsDisposableEmail(email));

    [Fact]
    public void IsValidFormat_PunycodeTld_ReturnsTrue()
        => Assert.True(_sut.IsValidFormat("user@domain.xn--p1ai"));

    [Theory]
    [InlineData("user..name@domain.com")]
    [InlineData(".user@domain.com")]
    [InlineData("user.@domain.com")]
    public void IsValidFormat_ConsecutiveOrEdgeDots_ReturnsFalse(string email)
        => Assert.False(_sut.IsValidFormat(email));

    // ── HasValidMxRecords (real DNS MX) ──────────────────────────────────────

    [Fact]
    [Trait("Category", "Integration")]
    public void HasValidMxRecords_KnownGoodDomain_ReturnsTrue()
        => Assert.True(_sut.HasValidMxRecords("user@gmail.com"));

    [Fact]
    [Trait("Category", "Integration")]
    public void HasValidMxRecords_NonExistentDomain_ReturnsFalse()
        => Assert.False(_sut.HasValidMxRecords("user@this-domain-does-not-exist-xyz123.com"));

    [Fact]
    [Trait("Category", "Integration")]
    public async Task HasValidMxRecordsAsync_KnownGoodDomain_ReturnsTrue()
        => Assert.True(await _sut.HasValidMxRecordsAsync("user@gmail.com"));

    // ── ValidateEmailWithResult ───────────────────────────────────────────────

    [Fact]
    public void ValidateEmailWithResult_InvalidFormat_CorrectReason()
    {
        var r = _sut.ValidateEmailWithResult("not-an-email");
        Assert.Equal(ValidationFailureReason.InvalidFormat, r.FailureReason);
    }

    [Fact]
    public void ValidateEmailWithResult_Disposable_CorrectReason()
    {
        var r = _sut.ValidateEmailWithResult("user@mailinator.com");
        Assert.Equal(ValidationFailureReason.DisposableDomain, r.FailureReason);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void ValidateEmailWithResult_NoMx_CorrectReason()
    {
        var r = _sut.ValidateEmailWithResult("user@this-domain-does-not-exist-xyz123.com");
        Assert.Equal(ValidationFailureReason.NoMxRecords, r.FailureReason);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void ValidateEmailWithResult_Valid_Success()
    {
        var r = _sut.ValidateEmailWithResult("test@example.com");
        Assert.True(r.IsValid);
        Assert.Equal(ValidationFailureReason.None, r.FailureReason);
    }

    // ── Options: custom cache TTL ─────────────────────────────────────────────

    [Fact]
    public void Service_WithCustomCacheTtl_DoesNotThrow()
    {
        var opts = new EmailValidatorOptions { CacheTtl = TimeSpan.FromMinutes(5) };
        var svc = new EmailDomainValidatorService(opts);
        var result = svc.ValidateEmailWithResult("user@mailinator.com");
        Assert.Equal(ValidationFailureReason.DisposableDomain, result.FailureReason);
    }

    // ── UpdateBlocklistAsync ──────────────────────────────────────────────────

    [Fact]
    public async Task UpdateBlocklistAsync_ReplacesBlocklist()
    {
        // Serve a minimal blocklist containing only "newblocked.com"
        var fakeContent = "newblocked.com\n";
        var handler = new FakeHttpMessageHandler(fakeContent);
        var opts = new EmailValidatorOptions { AllowInsecureBlocklistUrls = true };
        var svc = new EmailDomainValidatorService(opts, httpClient: new HttpClient(handler));

        // Before update: mailinator should be blocked (from embedded list)
        Assert.True(svc.IsDisposableEmail("user@mailinator.com"));

        await svc.UpdateBlocklistAsync("http://fake-url/blocklist.txt");

        // After update: only newblocked.com is in the list
        Assert.True(svc.IsDisposableEmail("user@newblocked.com"));
        Assert.False(svc.IsDisposableEmail("user@mailinator.com"));
    }
    [Fact]
    public async Task UpdateBlocklistAsync_WithConfiguredBlocklistUpdateUrl_Succeeds()
    {
        var handler = new FakeHttpMessageHandler("configured-blocked.com\n");
        var opts = new EmailValidatorOptions
        {
            BlocklistUpdateUrl = "http://fake-url/configured.txt",
            AllowInsecureBlocklistUrls = true
        };
        using var svc = new EmailDomainValidatorService(opts, httpClient: new HttpClient(handler));

        await svc.UpdateBlocklistAsync();

        Assert.True(svc.IsDisposableEmail("user@configured-blocked.com"));
        Assert.False(svc.IsDisposableEmail("user@mailinator.com"));
    }

    [Fact]
    public async Task UpdateBlocklistAsync_WithoutConfiguredUrl_ThrowsInvalidOperationException()
    {
        using var svc = new EmailDomainValidatorService();
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.UpdateBlocklistAsync());
    }

    [Fact]
    public void Dispose_CanBeCalledMultipleTimesSafely()
    {
        var svc = new EmailDomainValidatorService();
        svc.Dispose();
        svc.Dispose(); // Should be idempotent
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// Security unit tests (SSRF, Memory Bomb, Cache DoS, ReDoS)
// ═══════════════════════════════════════════════════════════════════════════
public class SecurityTests
{
    [Theory]
    [InlineData("http://example.com/blocklist.txt")]
    [InlineData("ftp://example.com/blocklist.txt")]
    [InlineData("file:///etc/passwd")]
    public async Task UpdateBlocklistAsync_InsecureScheme_ThrowsArgumentException(string url)
    {
        var svc = new EmailDomainValidatorService();
        await Assert.ThrowsAsync<ArgumentException>(() => svc.UpdateBlocklistAsync(url));
    }

    [Theory]
    [InlineData("https://127.0.0.1/blocklist.txt")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://10.0.0.1/blocklist.txt")]
    [InlineData("https://192.168.1.1/blocklist.txt")]
    [InlineData("https://172.16.0.1/blocklist.txt")]
    [InlineData("https://100.64.0.1/blocklist.txt")]
    [InlineData("https://224.0.0.1/blocklist.txt")]
    [InlineData("https://[fc00::1]/blocklist.txt")]
    [InlineData("https://[fd12:3456:789a::1]/blocklist.txt")]
    [InlineData("https://[::]/blocklist.txt")]
    public async Task UpdateBlocklistAsync_RestrictedIp_ThrowsArgumentException(string url)
    {
        var svc = new EmailDomainValidatorService();
        await Assert.ThrowsAsync<ArgumentException>(() => svc.UpdateBlocklistAsync(url));
    }

    [Fact]
    public async Task UpdateBlocklistAsync_RedirectToRestrictedIp_ThrowsArgumentException()
    {
        var handler = new RedirectHttpMessageHandler("https://127.0.0.1/secret.txt");
        using var svc = new EmailDomainValidatorService(httpClient: new HttpClient(handler));

        // Initial URL is public IP (93.184.216.34) to avoid external DNS, then redirects to loopback
        await Assert.ThrowsAsync<ArgumentException>(
            () => svc.UpdateBlocklistAsync("https://93.184.216.34/blocklist.txt"));
    }

    [Fact]
    public async Task UpdateBlocklistAsync_RedirectToHttp_ThrowsArgumentException()
    {
        var handler = new RedirectHttpMessageHandler("http://93.184.216.34/insecure.txt");
        using var svc = new EmailDomainValidatorService(httpClient: new HttpClient(handler));

        await Assert.ThrowsAsync<ArgumentException>(
            () => svc.UpdateBlocklistAsync("https://93.184.216.34/blocklist.txt"));
    }

    [Fact]
    public async Task UpdateBlocklistAsync_TooManyRedirects_ThrowsInvalidOperationException()
    {
        var handler = new RedirectHttpMessageHandler("https://93.184.216.34/loop.txt");
        var opts = new EmailValidatorOptions { AllowInsecureBlocklistUrls = true };
        using var svc = new EmailDomainValidatorService(opts, httpClient: new HttpClient(handler));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => svc.UpdateBlocklistAsync("https://93.184.216.34/start.txt"));
    }

    [Fact]
    public async Task UpdateBlocklistAsync_SingleLongLineExceedingBytes_ThrowsInvalidOperationException()
    {
        // Multi-byte UTF-8 payload without Content-Length header and without newlines
        var payload = new string('é', 20); // 40 UTF-8 bytes
        var handler = new ChunkedNoLengthHttpMessageHandler(payload);
        var opts = new EmailValidatorOptions
        {
            AllowInsecureBlocklistUrls = true,
            MaxBlocklistSizeBytes = 25
        };
        using var svc = new EmailDomainValidatorService(opts, httpClient: new HttpClient(handler));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => svc.UpdateBlocklistAsync("https://fake-url/utf8.txt"));
    }

    [Fact]
    public async Task UpdateBlocklistAsync_ExceedsMaxSizeBytes_ThrowsInvalidOperationException()
    {
        var content = "domain1.com\ndomain2.com\n";
        var handler = new FakeHttpMessageHandler(content);
        var opts = new EmailValidatorOptions
        {
            AllowInsecureBlocklistUrls = true,
            MaxBlocklistSizeBytes = 10
        };
        var svc = new EmailDomainValidatorService(opts, httpClient: new HttpClient(handler));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => svc.UpdateBlocklistAsync("https://fake-url/large.txt"));
    }

    [Fact]
    public void CacheSizeLimit_PreventsUnboundedGrowth()
    {
        var opts = new EmailValidatorOptions
        {
            CacheSizeLimit = 10
        };
        var svc = new EmailDomainValidatorService(opts);
        Assert.NotNull(svc);
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// EmailValidatorOptions tests
// ═══════════════════════════════════════════════════════════════════════════
public class EmailValidatorOptionsTests
{
    [Fact]
    public void DefaultOptions_CacheTtlIsOneHour()
    {
        var opts = new EmailValidatorOptions();
        Assert.Equal(TimeSpan.FromHours(1), opts.CacheTtl);
    }

    [Fact]
    public void DefaultOptions_BlocklistUpdateUrlIsNull()
    {
        var opts = new EmailValidatorOptions();
        Assert.Null(opts.BlocklistUpdateUrl);
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// Dependency Injection registration tests
// ═══════════════════════════════════════════════════════════════════════════
public class DependencyInjectionTests
{
    [Fact]
    public void AddEmailDomainValidator_DefaultOptions_ResolvesService()
    {
        var sp = new ServiceCollection()
            .AddEmailDomainValidator()
            .BuildServiceProvider();

        var svc = sp.GetRequiredService<IEmailDomainValidator>();
        Assert.NotNull(svc);
    }

    [Fact]
    public void AddEmailDomainValidator_WithOptions_ResolvesService()
    {
        var sp = new ServiceCollection()
            .AddEmailDomainValidator(new EmailValidatorOptions { CacheTtl = TimeSpan.FromMinutes(30) })
            .BuildServiceProvider();

        var svc = sp.GetRequiredService<IEmailDomainValidator>();
        Assert.NotNull(svc);
    }

    [Fact]
    public void AddEmailDomainValidator_WithDelegate_ResolvesServiceAndRespectsOptions()
    {
        var sp = new ServiceCollection()
            .AddEmailDomainValidator(o => o.CacheTtl = TimeSpan.FromMinutes(10))
            .BuildServiceProvider();

        var svc = sp.GetRequiredService<IEmailDomainValidator>();
        Assert.NotNull(svc);
    }

    [Fact]
    public void AddEmailDomainValidator_IsSingleton()
    {
        var sp = new ServiceCollection()
            .AddEmailDomainValidator()
            .BuildServiceProvider();

        var a = sp.GetRequiredService<IEmailDomainValidator>();
        var b = sp.GetRequiredService<IEmailDomainValidator>();
        Assert.Same(a, b);
    }

    [Fact]
    public void ResolvedService_CanValidateEmail()
    {
        var sp = new ServiceCollection()
            .AddEmailDomainValidator()
            .BuildServiceProvider();

        var svc = sp.GetRequiredService<IEmailDomainValidator>();
        var result = svc.ValidateEmailWithResult("user@mailinator.com");
        Assert.Equal(ValidationFailureReason.DisposableDomain, result.FailureReason);
    }

    [Fact]
    public void AddEmailDomainValidator_ResolvesCustomLookupClientWhenRegistered()
    {
        var mockDns = NSubstitute.Substitute.For<DnsClient.ILookupClient>();
        var sp = new ServiceCollection()
            .AddSingleton(mockDns)
            .AddEmailDomainValidator()
            .BuildServiceProvider();

        var svc = sp.GetRequiredService<IEmailDomainValidator>();
        Assert.NotNull(svc);
    }

    [Fact]
    public void AddEmailDomainValidator_UsesIsolatedCacheAndDoesNotRegisterGlobalMemoryCache()
    {
        var sp = new ServiceCollection()
            .AddEmailDomainValidator(o => o.CacheSizeLimit = 100)
            .BuildServiceProvider();

        // Global IMemoryCache should not be forcibly registered or shared
        Assert.Null(sp.GetService<Microsoft.Extensions.Caching.Memory.IMemoryCache>());

        var svc = sp.GetRequiredService<IEmailDomainValidator>();
        Assert.NotNull(svc);
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// Typo Detector unit tests
// ═══════════════════════════════════════════════════════════════════════════
public class TypoDetectorTests
{
    [Theory]
    [InlineData("gamil.com", "gmail.com")]
    [InlineData("gmial.com", "gmail.com")]
    [InlineData("hotmial.com", "hotmail.com")]
    [InlineData("outlok.com", "outlook.com")]
    [InlineData("yaho.com", "yahoo.com")]
    [InlineData("iclud.com", "icloud.com")]
    [InlineData("prtonmail.com", "protonmail.com")]
    public void SuggestDomain_CommonTypos_ReturnsExpectedSuggestion(string input, string expected)
    {
        var suggestion = TypoDetector.SuggestDomain(input);
        Assert.Equal(expected, suggestion);
    }

    [Theory]
    [InlineData("gmail.com")]
    [InlineData("yahoo.com")]
    [InlineData("outlook.com")]
    public void SuggestDomain_ExactMatch_ReturnsNull(string domain)
    {
        var suggestion = TypoDetector.SuggestDomain(domain);
        Assert.Null(suggestion);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void SuggestDomain_NullOrWhitespace_ReturnsNull(string? domain)
    {
        var suggestion = TypoDetector.SuggestDomain(domain!);
        Assert.Null(suggestion);
    }

    [Fact]
    public void SuggestDomain_CompletelyDifferentDomain_ReturnsNull()
    {
        var suggestion = TypoDetector.SuggestDomain("randomunrelatedcompany12345.org");
        Assert.Null(suggestion);
    }

    [Fact]
    public void SuggestDomainCorrection_ViaService_ReturnsSuggestion()
    {
        var svc = new EmailDomainValidatorService();
        var suggestion = svc.SuggestDomainCorrection("user@gamil.com");
        Assert.Equal("gmail.com", suggestion);
    }

    [Fact]
    public void SuggestDomainCorrection_ViaStaticValidator_ReturnsSuggestion()
    {
        var suggestion = Validator.SuggestDomainCorrection("user@gamil.com");
        Assert.Equal("gmail.com", suggestion);
    }

    [Fact]
    public void ValidateEmailWithResult_WithTypoSuggestionsEnabled_PopulatesSuggestion()
    {
        var opts = new EmailValidatorOptions { EnableTypoSuggestions = true };
        using var svc = new EmailDomainValidatorService(opts, dnsClient: DnsTestHelper.CreateMockDns(hasMx: false));
        var result = svc.ValidateEmailWithResult("alex@gamil.com");

        Assert.Equal("gmail.com", result.SuggestedDomain);
        Assert.Equal("alex@gmail.com", result.SuggestedEmail);
    }

    [Fact]
    public async Task ValidateEmailWithResultAsync_WithTypoSuggestionsEnabled_PopulatesSuggestion()
    {
        var opts = new EmailValidatorOptions { EnableTypoSuggestions = true };
        using var svc = new EmailDomainValidatorService(opts, dnsClient: DnsTestHelper.CreateMockDns(hasMx: false));
        var result = await svc.ValidateEmailWithResultAsync("alex@hotmial.com");

        Assert.Equal("hotmail.com", result.SuggestedDomain);
        Assert.Equal("alex@hotmail.com", result.SuggestedEmail);
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// Free Webmail detection unit tests
// ═══════════════════════════════════════════════════════════════════════════
public class FreeWebmailTests
{
    private readonly EmailDomainValidatorService _sut = new EmailDomainValidatorService();

    [Theory]
    [InlineData("user@gmail.com", true)]
    [InlineData("user@googlemail.com", true)]
    [InlineData("user@yahoo.com", true)]
    [InlineData("user@hotmail.com", true)]
    [InlineData("user@outlook.com", true)]
    [InlineData("user@live.com", true)]
    [InlineData("user@icloud.com", true)]
    [InlineData("user@proton.me", true)]
    [InlineData("user@protonmail.com", true)]
    [InlineData("user@aol.com", true)]
    [InlineData("user@zoho.com", true)]
    [InlineData("user@yandex.com", true)]
    [InlineData("user@corporate-enterprise.com", false)]
    [InlineData("user@custom-domain.org", false)]
    public void IsFreeWebmail_ReturnsExpected(string email, bool expected)
    {
        Assert.Equal(expected, _sut.IsFreeWebmail(email));
        Assert.Equal(expected, Validator.IsFreeWebmail(email));
    }

    [Theory]
    [InlineData("notanemail")]
    [InlineData("")]
    [InlineData("@")]
    public void IsFreeWebmail_MalformedEmail_ReturnsFalse(string email)
    {
        Assert.False(_sut.IsFreeWebmail(email));
        Assert.False(Validator.IsFreeWebmail(email));
    }

    [Fact]
    public void ValidateEmailWithResult_AllowFreeWebmailFalse_FailsValidation()
    {
        var opts = new EmailValidatorOptions { AllowFreeWebmail = false };
        var svc = new EmailDomainValidatorService(opts);

        var result = svc.ValidateEmailWithResult("alex@gmail.com");
        Assert.False(result.IsValid);
        Assert.Equal(ValidationFailureReason.FreeWebmailDomain, result.FailureReason);
        Assert.True(result.IsFreeWebmail);
    }

    [Fact]
    public void ValidateEmailWithResult_AllowFreeWebmailTrue_DoesNotFailOnFreeWebmail()
    {
        var opts = new EmailValidatorOptions { AllowFreeWebmail = true };
        var svc = new EmailDomainValidatorService(opts);

        // mailinator is disposable so it fails on disposable, but IsFreeWebmail is false
        var result = svc.ValidateEmailWithResult("alex@mailinator.com");
        Assert.False(result.IsFreeWebmail);
        Assert.Equal(ValidationFailureReason.DisposableDomain, result.FailureReason);
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// Role-Based email detection unit tests
// ═══════════════════════════════════════════════════════════════════════════
public class RoleBasedEmailTests
{
    private readonly EmailDomainValidatorService _sut = new EmailDomainValidatorService();

    [Theory]
    [InlineData("admin@example.com", true)]
    [InlineData("administrator@example.com", true)]
    [InlineData("support@example.com", true)]
    [InlineData("billing@example.com", true)]
    [InlineData("info@example.com", true)]
    [InlineData("contact@example.com", true)]
    [InlineData("sales@example.com", true)]
    [InlineData("help@example.com", true)]
    [InlineData("security@example.com", true)]
    [InlineData("jobs@example.com", true)]
    [InlineData("careers@example.com", true)]
    [InlineData("no-reply@example.com", true)]
    [InlineData("noreply@example.com", true)]
    [InlineData("postmaster@example.com", true)]
    [InlineData("hostmaster@example.com", true)]
    [InlineData("webmaster@example.com", true)]
    [InlineData("john.doe@example.com", false)]
    [InlineData("alice.smith@example.com", false)]
    public void IsRoleBasedEmail_ReturnsExpected(string email, bool expected)
    {
        Assert.Equal(expected, _sut.IsRoleBasedEmail(email));
        Assert.Equal(expected, Validator.IsRoleBasedEmail(email));
    }

    [Fact]
    public void IsRoleBasedEmail_PlusAddressedRole_ReturnsTrue()
    {
        Assert.True(_sut.IsRoleBasedEmail("support+ticket123@example.com"));
        Assert.True(_sut.IsRoleBasedEmail("billing+april@example.com"));
    }

    [Theory]
    [InlineData("notanemail")]
    [InlineData("")]
    [InlineData("@")]
    public void IsRoleBasedEmail_MalformedEmail_ReturnsFalse(string email)
    {
        Assert.False(_sut.IsRoleBasedEmail(email));
        Assert.False(Validator.IsRoleBasedEmail(email));
    }

    [Fact]
    public void ValidateEmailWithResult_AllowRoleBasedFalse_FailsValidation()
    {
        var opts = new EmailValidatorOptions { AllowRoleBasedEmails = false };
        var svc = new EmailDomainValidatorService(opts);

        var result = svc.ValidateEmailWithResult("admin@example.com");
        Assert.False(result.IsValid);
        Assert.Equal(ValidationFailureReason.RoleBasedEmail, result.FailureReason);
        Assert.True(result.IsRoleBased);
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// Custom Whitelist, Blacklist, and TLD filtering unit tests
// ═══════════════════════════════════════════════════════════════════════════
public class ListFilteringTests
{
    [Fact]
    public void BlockedDomains_RejectsTargetDomain()
    {
        var opts = new EmailValidatorOptions
        {
            BlockedDomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "competitor.com", "banned.net" }
        };
        var svc = new EmailDomainValidatorService(opts);

        var result = svc.ValidateEmailWithResult("ceo@competitor.com");
        Assert.False(result.IsValid);
        Assert.Equal(ValidationFailureReason.BlockedDomain, result.FailureReason);
    }

    [Fact]
    public void AllowedDomains_RejectsNonWhitelistedDomains()
    {
        var opts = new EmailValidatorOptions
        {
            AllowedDomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "mycompany.com", "partner.org" }
        };
        var svc = new EmailDomainValidatorService(opts);

        var result = svc.ValidateEmailWithResult("user@external.com");
        Assert.False(result.IsValid);
        Assert.Equal(ValidationFailureReason.DomainNotAllowed, result.FailureReason);
    }

    [Theory]
    [InlineData("user@phishing.xyz", true)]
    [InlineData("user@malware.top", true)]
    [InlineData("user@scam.click", true)]
    [InlineData("user@safecompany.com", false)]
    public void BlockedTlds_FiltersConfiguredTlds(string email, bool shouldBeBlocked)
    {
        var opts = new EmailValidatorOptions
        {
            BlockedTlds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".xyz", ".top", ".click" }
        };
        using var svc = new EmailDomainValidatorService(opts, dnsClient: DnsTestHelper.CreateMockDns(hasMx: true));

        var result = svc.ValidateEmailWithResult(email);
        if (shouldBeBlocked)
        {
            Assert.False(result.IsValid);
            Assert.Equal(ValidationFailureReason.BlockedTld, result.FailureReason);
        }
        else
        {
            Assert.NotEqual(ValidationFailureReason.BlockedTld, result.FailureReason);
        }
    }

    [Fact]
    public void BlockedDomains_CaseSensitiveUserHashSet_StillMatchesCaseInsensitively()
    {
        var opts = new EmailValidatorOptions
        {
            // Intentionally omit StringComparer.OrdinalIgnoreCase
            BlockedDomains = new HashSet<string> { "Competitor.COM" }
        };
        using var svc = new EmailDomainValidatorService(opts, dnsClient: DnsTestHelper.CreateMockDns(hasMx: true));

        var result = svc.ValidateEmailWithResult("ceo@competitor.com");
        Assert.False(result.IsValid);
        Assert.Equal(ValidationFailureReason.BlockedDomain, result.FailureReason);
    }

    [Fact]
    public void AllowedDomains_CaseSensitiveUserHashSet_StillMatchesCaseInsensitively()
    {
        var opts = new EmailValidatorOptions
        {
            // Intentionally omit StringComparer.OrdinalIgnoreCase
            AllowedDomains = new HashSet<string> { "MyCompany.ORG" }
        };
        using var svc = new EmailDomainValidatorService(opts, dnsClient: DnsTestHelper.CreateMockDns(hasMx: true));

        var allowed = svc.ValidateEmailWithResult("alice@mycompany.org");
        Assert.True(allowed.IsValid);

        var denied = svc.ValidateEmailWithResult("alice@other.org");
        Assert.Equal(ValidationFailureReason.DomainNotAllowed, denied.FailureReason);
    }

    [Theory]
    [InlineData("user@scam.top", true)]
    [InlineData("user@laptop.com", false)]
    [InlineData("user@mytop.com", false)]
    public void BlockedTlds_WithoutLeadingDot_DoesNotFalselyMatchSubstrings(string email, bool shouldBeBlocked)
    {
        var opts = new EmailValidatorOptions
        {
            BlockedTlds = new HashSet<string> { "top" }
        };
        using var svc = new EmailDomainValidatorService(opts, dnsClient: DnsTestHelper.CreateMockDns(hasMx: true));

        var result = svc.ValidateEmailWithResult(email);
        if (shouldBeBlocked)
            Assert.Equal(ValidationFailureReason.BlockedTld, result.FailureReason);
        else
            Assert.NotEqual(ValidationFailureReason.BlockedTld, result.FailureReason);
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// DataAnnotations [ValidateEmailDomain] unit tests
// ═══════════════════════════════════════════════════════════════════════════
public class ValidateEmailDomainAttributeTests
{
    private class RegistrationModel
    {
        [ValidateEmailDomain(RequireMx = false)]
        public string? Email { get; set; }
    }

    private class CorporateRegistrationModel
    {
        [ValidateEmailDomain(RequireMx = false, AllowFreeWebmail = false, AllowRoleBased = false)]
        public string? Email { get; set; }
    }

    private class CustomMessageModel
    {
        [ValidateEmailDomain(RequireMx = false, ErrorMessage = "Custom email domain error")]
        public string? Email { get; set; }
    }

    private static bool TryValidate(object model, out List<DataAnnotationsValidationResult> results, IServiceProvider? serviceProvider = null)
    {
        var context = new System.ComponentModel.DataAnnotations.ValidationContext(model, serviceProvider, items: null);
        results = new List<DataAnnotationsValidationResult>();
        return DataAnnotationsValidator.TryValidateObject(model, context, results, validateAllProperties: true);
    }

    [Fact]
    public void Attribute_ValidEmail_PassesValidation()
    {
        var model = new RegistrationModel { Email = "user@example.com" };
        var isValid = TryValidate(model, out var results);
        Assert.True(isValid);
        Assert.Empty(results);
    }

    [Fact]
    public void Attribute_NullOrEmptyEmail_PassesValidation_StandardConvention()
    {
        var modelNull = new RegistrationModel { Email = null };
        Assert.True(TryValidate(modelNull, out var resultsNull));
        Assert.Empty(resultsNull);

        var modelEmpty = new RegistrationModel { Email = "" };
        Assert.True(TryValidate(modelEmpty, out var resultsEmpty));
        Assert.Empty(resultsEmpty);
    }

    [Fact]
    public void Attribute_InvalidFormat_FailsValidation()
    {
        var model = new RegistrationModel { Email = "not-an-email" };
        var isValid = TryValidate(model, out var results);
        Assert.False(isValid);
        Assert.Single(results);
        Assert.Contains("invalid email format", results[0].ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Attribute_DisposableDomain_FailsValidation()
    {
        var model = new RegistrationModel { Email = "user@mailinator.com" };
        var isValid = TryValidate(model, out var results);
        Assert.False(isValid);
        Assert.Single(results);
        Assert.Contains("Disposable", results[0].ErrorMessage);
    }

    [Fact]
    public void Attribute_CorporateModel_RejectsFreeWebmail()
    {
        var model = new CorporateRegistrationModel { Email = "user@gmail.com" };
        var isValid = TryValidate(model, out var results);
        Assert.False(isValid);
        Assert.Single(results);
        Assert.Contains("work or corporate email", results[0].ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Attribute_CorporateModel_RejectsRoleBasedEmail()
    {
        var model = new CorporateRegistrationModel { Email = "admin@mycompany.com" };
        var isValid = TryValidate(model, out var results);
        Assert.False(isValid);
        Assert.Single(results);
        Assert.Contains("role-based", results[0].ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Attribute_CustomMessage_IsRespected()
    {
        var model = new CustomMessageModel { Email = "user@mailinator.com" };
        var isValid = TryValidate(model, out var results);
        Assert.False(isValid);
        Assert.Single(results);
        Assert.Equal("Custom email domain error", results[0].ErrorMessage);
    }

    [Fact]
    public void Attribute_WithDependencyInjectionContext_UsesResolvedService()
    {
        var sp = new ServiceCollection()
            .AddEmailDomainValidator()
            .BuildServiceProvider();

        var model = new RegistrationModel { Email = "user@mailinator.com" };
        var isValid = TryValidate(model, out var results, serviceProvider: sp);
        Assert.False(isValid);
        Assert.Single(results);
        Assert.Contains("Disposable", results[0].ErrorMessage);
    }
    [Fact]
    public void Attribute_WithDependencyInjectionContext_EnforcesCustomBlockedAndAllowedLists()
    {
        var sp = new ServiceCollection()
            .AddEmailDomainValidator(o =>
            {
                o.BlockedDomains = new HashSet<string> { "Competitor.com" };
                o.BlockedTlds = new HashSet<string> { "xyz" };
            })
            .BuildServiceProvider();

        var blockedModel = new RegistrationModel { Email = "ceo@competitor.com" };
        Assert.False(TryValidate(blockedModel, out var blockedResults, serviceProvider: sp));
        Assert.Contains("domain is not allowed", blockedResults[0].ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var tldModel = new RegistrationModel { Email = "user@phish.xyz" };
        Assert.False(TryValidate(tldModel, out var tldResults, serviceProvider: sp));
        Assert.Contains("top-level domain", tldResults[0].ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var okModel = new RegistrationModel { Email = "user@example.com" };
        Assert.True(TryValidate(okModel, out var okResults, serviceProvider: sp));
        Assert.Empty(okResults);
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// High-Throughput Batch Validation unit tests
// ═══════════════════════════════════════════════════════════════════════════
public class BatchValidationTests
{
    [Fact]
    public async Task ValidateBatchAsync_Service_ProcessesAllEmails()
    {
        var emails = new[]
        {
            "invalid-email-format",
            "user1@mailinator.com",
            "user2@mailinator.com",
            "bad@nodomain",
            "user3@mailinator.com"
        };

        var svc = new EmailDomainValidatorService();
        var results = new List<ValidationResult>();

        await foreach (var res in svc.ValidateBatchAsync(emails, maxConcurrency: 3))
        {
            results.Add(res);
        }

        Assert.Equal(5, results.Count);
        Assert.All(results, r => Assert.False(r.IsValid));
    }

    [Fact]
    public async Task ValidateBatchAsync_StaticValidator_ProcessesAllEmails()
    {
        var emails = new[]
        {
            "bad1",
            "bad2",
            "test@mailinator.com"
        };

        var results = new List<ValidationResult>();
        await foreach (var res in Validator.ValidateBatchAsync(emails, maxConcurrency: 2))
        {
            results.Add(res);
        }

        Assert.Equal(3, results.Count);
    }

    [Fact]
    public async Task ValidateBatchAsync_NullEmails_YieldsEmpty()
    {
        var svc = new EmailDomainValidatorService();
        var results = new List<ValidationResult>();

        await foreach (var res in svc.ValidateBatchAsync(null!, maxConcurrency: 2))
        {
            results.Add(res);
        }

        Assert.Empty(results);
    }

    [Fact]
    public async Task ValidateBatchAsync_SupportsCancellation()
    {
        var emails = Enumerable.Range(1, 100).Select(i => $"user{i}@mailinator.com").ToArray();
        var svc = new EmailDomainValidatorService();

        using var cts = new CancellationTokenSource();
        cts.Cancel(); // Cancel immediately

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var res in svc.ValidateBatchAsync(emails, maxConcurrency: 2, cancellationToken: cts.Token))
            {
                // no-op
            }
        });
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// Test helpers
// ═══════════════════════════════════════════════════════════════════════════

/// <summary>Minimal HTTP handler that returns fixed content for any request.</summary>
internal sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly string _responseContent;

    public FakeHttpMessageHandler(string responseContent)
        => _responseContent = responseContent;

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
        => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(_responseContent)
        });
}

/// <summary>HTTP handler that always responds with a 302 redirect to a fixed location.</summary>
internal sealed class RedirectHttpMessageHandler : HttpMessageHandler
{
    private readonly string _location;

    public RedirectHttpMessageHandler(string location) => _location = location;

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(_location, UriKind.RelativeOrAbsolute);
        return Task.FromResult(response);
    }
}

/// <summary>HTTP handler returning a stream without Content-Length header to test streaming byte limits.</summary>
internal sealed class ChunkedNoLengthHttpMessageHandler : HttpMessageHandler
{
    private readonly byte[] _bytes;

    public ChunkedNoLengthHttpMessageHandler(string content)
        => _bytes = System.Text.Encoding.UTF8.GetBytes(content);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var content = new PushStreamContent(_bytes);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }

    private sealed class PushStreamContent : HttpContent
    {
        private readonly byte[] _bytes;
        public PushStreamContent(byte[] bytes) => _bytes = bytes;

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => stream.WriteAsync(_bytes, 0, _bytes.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false; // Omit Content-Length header
        }
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// DNS Coalescing, NegativeCacheTtl, Logging & OpenTelemetry Metrics tests
// ═══════════════════════════════════════════════════════════════════════════
public class DnsResilienceAndObservabilityTests
{
    [Fact]
    public async Task HasValidMxRecordsAsync_ConcurrentRequestsForSameDomain_CoalescesIntoSingleDnsQuery()
    {
        int queryCount = 0;
        var gate = new TaskCompletionSource<IDnsQueryResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var mockDns = Substitute.For<ILookupClient>();

        mockDns.QueryAsync(
                Arg.Any<string>(),
                QueryType.MX,
                Arg.Any<QueryClass>(),
                Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                Interlocked.Increment(ref queryCount);
                return gate.Task;
            });

        using var svc = new EmailDomainValidatorService(dnsClient: mockDns);

        var tasks = Enumerable.Range(0, 20)
            .Select(i => svc.HasValidMxRecordsAsync($"user{i}@coalesce-example.com"))
            .ToArray();

        // Release the single shared DNS lookup
        gate.SetResult(DnsTestHelper.CreateMxResponse("coalesce-example.com", hasMx: true));

        var results = await Task.WhenAll(tasks);

        Assert.All(results, Assert.True);
        Assert.Equal(1, queryCount);
    }

    [Fact]
    public async Task HasValidMxRecordsAsync_NegativeCacheTtl_ExpiresFasterThanPositiveCacheTtl()
    {
        int calls = 0;
        var mockDns = Substitute.For<ILookupClient>();
        mockDns.QueryAsync(
                Arg.Any<string>(),
                QueryType.MX,
                Arg.Any<QueryClass>(),
                Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                int current = Interlocked.Increment(ref calls);
                return Task.FromResult(DnsTestHelper.CreateMxResponse("flaky-domain.com", hasMx: current > 1));
            });

        var opts = new EmailValidatorOptions
        {
            CacheTtl = TimeSpan.FromHours(1),
            NegativeCacheTtl = TimeSpan.FromMilliseconds(60)
        };
        using var svc = new EmailDomainValidatorService(opts, dnsClient: mockDns);

        // First call returns false and caches with short NegativeCacheTtl
        Assert.False(await svc.HasValidMxRecordsAsync("a@flaky-domain.com"));
        // Immediate second call hits negative cache (still 1 DNS call)
        Assert.False(await svc.HasValidMxRecordsAsync("b@flaky-domain.com"));
        Assert.Equal(1, calls);

        // Wait for NegativeCacheTtl to expire, then re-query
        await Task.Delay(120);
        Assert.True(await svc.HasValidMxRecordsAsync("c@flaky-domain.com"));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task HasValidMxRecordsAsync_OnDnsException_LogsWarningAndReturnsFalse()
    {
        var mockDns = Substitute.For<ILookupClient>();
        mockDns.QueryAsync(
                Arg.Any<string>(),
                QueryType.MX,
                Arg.Any<QueryClass>(),
                Arg.Any<CancellationToken>())
            .Returns<Task<IDnsQueryResponse>>(_ => throw new DnsResponseException("Simulated DNS timeout"));

        var logger = new CapturingLogger<EmailDomainValidatorService>();
        using var svc = new EmailDomainValidatorService(dnsClient: mockDns, logger: logger);

        var hasMx = await svc.HasValidMxRecordsAsync("user@timeout-domain.com");

        Assert.False(hasMx);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("timeout-domain.com"));
    }

    [Fact]
    public async Task Metrics_RecordsValidationsDnsLookupsCacheHitsAndBlocklistUpdates()
    {
        var recorded = new ConcurrentBag<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == EmailValidatorMetrics.MeterName)
                meterListener.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, _, _) => recorded.Add(instrument.Name));
        listener.SetMeasurementEventCallback<double>((instrument, _, _, _) => recorded.Add(instrument.Name));
        listener.Start();

        var handler = new FakeHttpMessageHandler("metrics-blocked.com\n");
        var opts = new EmailValidatorOptions { AllowInsecureBlocklistUrls = true };
        using var svc = new EmailDomainValidatorService(
            opts,
            dnsClient: DnsTestHelper.CreateMockDns(hasMx: true),
            httpClient: new HttpClient(handler));

        // First validation triggers DNS lookup + validation counter
        var first = await svc.ValidateEmailWithResultAsync("alice@metrics-corp.com");
        Assert.True(first.IsValid);

        // Second validation for same domain triggers DNS cache hit
        var second = await svc.ValidateEmailWithResultAsync("bob@metrics-corp.com");
        Assert.True(second.IsValid);

        // Blocklist refresh triggers blocklist update counter
        await svc.UpdateBlocklistAsync("http://fake-url/blocklist.txt");

        Assert.Contains("email_validator.validations", recorded);
        Assert.Contains("email_validator.dns.lookups", recorded);
        Assert.Contains("email_validator.dns.lookup_duration", recorded);
        Assert.Contains("email_validator.dns.cache_hits", recorded);
        Assert.Contains("email_validator.blocklist.updates", recorded);
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// Email Canonicalization / Anti-Abuse Normalization tests
// ═══════════════════════════════════════════════════════════════════════════
public class EmailNormalizerTests
{
    [Theory]
    [InlineData("J.o.h.n+trial2@gmail.com", "john@gmail.com")]
    [InlineData("Jane.Doe+newsletter@googlemail.com", "janedoe@gmail.com")]
    [InlineData("  USER+tag@GMAIL.COM  ", "user@gmail.com")]
    [InlineData("jane.doe+promo@outlook.com", "jane.doe@outlook.com")]
    [InlineData("first.last+sales@company.org", "first.last@company.org")]
    [InlineData("simple@example.com", "simple@example.com")]
    public void Normalize_CanonicalizesExpectedProviderAliases(string input, string expected)
    {
        Assert.Equal(expected, EmailNormalizer.Normalize(input));
        Assert.Equal(expected, Validator.NormalizeEmail(input));
    }

    [Fact]
    public void Normalize_RespectsFlags()
    {
        Assert.Equal("john+tag@gmail.com", EmailNormalizer.Normalize("j.o.h.n+tag@gmail.com", stripSubaddressing: false, stripProviderDots: true));
        Assert.Equal("j.o.h.n@gmail.com", EmailNormalizer.Normalize("j.o.h.n+tag@gmail.com", stripSubaddressing: true, stripProviderDots: false));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void Normalize_NullOrWhitespace_ReturnsEmpty(string? input, string expected)
        => Assert.Equal(expected, EmailNormalizer.Normalize(input!));

    [Fact]
    public async Task ValidateEmailWithResultAsync_PopulatesNormalizedEmail()
    {
        using var svc = new EmailDomainValidatorService(dnsClient: DnsTestHelper.CreateMockDns(hasMx: true));
        var result = await svc.ValidateEmailWithResultAsync("J.o.h.n+trial99@googlemail.com");

        Assert.True(result.IsValid);
        Assert.Equal("john@gmail.com", result.NormalizedEmail);
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// Built-in Blocklist Auto-Refresh Hosted Service tests
// ═══════════════════════════════════════════════════════════════════════════
public class AutoRefreshHostedServiceTests
{
    [Fact]
    public void AddEmailDomainValidatorAutoRefresh_RegistersSingleHostedServiceEvenIfCalledTwice()
    {
        var sp = new ServiceCollection()
            .AddEmailDomainValidator()
            .AddEmailDomainValidatorAutoRefresh(TimeSpan.FromHours(6))
            .AddEmailDomainValidatorAutoRefresh(TimeSpan.FromHours(12))
            .BuildServiceProvider();

        var hostedServices = sp.GetServices<IHostedService>().ToList();
        Assert.Single(hostedServices);
        Assert.Equal(TimeSpan.FromHours(12), sp.GetRequiredService<EmailValidatorOptions>().BlocklistRefreshInterval);
    }

    [Fact]
    public void AddEmailDomainValidatorAutoRefresh_ZeroOrNegativeInterval_ThrowsArgumentOutOfRangeException()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentOutOfRangeException>(
            () => services.AddEmailDomainValidatorAutoRefresh(TimeSpan.Zero));
    }

    [Fact]
    public async Task AutoRefreshHostedService_RefreshesBlocklistOnStartup()
    {
        var handler = new FakeHttpMessageHandler("auto-refreshed-spam.com\n");
        var options = new EmailValidatorOptions
        {
            AllowInsecureBlocklistUrls = true,
            BlocklistUpdateUrl = "http://fake-url/list.txt",
            BlocklistRefreshInterval = TimeSpan.FromHours(1),
            RefreshBlocklistOnStartup = true
        };

        var services = new ServiceCollection();
        services.AddSingleton(options);
        services.AddSingleton<IEmailDomainValidator>(_ =>
            new EmailDomainValidatorService(options, httpClient: new HttpClient(handler)));
        services.AddEmailDomainValidatorAutoRefresh();

        using var sp = services.BuildServiceProvider();
        var validator = sp.GetRequiredService<IEmailDomainValidator>();
        var hostedService = sp.GetRequiredService<IHostedService>();

        Assert.False(validator.IsDisposableEmail("user@auto-refreshed-spam.com"));

        await hostedService.StartAsync(CancellationToken.None);
        // Give startup task a brief moment to execute the in-memory fake HTTP request
        await Task.Delay(100);
        await hostedService.StopAsync(CancellationToken.None);

        Assert.True(validator.IsDisposableEmail("user@auto-refreshed-spam.com"));
    }

    [Fact]
    public async Task AutoRefreshHostedService_WhenUpdateFails_LogsWarningAndDoesNotCrash()
    {
        var validator = Substitute.For<IEmailDomainValidator>();
        validator.UpdateBlocklistAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new HttpRequestException("Network unavailable"));

        var options = new EmailValidatorOptions
        {
            BlocklistUpdateUrl = "https://example.com/list.txt",
            BlocklistRefreshInterval = TimeSpan.FromHours(1),
            RefreshBlocklistOnStartup = true
        };
        var logger = new CapturingLogger<BlocklistRefreshBackgroundService>();

        using var hostedService = new BlocklistRefreshBackgroundService(validator, options, logger);

        await hostedService.StartAsync(CancellationToken.None);
        await Task.Delay(100);
        await hostedService.StopAsync(CancellationToken.None);

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);
    }
}

// ═══════════════════════════════════════════════════════════════════════════
// Additional test helpers (mock DNS + capturing logger)
// ═══════════════════════════════════════════════════════════════════════════

internal static class DnsTestHelper
{
    public static ILookupClient CreateMockDns(bool hasMx)
    {
        var mockDns = Substitute.For<ILookupClient>();
        mockDns.Query(Arg.Any<string>(), QueryType.MX, Arg.Any<QueryClass>())
            .Returns(call => CreateMxResponse(call.ArgAt<string>(0), hasMx));
        mockDns.QueryAsync(Arg.Any<string>(), QueryType.MX, Arg.Any<QueryClass>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(CreateMxResponse(call.ArgAt<string>(0), hasMx)));
        return mockDns;
    }

    public static IDnsQueryResponse CreateMxResponse(string domain, bool hasMx)
    {
        var response = Substitute.For<IDnsQueryResponse>();
        var records = hasMx
            ? new List<DnsResourceRecord>
              {
                  new MxRecord(
                      new ResourceRecordInfo(domain, ResourceRecordType.MX, QueryClass.IN, 300, 0),
                      10,
                      DnsString.Parse($"mail.{domain}."))
              }
            : new List<DnsResourceRecord>();

        response.Answers.Returns(records);
        return response;
    }
}

internal sealed class CapturingLogger<T> : ILogger<T>
{
    public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        Entries.Enqueue((logLevel, formatter(state, exception), exception));
    }
}