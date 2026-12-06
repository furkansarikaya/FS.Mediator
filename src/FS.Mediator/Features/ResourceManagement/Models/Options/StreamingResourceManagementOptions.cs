namespace FS.Mediator.Features.ResourceManagement.Models.Options;

/// <summary>
/// Options for the streaming resource management behavior (<c>AddStreamingResourceManagementBehavior</c>).
/// It is a separate type from <see cref="ResourceManagementOptions"/> so that the request behavior and the streaming behavior
/// keep independent settings when both are registered.
/// </summary>
public class StreamingResourceManagementOptions : ResourceManagementOptions
{
}
