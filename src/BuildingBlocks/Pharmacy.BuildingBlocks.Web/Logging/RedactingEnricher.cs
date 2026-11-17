using Serilog.Core;
using Serilog.Events;

namespace Pharmacy.BuildingBlocks.Web.Logging;

/// <summary>Masks sensitive property values and redacts secrets inside string values of every log event.</summary>
public sealed class RedactingEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        foreach (var property in logEvent.Properties.ToList())
        {
            if (LogRedactor.IsSensitiveName(property.Key))
            {
                logEvent.AddOrUpdateProperty(new LogEventProperty(property.Key, new ScalarValue(LogRedactor.Mask)));
            }
            else if (property.Value is ScalarValue { Value: string text })
            {
                var redacted = LogRedactor.Redact(text);
                if (!ReferenceEquals(redacted, text) && redacted != text)
                {
                    logEvent.AddOrUpdateProperty(new LogEventProperty(property.Key, new ScalarValue(redacted)));
                }
            }
        }
    }
}
