namespace FS.Mediator.Features.RequestHandling.Core;

/// <summary>
/// Allows for generic type constraints of objects implementing IRequest or IRequest{TResponse}
/// </summary>
public interface IBaseRequest { }

/// <summary>
/// Marker interface for requests that do not return a value.
/// Handle it with an <see cref="IRequestHandler{TRequest}"/> and send it with
/// <see cref="IMediator.SendAsync{TRequest}(TRequest, CancellationToken)"/>.
/// <para>
/// A void request is an <see cref="IRequest{TResponse}"/> of <see cref="Unit"/>, so it runs through the same
/// pipeline as other requests: pipeline behaviors, interceptors, validators, pre/post processors and exception
/// handlers are resolved for <c>&lt;TRequest, Unit&gt;</c>.
/// </para>
/// </summary>
public interface IRequest : IRequest<Unit> { }

/// <summary>
/// Marker interface for requests that return a response of type TResponse.
/// Implement this interface to create request objects that can be handled by the mediator.
/// </summary>
/// <typeparam name="TResponse">The type of response returned by the request.</typeparam>
public interface IRequest<out TResponse> : IBaseRequest { }