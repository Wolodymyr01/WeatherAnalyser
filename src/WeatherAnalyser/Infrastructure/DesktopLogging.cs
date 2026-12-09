using System.Diagnostics;
using System.IO;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;
using Serilog.Extensions.Logging;
using Serilog.Formatting.Compact;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

internal static class DesktopLogging
{
    internal static ILoggerFactory Create(string directory, long fileSizeLimit = 5 * 1024 * 1024, int fileCount = 14)
    {
        try
        {
            Directory.CreateDirectory(directory);
            // Probe the directory before starting the background sink.
            using (File.Create(Path.Combine(directory, $"{Guid.NewGuid():N}.probe"), 1, FileOptions.DeleteOnClose)) { }
            var logger = new LoggerConfiguration().MinimumLevel.Information()
                .Enrich.WithProperty("AppVersion", ProductVersion.InformationalVersion)
                .WriteTo.Async(sink => sink.File(new CompactJsonFormatter(), Path.Combine(directory, "weather-.jsonl"),
                    rollingInterval: RollingInterval.Day, rollOnFileSizeLimit: true,
                    fileSizeLimitBytes: fileSizeLimit, retainedFileCountLimit: fileCount), bufferSize: 1024)
                .CreateLogger();
            return new SerilogLoggerFactory(logger, dispose: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return NullLoggerFactory.Instance;
        }
    }

    internal static void RecordFailure(this Microsoft.Extensions.Logging.ILogger logger, string operation,
        Exception exception, LogLevel level = LogLevel.Error, int? year = null, int? cityId = null)
    {
        // Exception messages can contain a user-selected path or a request URI.
        logger.Log(level, "Weather operation {Operation} failed for year {Year} and city {CityId} ({ExceptionType}, {ErrorCode}) {CallStack}",
            operation, year, cityId, exception.GetType().FullName, exception.HResult, new StackTrace(exception, false).ToString());
    }
}
