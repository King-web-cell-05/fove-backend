using System.ComponentModel.DataAnnotations;

namespace fove_backend.DTOs.Push;

public class PushEndpointRequest
{
    [Required]
    [StringLength(1000)]
    public string Endpoint { get; set; } = string.Empty;
}

public class PushDeviceRequest : PushEndpointRequest
{
    [Required]
    [StringLength(100)]
    public string P256dh { get; set; } = string.Empty;

    [Required]
    [StringLength(40)]
    public string Auth { get; set; } = string.Empty;
}

public record PushKeyResponse(string PublicKey);
