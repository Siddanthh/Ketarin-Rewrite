using System.Xml.Linq;

// The owner serializes document mutations and checkpoints. Revision counters avoid
// reserializing the workspace when there were no changes since the last checkpoint.
internal sealed class WorkspaceChangeTracker
{
    private XDocument? tracked;
    private string? snapshot;
    private long revision;
    private long checkpointRevision;

    internal void Begin(XDocument document)
    {
        if (tracked is not null) throw new InvalidOperationException("A document is already being tracked.");
        snapshot = document.ToString(SaveOptions.DisableFormatting);
        revision = checkpointRevision = 0;
        tracked = document;
        document.Changed += DocumentChanged;
    }

    private void DocumentChanged(object? sender, XObjectChangeEventArgs e) => Interlocked.Increment(ref revision);

    internal bool Checkpoint(XDocument document)
    {
        var currentRevision = Interlocked.Read(ref revision);
        if (snapshot is not null && currentRevision == checkpointRevision) return false;
        var current = document.ToString(SaveOptions.DisableFormatting);
        var changed = current != snapshot;
        snapshot = current;
        checkpointRevision = currentRevision;
        return changed;
    }

    internal void End()
    {
        if (tracked is not null) tracked.Changed -= DocumentChanged;
        tracked = null;
        snapshot = null;
    }
}
