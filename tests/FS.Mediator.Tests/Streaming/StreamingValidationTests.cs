using System.Runtime.CompilerServices;
using FS.Mediator.Extensions;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Validation.Behaviors.Streaming;
using FS.Mediator.Features.Validation.Core;
using FS.Mediator.Features.Validation.Exceptions;
using FS.Mediator.Features.Validation.Models;
using FS.Mediator.Features.Validation.Models.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.Streaming;

/// <summary>Streams Take items starting at From; validated by two validators below.</summary>
public record PagedStream(int From, int Take, string Note = "") : IStreamRequest<int>;

public class PagedStreamHandler(CallLog log) : IStreamRequestHandler<PagedStream, int>
{
    public async IAsyncEnumerable<int> HandleAsync(PagedStream request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        log.Add("handler");
        for (var i = request.From; i < request.From + request.Take; i++)
        {
            await Task.Yield();
            yield return i;
        }
    }
}

public class PagedStreamRangeValidator : IValidator<PagedStream>
{
    public Task<IEnumerable<ValidationFailure>> ValidateAsync(PagedStream request, CancellationToken cancellationToken = default)
    {
        var failures = new List<ValidationFailure>();
        if (request.From < 0)
            failures.Add(new ValidationFailure { PropertyName = nameof(request.From), ErrorMessage = "From must not be negative", Severity = ValidationSeverity.Error });
        if (request.Take > 100)
            failures.Add(new ValidationFailure { PropertyName = nameof(request.Take), ErrorMessage = "Take is large", Severity = ValidationSeverity.Warning });
        return Task.FromResult<IEnumerable<ValidationFailure>>(failures);
    }
}

public class PagedStreamNoteValidator : IValidator<PagedStream>
{
    public Task<IEnumerable<ValidationFailure>> ValidateAsync(PagedStream request, CancellationToken cancellationToken = default)
    {
        IEnumerable<ValidationFailure> failures = request.Note switch
        {
            "info" => [new ValidationFailure { PropertyName = nameof(request.Note), ErrorMessage = "Note is informational", Severity = ValidationSeverity.Info }],
            "invalid" => [new ValidationFailure { PropertyName = nameof(request.Note), ErrorMessage = "Note is invalid", Severity = ValidationSeverity.Error }],
            _ => []
        };
        return Task.FromResult(failures);
    }
}

/// <summary>Stream request with no validators registered.</summary>
public record UnvalidatedStream(int Count) : IStreamRequest<int>;

public class UnvalidatedStreamHandler : IStreamRequestHandler<UnvalidatedStream, int>
{
    public IAsyncEnumerable<int> HandleAsync(UnvalidatedStream request, CancellationToken cancellationToken = default)
        => StreamTestExtensions.Source(Enumerable.Range(0, request.Count), cancellationToken: cancellationToken);
}

public class StreamingValidationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TestHarness Host, CapturingLoggerProvider Logs) Build()
    {
        var logs = new CapturingLoggerProvider();
        var host = TestHost.Build(s =>
        {
            s.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
            s.AddStreamingValidationBehavior();
        });
        return (host, logs);
    }

    [Fact]
    public async Task Valid_request_streams_all_items()
    {
        var (host, logs) = Build();

        Assert.Equal([5, 6, 7], await host.Mediator.CreateStream(new PagedStream(5, 3), Ct).ToListAsync(Ct));
        Assert.Equal(["handler"], host.Log.Entries);
        Assert.DoesNotContain(logs.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task Request_without_validators_is_not_validated()
    {
        var (host, _) = Build();

        Assert.Equal([0, 1], await host.Mediator.CreateStream(new UnvalidatedStream(2), Ct).ToListAsync(Ct));
    }

    [Fact]
    public async Task Errors_from_all_validators_reject_the_stream_before_it_starts()
    {
        var (host, logs) = Build();

        var ex = await Assert.ThrowsAsync<ValidationException>(
            () => host.Mediator.CreateStream(new PagedStream(-1, 500, "invalid"), Ct).ToListAsync(Ct));

        Assert.Equal(["From", "Note"], ex.Failures.Select(f => f.PropertyName).Order());
        Assert.All(ex.Failures, f => Assert.Equal(ValidationSeverity.Error, f.Severity));
        Assert.Empty(host.Log.Entries); // the handler never ran
        Assert.Contains(logs.Entries, e => e.Message == "Validation warning for PagedStream.Take: Take is large");
        Assert.Contains(logs.Entries, e => e.Message == "Streaming validation failed for PagedStream with 2 error(s)");
    }

    [Fact]
    public async Task Warnings_and_info_are_logged_but_do_not_block_the_stream()
    {
        var (host, logs) = Build();

        var items = await host.Mediator.CreateStream(new PagedStream(0, 101, "info"), Ct).ToListAsync(Ct);

        Assert.Equal(101, items.Count);
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning && e.Message == "Validation warning for PagedStream.Take: Take is large");
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Debug && e.Message == "Validation info for PagedStream.Note: Note is informational");
    }

    [Fact]
    public void Constructor_rejects_missing_dependencies()
    {
        var logger = NullLogger<StreamingValidationBehavior<PagedStream, int>>.Instance;

        Assert.Throws<ArgumentNullException>("validators", () => new StreamingValidationBehavior<PagedStream, int>(null!, logger));
        Assert.Throws<ArgumentNullException>("logger", () => new StreamingValidationBehavior<PagedStream, int>([], null!));
    }
}
