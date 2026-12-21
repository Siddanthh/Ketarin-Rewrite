using System.Windows.Data;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    // Keep just the last terminal status, not a document, WPF control, or a live transfer.
    private readonly Dictionary<string, Dictionary<Guid, JobRow.ResultSnapshot>> profileResults = new(StringComparer.OrdinalIgnoreCase);

    private IEnumerable<(Guid Id, JobRow Row)> UniqueResultRows()
    {
        if (Jobs.ItemsSource is not ListCollectionView view) yield break;
        foreach (var group in view.SourceCollection.Cast<JobRow>()
            .Select(row => (Id: Guid.TryParse((string?)row.Xml.Attribute("Guid"), out var id) ? id : Guid.Empty, Row: row))
            .Where(item => item.Id != Guid.Empty).GroupBy(item => item.Id))
            if (group.Count() == 1) yield return group.First();
    }

    private void SaveProfileResults()
    {
        if (backupPath is not { } path) return;
        var results = new Dictionary<Guid, JobRow.ResultSnapshot>();
        foreach (var (id, row) in UniqueResultRows())
            if (row.CaptureResult() is { } result) results.Add(id, result);
        UiOwner.profileResults[path] = results;
    }

    private void RestoreProfileResults()
    {
        if (backupPath is not { } path || !UiOwner.profileResults.TryGetValue(path, out var results)) return;
        foreach (var (id, row) in UniqueResultRows())
            if (results.TryGetValue(id, out var result)) row.RestoreResult(result);
    }
}
