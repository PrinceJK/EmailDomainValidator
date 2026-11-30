using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using EmailDomainValidator;
using Microsoft.Extensions.Caching.Memory;

BenchmarkSwitcher.FromAssembly(typeof(EmailValidatorBenchmarks).Assembly).Run(args);

[MemoryDiagnoser]
public class EmailValidatorBenchmarks
{
    private EmailDomainValidatorService _service = null!;

    [GlobalSetup]
    public void Setup()
    {
        var cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 10_000 });
        cache.Set("mx:acme-corp.com", true, new MemoryCacheEntryOptions { Size = 1 });

        _service = new EmailDomainValidatorService(
            options: new EmailValidatorOptions { EnableTypoSuggestions = true },
            cache: cache);
    }

    [GlobalCleanup]
    public void Cleanup() => _service.Dispose();

    [Benchmark(Description = "IsValidFormat (valid)")]
    public bool IsValidFormat_Valid() => _service.IsValidFormat("john.doe+tag@acme-corp.com");

    [Benchmark(Description = "IsValidFormat (invalid)")]
    public bool IsValidFormat_Invalid() => _service.IsValidFormat("not-a-valid-email@@domain");

    [Benchmark(Description = "IsDisposableEmail (clean domain)")]
    public bool IsDisposableEmail_Clean() => _service.IsDisposableEmail("john.doe@acme-corp.com");

    [Benchmark(Description = "IsDisposableEmail (disposable hit)")]
    public bool IsDisposableEmail_Hit() => _service.IsDisposableEmail("spammer@mailinator.com");

    [Benchmark(Description = "IsDisposableEmail (subdomain hit)")]
    public bool IsDisposableEmail_SubdomainHit() => _service.IsDisposableEmail("spammer@sub.mailinator.com");

    [Benchmark(Description = "IsFreeWebmail")]
    public bool IsFreeWebmail() => _service.IsFreeWebmail("user@gmail.com");

    [Benchmark(Description = "IsRoleBasedEmail")]
    public bool IsRoleBasedEmail() => _service.IsRoleBasedEmail("support+urgent@acme-corp.com");

    [Benchmark(Description = "NormalizeEmail (Gmail alias)")]
    public string NormalizeEmail_Gmail() => _service.NormalizeEmail("J.o.h.n+trial2@googlemail.com");

    [Benchmark(Description = "SuggestDomainCorrection (typo)")]
    public string? SuggestDomainCorrection_Typo() => _service.SuggestDomainCorrection("alex@gamil.com");

    [Benchmark(Description = "ValidateEmailWithResult (cached MX)")]
    public ValidationResult ValidateEmailWithResult_CachedMx() => _service.ValidateEmailWithResult("john.doe@acme-corp.com");
}
