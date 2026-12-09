using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Syncify.Api.Tests;

/// <summary>Signals when the server sees a request to <paramref name="path"/> aborted by the client.</summary>
internal sealed class RequestAbortWatcher(string path) : IStartupFilter
{
    private readonly TaskCompletionSource aborted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Aborted => aborted.Task;

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, nextMiddleware) =>
        {
            if (context.Request.Path == path)
            {
                context.RequestAborted.Register(() => aborted.TrySetResult());
            }

            await nextMiddleware(context);
        });
        next(app);
    };
}
