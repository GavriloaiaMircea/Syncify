using Microsoft.Extensions.Hosting;
using Syncify.Application.Sync;

namespace Syncify.Infrastructure.Sync;

/// <summary>Hosts <see cref="SyncRunner"/> for the app's lifetime; stopping the app cancels the running sync.</summary>
internal sealed class SyncWorker(SyncRunner runner) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => runner.RunAsync(stoppingToken);
}
