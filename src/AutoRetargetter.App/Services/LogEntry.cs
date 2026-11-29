namespace AutoRetargetter.App.Services;

public enum LogLevel { Info, Success, Warning, Error }

public sealed class LogEntry
{
    public DateTime Time { get; init; } = DateTime.Now;
    public LogLevel Level { get; init; }
    public string Message { get; init; }
    public string TimeText => Time.ToString("HH:mm:ss");
    public override string ToString() => $"[{TimeText}] {Level}: {Message}";
}
