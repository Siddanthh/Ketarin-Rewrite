namespace Ketarin;

// Called on the desktop dispatcher. Keep its synchronization context across
// preparation so all final checks and Close run on the same UI thread.
internal sealed class UpdateCoordinator
{
    internal bool Preparing { get; private set; }
    internal bool Closing { get; private set; }

    internal async Task<bool> RunAsync(Func<bool> idle, Func<CancellationToken, Task> download,
        Func<CancellationToken, Task> startHelper, Func<bool> confirm, Func<bool> close,
        Action consent, CancellationToken token)
    {
        if (Preparing || Closing || token.IsCancellationRequested || !idle()) return false;
        Preparing = true;
        try
        {
            await download(token);
            if (token.IsCancellationRequested || !idle()) return false;
            await startHelper(token);
            if (token.IsCancellationRequested || !idle() || !confirm()) return false;
            // A modal confirmation can pump scheduler ticks and queued UI work.
            if (token.IsCancellationRequested || !idle()) return false;
            Closing = true;
            if (!close()) return false;
            consent();
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        finally
        {
            Closing = false;
            Preparing = false;
        }
    }
}
