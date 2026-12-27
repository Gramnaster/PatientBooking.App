using System.ComponentModel.DataAnnotations;

namespace PatientBooking.Api.Common.Models.Config;

public class KafkaSettings
{
    // Filled from ConnectionStrings:kafka. Without that value nothing Kafka-related is registered.
    [Required]
    public string BootstrapServers { get; set; } = string.Empty;

    // Applied only when the topic is created. Unset keeps the broker default, and -1 means no time limit.
    [Range(-1L, long.MaxValue)]
    public long? RetentionMs { get; set; }

    // Per partition, so the topic can hold three times this.
    [Range(-1L, long.MaxValue)]
    public long? RetentionBytes { get; set; }
}
