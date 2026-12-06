# Microservices Integration with FS.Mediator

```mermaid
graph TD
    A[Order Service] -->|Publish OrderCreated| B(Mediator)
    B --> C[Inventory Service]
    B --> D[Payment Service]
    B --> E[Notification Service]
    C -->|Publish InventoryReserved| B
    D -->|Publish PaymentProcessed| B
```

## Core Concepts

FS.Mediator excels in microservices architectures by:
1. **Decoupling** services through message-based communication
2. **Orchestrating** complex workflows across service boundaries
3. **Handling** cross-cutting concerns like retries, circuit breaking, and observability

## Example: Order Processing Flow

```csharp
// OrderService.cs
// A command without a result: implement IRequest and handle it with IRequestHandler<TRequest>.
public record PlaceOrderCommand(Guid OrderId, List<OrderItem> Items) : IRequest;

public class PlaceOrderHandler(IMediator mediator) : IRequestHandler<PlaceOrderCommand>
{
    public async Task HandleAsync(PlaceOrderCommand command, CancellationToken ct = default)
    {
        // Order placement logic
        await mediator.PublishAsync(new OrderCreated(command.OrderId), ct);
    }
}

public class OrderService(IMediator mediator)
{
    public Task ProcessOrder(Order order, CancellationToken ct = default)
        => mediator.SendAsync(new PlaceOrderCommand(order.Id, order.Items), ct);
}

// InventoryService.cs
public class ReserveInventoryHandler(IMediator mediator) : INotificationHandler<OrderCreated>
{
    public async Task HandleAsync(OrderCreated notification, CancellationToken ct = default)
    {
        // Inventory reservation logic
        await mediator.PublishAsync(new InventoryReserved(notification.OrderId), ct);
    }
}
```

## Key Features for Microservices

### 1. Cross-Service Communication
- **Request/Response**: `IMediator.SendAsync()` for direct service calls (`IRequest<TResponse>`, or `IRequest` for commands without a result)
- **Event Publishing**: `IMediator.PublishAsync()` for pub/sub patterns. Handlers run in parallel by default; use
  `services.AddNotificationPublisher(NotificationPublishStrategy.Sequential)` to run them one by one in registration order
- **Streaming**: `IMediator.CreateStream()` for real-time data flows

### 2. Resilience Patterns
```mermaid
sequenceDiagram
    participant O as OrderService
    participant M as Mediator
    participant I as InventoryService
    O->>M: PlaceOrderCommand
    M->>I: OrderCreated (retry 3x)
    I-->>M: InventoryReserved
    M->>O: OrderCompleted
```

### 3. Monitoring & Observability

```csharp
// Configure observability: the first registered behavior is the outermost
services.AddFSMediator(typeof(Program).Assembly)
    .AddPipelineBehavior(typeof(MetricsBehavior<,>))
    .AddLoggingBehavior();
```

## Best Practices
1. **Design**:
   - Use clear event/command naming (e.g., `OrderCreated`)
   - Keep handlers focused on single responsibilities

2. **Performance**:
   - Use `IAsyncEnumerable` for high-volume streams
   - Apply backpressure presets for load management

3. **Error Handling**:
   - Implement circuit breakers for external service calls
   - Use dead-letter queues for failed messages

[Back to main documentation](../../../README.md)