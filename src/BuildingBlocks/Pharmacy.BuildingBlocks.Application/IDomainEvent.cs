namespace Pharmacy.BuildingBlocks.Application;

/// <summary>Marker for an event published in-process after a business change (DEFERRED-SCOPE D-13).</summary>
public interface IDomainEvent;

public interface IDomainEventSubscriber<in TEvent>
    where TEvent : IDomainEvent
{
    Task HandleAsync(TEvent domainEvent, CancellationToken cancellationToken);
}

/// <summary>
/// Publishes events synchronously to every registered subscriber, inside the caller's transaction. A failing subscriber
/// fails the publisher, so the whole business operation rolls back. When the outbox is added back (D-13) only the
/// implementation changes.
/// </summary>
public interface IDomainEventPublisher
{
    Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
        where TEvent : IDomainEvent;
}
