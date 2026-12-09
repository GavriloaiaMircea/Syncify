using System.ComponentModel.DataAnnotations;

namespace Syncify.Api;

public sealed class WebOptions
{
    public const string SectionName = "Web";

    /// <summary>The dashboard that the Spotify login returns to.</summary>
    [Required]
    public Uri? BaseUrl { get; set; }
}
