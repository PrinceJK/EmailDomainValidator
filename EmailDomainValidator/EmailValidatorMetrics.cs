using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace EmailDomainValidator
{
    /// <summary>
    /// Built-in <see cref="System.Diagnostics.Metrics.Meter"/> instrumentation for OpenTelemetry,
    /// Prometheus, and Application Insights monitoring with zero external dependencies.
    /// Register with <c>.AddMeter(EmailValidatorMetrics.MeterName)</c>.
    /// </summary>
    public static class EmailValidatorMetrics
    {
        /// <summary>The meter name to subscribe to in OpenTelemetry or <see cref="MeterListener"/>.</summary>
        public const string MeterName = "EmailDomainValidator";

        private static readonly Meter Meter = new(MeterName, "2.2.0");

        private static readonly Counter<long> ValidationsCounter =
            Meter.CreateCounter<long>(
                "email_validator.validations",
                unit: "{validation}",
                description: "Total number of email validations performed.");

        private static readonly Counter<long> DnsCacheHitsCounter =
            Meter.CreateCounter<long>(
                "email_validator.dns.cache_hits",
                unit: "{hit}",
                description: "Total number of DNS MX cache hits.");

        private static readonly Counter<long> DnsLookupsCounter =
            Meter.CreateCounter<long>(
                "email_validator.dns.lookups",
                unit: "{lookup}",
                description: "Total number of live DNS MX lookups performed.");

        private static readonly Histogram<double> DnsLookupDurationHistogram =
            Meter.CreateHistogram<double>(
                "email_validator.dns.lookup_duration",
                unit: "ms",
                description: "Duration of live DNS MX lookups in milliseconds.");

        private static readonly Counter<long> BlocklistUpdatesCounter =
            Meter.CreateCounter<long>(
                "email_validator.blocklist.updates",
                unit: "{update}",
                description: "Total number of remote blocklist refresh attempts.");

        internal static void RecordValidation(ValidationResult result)
        {
            if (!ValidationsCounter.Enabled) return;

            var tags = new TagList
            {
                { "result", result.IsValid ? "valid" : "invalid" },
                { "reason", result.FailureReason.ToString() }
            };
            ValidationsCounter.Add(1, tags);
        }

        internal static void RecordDnsCacheHit(bool hasMx)
        {
            if (!DnsCacheHitsCounter.Enabled) return;

            DnsCacheHitsCounter.Add(1, new KeyValuePair<string, object?>("result", hasMx ? "valid" : "invalid"));
        }

        internal static void RecordDnsLookup(string status, double durationMs)
        {
            if (DnsLookupsCounter.Enabled)
            {
                DnsLookupsCounter.Add(1, new KeyValuePair<string, object?>("result", status));
            }

            if (DnsLookupDurationHistogram.Enabled)
            {
                DnsLookupDurationHistogram.Record(durationMs, new KeyValuePair<string, object?>("result", status));
            }
        }

        internal static void RecordBlocklistUpdate(bool success)
        {
            if (!BlocklistUpdatesCounter.Enabled) return;

            BlocklistUpdatesCounter.Add(1, new KeyValuePair<string, object?>("status", success ? "success" : "error"));
        }
    }
}
