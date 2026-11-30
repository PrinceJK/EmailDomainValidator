using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EmailDomainValidator
{
    public static class ServiceCollectionExtensions
    {
        internal const string HttpClientName = "EmailDomainValidator";

        /// <summary>
        /// Registers <see cref="IEmailDomainValidator"/> as a singleton using default options.
        /// </summary>
        public static IServiceCollection AddEmailDomainValidator(this IServiceCollection services)
            => services.AddEmailDomainValidator(new EmailValidatorOptions());

        /// <summary>
        /// Registers <see cref="IEmailDomainValidator"/> as a singleton with the supplied options.
        /// </summary>
        public static IServiceCollection AddEmailDomainValidator(
            this IServiceCollection services,
            EmailValidatorOptions options)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(options);

            services.AddHttpClient(HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    PooledConnectionLifetime = TimeSpan.FromMinutes(15)
                });

            services.AddSingleton(options);
            services.AddSingleton<IEmailDomainValidator>(sp =>
                new EmailDomainValidatorService(
                    options: sp.GetRequiredService<EmailValidatorOptions>(),
                    cache: null, // Dedicated bounded cache honoring options.CacheSizeLimit
                    dnsClient: sp.GetService<DnsClient.ILookupClient>(),
                    httpClientFactory: sp.GetRequiredService<IHttpClientFactory>(),
                    logger: sp.GetService<ILogger<EmailDomainValidatorService>>()));
            return services;
        }

        /// <summary>
        /// Registers <see cref="IEmailDomainValidator"/> as a singleton, configuring options via a delegate.
        /// </summary>
        public static IServiceCollection AddEmailDomainValidator(
            this IServiceCollection services,
            Action<EmailValidatorOptions> configure)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(configure);

            var options = new EmailValidatorOptions();
            configure(options);
            return services.AddEmailDomainValidator(options);
        }

        /// <summary>
        /// Registers a background <see cref="IHostedService"/> that automatically refreshes the in-memory
        /// disposable email blocklist on a schedule (defaults to <see cref="EmailValidatorOptions.BlocklistRefreshInterval"/>
        /// and <see cref="EmailValidatorOptions.BlocklistUpdateUrl"/> or <see cref="EmailValidatorOptions.DefaultBlocklistUrl"/>).
        /// </summary>
        public static IServiceCollection AddEmailDomainValidatorAutoRefresh(
            this IServiceCollection services,
            TimeSpan? refreshInterval = null,
            string? blocklistUrl = null,
            bool? refreshOnStartup = null)
        {
            ArgumentNullException.ThrowIfNull(services);

            if (refreshInterval.HasValue && refreshInterval.Value <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(refreshInterval), "Refresh interval must be greater than zero.");

            var existingOptionsDescriptor = services.LastOrDefault(d => d.ServiceType == typeof(EmailValidatorOptions));
            if (existingOptionsDescriptor?.ImplementationInstance is EmailValidatorOptions existingOptions)
            {
                if (refreshInterval.HasValue)
                    existingOptions.BlocklistRefreshInterval = refreshInterval.Value;
                if (!string.IsNullOrWhiteSpace(blocklistUrl))
                    existingOptions.BlocklistUpdateUrl = blocklistUrl;
                if (refreshOnStartup.HasValue)
                    existingOptions.RefreshBlocklistOnStartup = refreshOnStartup.Value;
            }
            else if (!services.Any(d => d.ServiceType == typeof(IEmailDomainValidator)))
            {
                var options = new EmailValidatorOptions();
                if (refreshInterval.HasValue)
                    options.BlocklistRefreshInterval = refreshInterval.Value;
                if (!string.IsNullOrWhiteSpace(blocklistUrl))
                    options.BlocklistUpdateUrl = blocklistUrl;
                if (refreshOnStartup.HasValue)
                    options.RefreshBlocklistOnStartup = refreshOnStartup.Value;

                services.AddEmailDomainValidator(options);
            }

            services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, BlocklistRefreshBackgroundService>());
            return services;
        }
    }
}
