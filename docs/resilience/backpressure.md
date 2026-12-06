# Backpressure

## Do you need it?

FS.Mediator streams are pull-driven by default: the handler's `IAsyncEnumerable` produces the next item only when the
consumer asks for it, and the built-in streaming behaviors keep it that way (they hold at most one item between the
source and the consumer). A slow consumer therefore already slows the source down, with no buffering and no data
loss. **Most streams need no backpressure behavior.**

The backpressure behavior does something different: it puts a **bounded read-ahead buffer** between the source and
the consumer, and applies a policy when that buffer fills up. Use it when the source should not be held back to the
consumer's pace, for example:

- the consumer is bursty and you want to smooth it out (`Buffer`, `Throttle`, `Block`);
- the source is live data where old items lose their value, and losing some is better than falling behind (`Drop`,
  `Sample`).

## Register

```csharp
using FS.Mediator.Features.Backpressure.Models.Enums;

services.AddStreamingBackpressureBehavior(BackpressurePreset.NoDataLoss);
// or
services.AddStreamingBackpressureBehavior(o =>
{
    o.Strategy = BackpressureStrategy.Throttle;
    o.MaxBufferSize = 5_000;
    o.HighWaterMarkThreshold = 0.8;
    o.LowWaterMarkThreshold = 0.4;
    o.MaxThrottleDelayMs = 500;
});
```

## How it works

A background producer reads the upstream and writes into a buffer of `MaxBufferSize` items; the consumer reads from
that buffer.

- Backpressure **starts** when the number of buffered items reaches `MaxBufferSize × HighWaterMarkThreshold`.
- It **ends** when the buffer has drained to `MaxBufferSize × LowWaterMarkThreshold` or below. The gap between the
  two prevents rapid switching.
- While it is inactive, items go straight into the buffer. The buffer never grows beyond `MaxBufferSize`: when it is
  full, the producer waits.
- While it is active, the configured strategy decides what happens to each item.

When the consumer stops early or cancels, the producer is stopped too. An upstream failure reaches the consumer
after the items already buffered.

## Strategies

| `BackpressureStrategy` | While backpressure is active | Loses items? |
|---|---|---|
| `Buffer` (default) | Keeps buffering. If the buffer is full, waits up to 1 second for room, then drops the item and logs a warning. | Only when the buffer stays full for 1 s |
| `Drop` | Buffers the item if there is room. When the buffer is full, discards the **oldest buffered item** to make room for the incoming one (`PreferNewerItems` = `true`, default) or the **incoming item** (`false`). | Yes |
| `Throttle` | Delays the producer before each item by `MaxThrottleDelayMs × (buffered ÷ MaxBufferSize)`, then buffers it. | No |
| `Sample` | Keeps every `SampleRate`-th item (by position in the stream) and discards the rest. | Yes |
| `Block` | Stops reading the upstream until the buffer has drained to the low watermark (checked every 100 ms), then buffers the item. After 30 seconds it proceeds regardless. | No |

Notes:

- `Drop` discards only when the buffer is completely full, not as soon as the high watermark is reached. With
  `PreferNewerItems` (default) the consumer catches up with the latest data: right for prices, sensor readings and
  status updates. With `PreferNewerItems = false` it receives an unbroken run of items up to the moment the buffer
  filled: right for logs and events. Either way the delivered items keep their order.
- `Sample` with `SampleRate` = 1 keeps everything; 10 keeps one item in ten.
- For lossless smoothing prefer `Throttle` or `Block`; for lossless processing without read-ahead, use no
  backpressure behavior at all.

## Options

| Option | Default | Meaning | Valid values |
|---|---|---|---|
| `Strategy` | `Buffer` | See above | |
| `MaxBufferSize` | 10,000 | Buffer capacity in items | ≥ 1 |
| `HighWaterMarkThreshold` | 0.8 | Fraction of the buffer at which backpressure starts | ≥ 0 |
| `LowWaterMarkThreshold` | 0.5 | Fraction at which it ends | ≥ 0 |
| `MaxThrottleDelayMs` | 1000 | Longest delay of the `Throttle` strategy | |
| `SampleRate` | 2 | The `Sample` strategy keeps one item in this many | ≥ 1 |
| `CustomBackpressureTrigger` | `null` | `Func<BackpressureMetrics, bool>`: return `true` to start backpressure before the high watermark is reached | |
| `CustomBackpressureHandler` | `null` | `Action<BackpressureContext>`: called during periodic monitoring (at most every 5 seconds, when an item arrives) while backpressure is active; exceptions it throws are logged | |
| `CollectDetailedMetrics` | `true` | Logs item latency, periodic status and extra figures in the final statistics | |
| `PreferNewerItems` | `true` | `Drop` only: when the buffer is full, discard the oldest buffered item (`true`) or the incoming item (`false`) | |

Invalid values throw `ArgumentOutOfRangeException` when `AddStreamingBackpressureBehavior` is called.

### Custom trigger and handler

```csharp
services.AddStreamingBackpressureBehavior(o =>
{
    o.Strategy = BackpressureStrategy.Throttle;
    o.CustomBackpressureTrigger = metrics => metrics.MemoryUsage > 1_000_000_000;
    o.CustomBackpressureHandler = context =>
        Console.WriteLine($"{context.Strategy}: {context.Metrics.CurrentBufferSize}/{context.Metrics.MaxBufferSize}");
});
```

`BackpressureMetrics` carries `CurrentBufferSize`, `MaxBufferSize`, `ProducerRate`, `ConsumerRate` (both averages
since the stream started), `BackpressureDuration`, `MemoryUsage` and `CustomMetrics`. `BackpressureContext` carries `Strategy`, `Metrics`,
`TriggeredAt`, `RequestType` and `Properties`.

## What gets logged

- Information: start (with the strategy), backpressure relief, producer completion and final statistics (items
  produced and consumed, strategy-specific figures such as drops, delays or skipped items).
- Warning: backpressure triggered, `Buffer` timeouts, `Block` safety limit reached.
- Debug: individual drops, skips and throttle delays.

Dropped and sampled-out items are reported through these logs only; the consumer is not told which items it did not
receive.

## Presets

See [Presets: BackpressurePreset](../configuration/presets.md#backpressurepreset).
