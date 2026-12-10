using Microsoft.Extensions.Logging;

namespace Syncify.Application.Sync;

/// <summary>
/// Logs sync failures without the exception messages: the Spotify clients' messages quote Spotify's error text and
/// request paths with Spotify IDs, and logs must hold no Spotify response content. The type, HTTP status and stack
/// trace are enough to find the bug.
/// </summary>
internal static partial class SyncLog
{
    public static void JobFailed(ILogger logger, Guid linkId, Exception exception) =>
        JobFailed(logger, linkId, Describe(exception), StatusCode(exception), exception.StackTrace);

    public static void RunnerFailed(ILogger logger, Guid linkId, Exception exception) =>
        RunnerFailed(logger, linkId, Describe(exception), StatusCode(exception), exception.StackTrace);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Sync of link {LinkId} failed with {ExceptionTypes} (HTTP status {StatusCode}); recorded as Failed. Stack trace: {StackTrace}")]
    private static partial void JobFailed(ILogger logger, Guid linkId, string exceptionTypes, int? statusCode, string? stackTrace);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "The sync job of link {LinkId} failed with {ExceptionTypes} (HTTP status {StatusCode}); the worker goes on. Stack trace: {StackTrace}")]
    private static partial void RunnerFailed(ILogger logger, Guid linkId, string exceptionTypes, int? statusCode, string? stackTrace);

    // The exception and its inner exceptions, outermost first, e.g. "DbUpdateException <- PostgresException".
    private static string Describe(Exception exception)
    {
        var types = new List<string>();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            types.Add(current.GetType().Name);
        }

        return string.Join(" <- ", types);
    }

    private static int? StatusCode(Exception exception) =>
        exception is HttpRequestException { StatusCode: { } status } ? (int)status : null;
}
