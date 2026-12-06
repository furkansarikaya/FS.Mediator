namespace FS.Mediator.Features.StreamHandling.Models;

/// <summary>
/// Represents the result of a streaming operation with error information.
/// This allows us to handle errors without using try-catch around yield statements.
/// </summary>
/// <typeparam name="T">The type of the stream item.</typeparam>
public class StreamingResult<T>
{
    /// <summary>Gets the produced item; <c>default</c> for a failed result.</summary>
    public T? Value { get; init; }

    /// <summary>Gets the error of a failed result; <c>null</c> for a successful one.</summary>
    public Exception? Error { get; init; }

    /// <summary>Gets whether the result carries a value (no <see cref="Error"/>).</summary>
    public bool IsSuccess => Error == null;

    /// <summary>Gets whether the result carries an <see cref="Error"/>.</summary>
    public bool IsError => Error != null;

    /// <summary>Creates a successful result holding <paramref name="value"/>.</summary>
    /// <param name="value">The produced item.</param>
    /// <returns>A result whose <see cref="IsSuccess"/> is <c>true</c>.</returns>
    public static StreamingResult<T> Success(T value) => new() { Value = value };

    /// <summary>Creates a failed result holding <paramref name="error"/>.</summary>
    /// <param name="error">The error that occurred.</param>
    /// <returns>A result whose <see cref="IsError"/> is <c>true</c>.</returns>
    public static StreamingResult<T> Failure(Exception error) => new() { Error = error };
}
