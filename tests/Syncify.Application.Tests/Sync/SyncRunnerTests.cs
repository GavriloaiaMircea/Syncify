using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Syncify.Application.Sync;

namespace Syncify.Application.Tests.Sync;

/// <summary>
/// The runner with a fake job that starts when queued and finishes when the test releases it. Waits are on signals
/// (job started, runner stopped), never on time.
/// </summary>
public sealed class SyncRunnerTests : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly SyncQueue queue = new();
    private readonly FakeJobs jobs = new();
    private readonly ServiceProvider services;
    private readonly CancellationTokenSource stopping = new();
    private readonly Task running;

    public SyncRunnerTests()
    {
        services = new ServiceCollection()
            .AddSingleton(jobs)
            .AddScoped<ISyncJob, FakeJob>()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var runner = new SyncRunner(queue, services.GetRequiredService<IServiceScopeFactory>(), NullLogger<SyncRunner>.Instance);
        running = runner.RunAsync(stopping.Token);
    }

    [Fact]
    public async Task RunAsync_TwoJobsQueued_RunsThemOneAtATimeEachInItsOwnScope()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        queue.TryEnqueue(a);
        queue.TryEnqueue(b);

        await jobs.For(a).Started.Task.WaitAsync(Timeout);
        queue.GetState(a).ShouldBe(SyncJobState.Running);
        queue.GetState(b).ShouldBe(SyncJobState.Queued);
        jobs.For(b).Started.Task.IsCompleted.ShouldBeFalse();

        jobs.For(a).Release.TrySetResult();
        await jobs.For(b).Started.Task.WaitAsync(Timeout);
        queue.GetState(a).ShouldBe(SyncJobState.Idle);
        queue.GetState(b).ShouldBe(SyncJobState.Running);

        jobs.For(b).Release.TrySetResult();
        await RunAnotherJobAsync();
        queue.GetState(b).ShouldBe(SyncJobState.Idle);

        jobs.MaxConcurrent.ShouldBe(1);
        jobs.Instances.Distinct().Count().ShouldBe(3);
    }

    [Fact]
    public async Task RunAsync_JobThrows_TheNextJobStillRuns()
    {
        var failing = Guid.NewGuid();
        var next = Guid.NewGuid();
        jobs.For(failing).Throws = new InvalidOperationException("Recording the failure failed too.");
        jobs.For(failing).Release.TrySetResult();
        queue.TryEnqueue(failing);
        queue.TryEnqueue(next);

        await jobs.For(next).Started.Task.WaitAsync(Timeout);

        queue.GetState(failing).ShouldBe(SyncJobState.Idle);
        running.IsCompleted.ShouldBeFalse();
        jobs.For(next).Release.TrySetResult();
    }

    [Fact]
    public async Task RunAsync_Stopped_CancelsTheRunningJobAndDropsTheQueue()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        queue.TryEnqueue(a);
        queue.TryEnqueue(b);
        await jobs.For(a).Started.Task.WaitAsync(Timeout);

        await stopping.CancelAsync();
        await running.WaitAsync(Timeout);

        await jobs.For(a).Cancelled.Task.WaitAsync(Timeout);
        jobs.For(b).Started.Task.IsCompleted.ShouldBeFalse();
        queue.GetState(a).ShouldBe(SyncJobState.Idle);
        queue.GetState(b).ShouldBe(SyncJobState.Idle);
    }

    [Fact]
    public async Task RunAsync_QueueClearedWhileAJobRuns_RunsNoneOfTheDroppedJobs()
    {
        var a = Guid.NewGuid();
        var dropped = Guid.NewGuid();
        queue.TryEnqueue(a);
        queue.TryEnqueue(dropped);
        await jobs.For(a).Started.Task.WaitAsync(Timeout);

        queue.Clear();
        jobs.For(a).Release.TrySetResult();
        await RunAnotherJobAsync();

        jobs.For(dropped).Started.Task.IsCompleted.ShouldBeFalse();
    }

    public async ValueTask DisposeAsync()
    {
        await stopping.CancelAsync();
        await running.WaitAsync(Timeout);
        await services.DisposeAsync();
        stopping.Dispose();
    }

    // One job at a time: once another job has started, every job queued before it has finished.
    private async Task RunAnotherJobAsync()
    {
        var probe = Guid.NewGuid();
        jobs.For(probe).Release.TrySetResult();
        queue.TryEnqueue(probe);
        await jobs.For(probe).Started.Task.WaitAsync(Timeout);
    }

    private sealed class FakeJobs
    {
        private readonly ConcurrentDictionary<Guid, JobControl> controls = new();
        private int concurrent;
        private int maxConcurrent;

        public ConcurrentQueue<FakeJob> Instances { get; } = new();

        public int MaxConcurrent => Volatile.Read(ref maxConcurrent);

        public JobControl For(Guid linkId) => controls.GetOrAdd(linkId, _ => new JobControl());

        public void Enter()
        {
            var now = Interlocked.Increment(ref concurrent);
            int max;
            while (now > (max = Volatile.Read(ref maxConcurrent)) && Interlocked.CompareExchange(ref maxConcurrent, now, max) != max)
            {
            }
        }

        public void Leave() => Interlocked.Decrement(ref concurrent);
    }

    private sealed class JobControl
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Exception? Throws { get; set; }
    }

    private sealed class FakeJob(FakeJobs jobs) : ISyncJob
    {
        public async Task RunAsync(Guid linkId, CancellationToken cancellationToken)
        {
            var control = jobs.For(linkId);
            jobs.Instances.Enqueue(this);
            jobs.Enter();
            try
            {
                control.Started.TrySetResult();
                await control.Release.Task.WaitAsync(cancellationToken);
                if (control.Throws is { } exception)
                {
                    throw exception;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                control.Cancelled.TrySetResult();
                throw;
            }
            finally
            {
                jobs.Leave();
            }
        }
    }
}
