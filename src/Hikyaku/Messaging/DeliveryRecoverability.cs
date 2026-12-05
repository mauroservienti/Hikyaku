using Hikyaku.Delivery;
using NServiceBus.Transport;

namespace Hikyaku.Messaging;

/// <summary>
/// Retries failed deliveries on the schedule from docs/design.md section 3.4, honouring <c>Retry-After</c>. Immediate
/// retries would hit a struggling destination again at once, so deliveries get only delayed retries. Every other
/// failure, e.g. the database being unreachable, uses the default policy.
/// </summary>
static class DeliveryRecoverability
{
    public static RecoverabilityAction Policy(RecoverabilityConfig config, ErrorContext context)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(context);

        if (context.Exception is not DeliveryRetryException failure)
        {
            return DefaultRecoverabilityPolicy.Invoke(config, context);
        }

        return DeliveryPolicy.NextRetry(context.DelayedDeliveriesPerformed, failure.RetryAfter) is { } delay
            ? RecoverabilityAction.DelayedRetry(delay)
            : RecoverabilityAction.MoveToError(config.Failed.ErrorQueue);
    }
}
