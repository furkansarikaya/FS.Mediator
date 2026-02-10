# Configuration Presets Guide

## Backpressure Presets

```mermaid
flowchart TD
    A[Preset] --> B[Strategy]
    A --> C[Buffer Size]
    A --> D[Watermarks]
    B --> E[Drop/Throttle/Sample]
    C --> F[Performance Impact]
    D --> G[Memory Usage]
```

### Available Presets

#### RealTime
```csharp
services.AddMediator(cfg => {
    cfg.AddStreamingBackpressureBehavior(BackpressurePreset.RealTime);
});
```
- **Strategy**: Throttle with Drop fallback
- **Buffer Size**: 1,000 items
- **Watermarks**: 80%/50%
- **Use Case**: Low-latency streaming (chat, notifications)

#### DataProcessing
```csharp
services.AddMediator(cfg => {
    cfg.AddStreamingBackpressureBehavior(BackpressurePreset.DataProcessing);
});
```
- **Strategy**: Buffer with Sample fallback
- **Buffer Size**: 10,000 items
- **Watermarks**: 90%/60%
- **Use Case**: Batch data processing (ETL, analytics)

## Health Check Presets

```mermaid
flowchart LR
    A[Preset] --> B[Check Interval]
    A --> C[Stall Detection]
    A --> D[Memory Thresholds]
```

### Available Presets

#### HighPerformance
```csharp
services.AddMediator(cfg => {
    cfg.AddStreamingHealthCheckBehavior(HealthCheckPreset.HighPerformance);
});
```
- **Check Interval**: 5 seconds
- **Stall Detection**: 10 seconds
- **Memory Threshold**: 500MB

#### LongRunning
```csharp
services.AddMediator(cfg => {
    cfg.AddStreamingHealthCheckBehavior(HealthCheckPreset.LongRunning);
});
```
- **Check Interval**: 60 seconds
- **Stall Detection**: 5 minutes
- **Memory Threshold**: 2GB

## Timeout Presets

```mermaid
flowchart LR
    A[TimeoutPreset] --> B[Duration]
    A --> C[Use Case]
    B --> D[CancellationToken Deadline]
```

### Available Presets

#### QuickResponse
```csharp
services.AddMediator(cfg => {
    cfg.AddTimeoutBehavior(TimeoutPreset.QuickResponse);
});
```
- **Duration**: 5 seconds
- **Use Case**: Fast lookups, cache hits, health checks

#### ExternalApi
```csharp
services.AddMediator(cfg => {
    cfg.AddTimeoutBehavior(TimeoutPreset.ExternalApi);
});
```
- **Duration**: 15 seconds
- **Use Case**: Outbound HTTP calls, third-party integrations

#### Standard
```csharp
services.AddMediator(cfg => {
    cfg.AddTimeoutBehavior(TimeoutPreset.Standard);
});
```
- **Duration**: 30 seconds
- **Use Case**: General-purpose requests (default)

#### LongRunning
```csharp
services.AddMediator(cfg => {
    cfg.AddTimeoutBehavior(TimeoutPreset.LongRunning);
});
```
- **Duration**: 2 minutes
- **Use Case**: Report generation, complex aggregations

#### Batch
```csharp
services.AddMediator(cfg => {
    cfg.AddTimeoutBehavior(TimeoutPreset.Batch);
});
```
- **Duration**: 10 minutes
- **Use Case**: Bulk imports, batch processing jobs

## Related Documentation
- [Streaming Guide](../api-reference/streaming.md)
- [Custom Behaviors](custom-behaviors.md)
- [Interceptor Guide](interceptors.md)
- [Timeout Guide](timeout.md)
- [Validation Guide](validation.md)
- [Exception Handling Guide](exception-handling.md)
- [Pre/Post Processor Guide](processors.md)