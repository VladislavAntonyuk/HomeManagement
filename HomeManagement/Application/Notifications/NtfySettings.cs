using System.ComponentModel.DataAnnotations;

namespace HomeManagement.Application.Notifications;

/// <summary>
/// Push notifications to the ntfy phone app. See https://docs.ntfy.sh/publish/.
/// </summary>
public class NtfySettings
{
    /// <summary>
    /// The ntfy server, e.g. https://ntfy.sh or a self-hosted one.
    /// </summary>
    [Required]
    public required Uri ServerUrl { get; init; }

    /// <summary>
    /// The topic the phone app subscribes to. On a public server anyone who knows it can read it, so make it hard to guess.
    /// </summary>
    [Required]
    public required string Topic { get; init; }

    /// <summary>
    /// Optional access token (tk_...) for a server with access control.
    /// </summary>
    public string? AccessToken { get; init; }
}
