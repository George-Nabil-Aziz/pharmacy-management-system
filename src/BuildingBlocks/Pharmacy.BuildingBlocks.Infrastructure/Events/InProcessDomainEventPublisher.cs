using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;

namespace Pharmacy.BuildingBlocks.Infrastructure.Events;

public sealed class InProcessDomainEventPublisher(IServiceProvider services) : IDomainEventPublisher
{
    public async Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
        where TEvent : IDomainEvent
    {
        foreach (var handler in services.GetServices<IDomainEventSubscriber<TEvent>>())
        {
            await handler.HandleAsync(domainEvent, cancellationToken);
        }
    }
}
