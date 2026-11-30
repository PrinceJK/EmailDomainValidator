using Microsoft.Extensions.DependencyInjection;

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
                    httpClientFactory: sp.GetRequiredService<IHttpClientFactory>()));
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
    }
}
