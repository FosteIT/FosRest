using System.Collections.Concurrent;
using System.Management.Automation;
using System.Net;
using System.Text.Json;

namespace FosRest.Engine.PowerShell;

/// <summary>
/// Base for FosRest's binary cmdlets, generated ones included. Override the <c>*Async</c> methods: they run with a
/// synchronization context that pumps continuations on the pipeline thread, so <c>WriteObject</c> and friends work
/// after an <c>await</c>. Engine messages (verbose, warnings, sign-in prompts) arrive through <see cref="EngineHost"/>,
/// and Ctrl+C cancels <see cref="CancellationToken"/>.
/// </summary>
public abstract class AsyncPSCmdlet : PSCmdlet, IDisposable
{
    private readonly CancellationTokenSource _cancellation = new();
    private PipelinePump? _pump;

    protected CancellationToken CancellationToken => _cancellation.Token;

    /// <summary>The context engines and sessions live in. Process-wide unless a cmdlet says otherwise.</summary>
    protected virtual FosRestContext FosRest => FosRestContext.Default;

    /// <summary>Routes engine messages to this cmdlet's verbose, warning and host streams.</summary>
    protected IFosRestHost EngineHost => _pump ?? throw new InvalidOperationException("The pipeline host is only available while the cmdlet runs.");

    protected virtual Task BeginProcessingAsync() => Task.CompletedTask;
    protected virtual Task ProcessRecordAsync() => Task.CompletedTask;
    protected virtual Task EndProcessingAsync() => Task.CompletedTask;

    protected sealed override void BeginProcessing() => Run(BeginProcessingAsync);
    protected sealed override void ProcessRecord() => Run(ProcessRecordAsync);
    protected sealed override void EndProcessing() => Run(EndProcessingAsync);
    protected override void StopProcessing() => _cancellation.Cancel();

    /// <summary>Writes every item of an engine stream as it arrives, converted to PowerShell objects.</summary>
    protected Task WriteItemsAsync(IAsyncEnumerable<System.Text.Json.Nodes.JsonNode?> items) => WriteItemsAsync(items, null);
    protected async Task WriteItemsAsync(IAsyncEnumerable<System.Text.Json.Nodes.JsonNode?> items, Type? shape)
    {
        await foreach (var item in items.WithCancellation(CancellationToken)) WriteObject(PSJson.ToPSObject(item, shape));
    }

    /// <summary>Throws a terminating error for <paramref name="exception"/>, with a category to match.</summary>
    protected void ThrowTerminating(Exception exception, object? target = null) =>
        ThrowTerminatingError(ToErrorRecord(exception, target));

    /// <summary>An error record with a category matched to a FosRest exception.</summary>
    public static ErrorRecord ToErrorRecord(Exception exception, object? target = null)
    {
        var (id, category) = exception switch
        {
            FosRestApiException { IsConnectionFailure: true } => ("FosRestConnectionFailed", ErrorCategory.ConnectionError),
            FosRestApiException { StatusCode: HttpStatusCode.NotFound } => ("FosRestNotFound", ErrorCategory.ObjectNotFound),
            FosRestApiException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } => ("FosRestAccessDenied", ErrorCategory.PermissionDenied),
            FosRestApiException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity } => ("FosRestInvalidRequest", ErrorCategory.InvalidArgument),
            FosRestApiException { StatusCode: HttpStatusCode.Conflict } => ("FosRestConflict", ErrorCategory.ResourceExists),
            FosRestApiException => ("FosRestRequestFailed", ErrorCategory.InvalidResult),
            FosRestAuthException => ("FosRestAuthenticationFailed", ErrorCategory.AuthenticationError),
            FosRestException => ("FosRestError", ErrorCategory.InvalidOperation),
            ArgumentException => ("FosRestInvalidArgument", ErrorCategory.InvalidArgument),
            JsonException => ("FosRestInvalidJson", ErrorCategory.ParserError),
            _ => ("FosRestUnexpectedError", ErrorCategory.NotSpecified),
        };
        return new ErrorRecord(exception, id, category, target);
    }

    private void Run(Func<Task> work)
    {
        var previous = SynchronizationContext.Current;
        using var pump = new PipelinePump(this);
        _pump = pump;
        SynchronizationContext.SetSynchronizationContext(pump);
        try
        {
            Task task;
            try { task = work(); }
            catch (Exception ex) { task = Task.FromException(ex); }
            task.ContinueWith(_ => pump.Complete(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            pump.RunUntilComplete();

            try
            {
                task.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
            {
                throw new PipelineStoppedException();
            }
            catch (Exception ex) when (IsFosRestFailure(ex))
            {
                ThrowTerminating(ex);
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
            _pump = null;
        }
    }

    private static bool IsFosRestFailure(Exception ex) =>
        ex is FosRestException or ArgumentException or JsonException or HttpRequestException or TimeoutException;

    public void Dispose()
    {
        _cancellation.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Runs posted work on the pipeline thread until the cmdlet's task completes. It is both the synchronization
    /// context (so awaits in cmdlet code resume here) and the engine host (so messages from library threads are
    /// written here).
    /// </summary>
    private sealed class PipelinePump : SynchronizationContext, IFosRestHost, IPipelineInvoker, IDisposable
    {
        private readonly BlockingCollection<Action> _queue = new();
        private readonly AsyncPSCmdlet _cmdlet;
        private readonly int _threadId = Environment.CurrentManagedThreadId;

        public PipelinePump(AsyncPSCmdlet cmdlet) => _cmdlet = cmdlet;

        private bool OnPipelineThread => Environment.CurrentManagedThreadId == _threadId;

        public override void Post(SendOrPostCallback d, object? state) => Enqueue(() => d(state));

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (OnPipelineThread) d(state);
            else InvokeAsync(() => { d(state); return true; }).GetAwaiter().GetResult();
        }

        public override SynchronizationContext CreateCopy() => this;

        public void RunUntilComplete()
        {
            foreach (var action in _queue.GetConsumingEnumerable()) action();
        }

        public void Complete() => _queue.CompleteAdding();

        public void WriteVerbose(string message) => OnPipeline(() => _cmdlet.WriteVerbose(message));
        public void WriteWarning(string message) => OnPipeline(() => _cmdlet.WriteWarning(message));
        public void WriteInformation(string message) => OnPipeline(() =>
            _cmdlet.WriteInformation(new HostInformationMessage { Message = message, ForegroundColor = ConsoleColor.Yellow, NoNewLine = false }, ["PSHOST"]));

        public Task<T> InvokeAsync<T>(Func<T> work)
        {
            if (OnPipelineThread)
            {
                try { return Task.FromResult(work()); }
                catch (Exception ex) { return Task.FromException<T>(ex); }
            }
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Enqueue(() =>
            {
                try { tcs.SetResult(work()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            return tcs.Task;
        }

        private void OnPipeline(Action action)
        {
            if (OnPipelineThread) action();
            else Enqueue(action);
        }

        private void Enqueue(Action action)
        {
            // Work posted after the cmdlet finished (a stray continuation) has nowhere to run; drop it.
            if (!_queue.IsAddingCompleted)
            {
                try { _queue.Add(action); }
                catch (InvalidOperationException) { }
            }
        }

        public void Dispose() => _queue.Dispose();
    }
}

/// <summary>Runs work on a PowerShell pipeline thread - how script block auth plugins get a runspace to run in.</summary>
public interface IPipelineInvoker
{
    Task<T> InvokeAsync<T>(Func<T> work);
}
