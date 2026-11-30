using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EmailDomainValidator
{
    /// <summary>
    /// Background hosted service that periodically refreshes the in-memory disposable email blocklist
    /// without requiring application restarts or NuGet package redeployments.
    /// </summary>
    internal sealed partial class BlocklistRefreshBackgroundService : BackgroundService
    {
        private readonly IEmailDomainValidator _validator;
        private readonly EmailValidatorOptions _options;
        private readonly ILogger<BlocklistRefreshBackgroundService>? _logger;

        public BlocklistRefreshBackgroundService(
            IEmailDomainValidator validator,
            EmailValidatorOptions options,
            ILogger<BlocklistRefreshBackgroundService>? logger = null)
        {
            _validator = validator;
            _options = options;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var url = string.IsNullOrWhiteSpace(_options.BlocklistUpdateUrl)
                ? EmailValidatorOptions.DefaultBlocklistUrl
                : _options.BlocklistUpdateUrl;

            var interval = _options.BlocklistRefreshInterval > TimeSpan.Zero
                ? _options.BlocklistRefreshInterval
                : TimeSpan.FromDays(1);

            if (_options.RefreshBlocklistOnStartup)
            {
                await TryRefreshAsync(url, stoppingToken);
            }

            using var timer = new PeriodicTimer(interval);

            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
                    await TryRefreshAsync(url, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Graceful shutdown
            }
        }

        private async Task TryRefreshAsync(string url, CancellationToken cancellationToken)
        {
            try
            {
                await _validator.UpdateBlocklistAsync(url, cancellationToken);
                if (_logger != null)
                    LogRefreshSucceeded(_logger, url);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (_logger != null)
                    LogRefreshFailed(_logger, url, ex);
            }
        }

        [LoggerMessage(
            EventId = 2001,
            Level = LogLevel.Information,
            Message = "Disposable email blocklist automatically refreshed from {BlocklistUrl}.")]
        private static partial void LogRefreshSucceeded(ILogger logger, string blocklistUrl);

        [LoggerMessage(
            EventId = 2002,
            Level = LogLevel.Warning,
            Message = "Failed to automatically refresh disposable email blocklist from {BlocklistUrl}. Keeping existing blocklist.")]
        private static partial void LogRefreshFailed(ILogger logger, string blocklistUrl, Exception exception);
    }
}
