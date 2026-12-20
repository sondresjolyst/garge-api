namespace garge_api.Models.Common
{
    /// <summary>
    /// A raw telemetry row, implemented by SensorData and SwitchData so the anonymizer moves either in the same chunks.
    /// </summary>
    public interface ITelemetryReading : ITimestamped
    {
        int Id { get; }

        string Value { get; }
    }
}
