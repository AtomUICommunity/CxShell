using System.Collections.Immutable;
using AtomUI.Desktop.Controls;
using CxShell.Controls;
using CxShell.Models;
using CxShell.ViewModels;

namespace CxShell.Tests;

public sealed class DataGridSourceAdapterTests
{
    [Fact]
    public void GetSelectedItems_MapsMultipleExplicitKeysToItems()
    {
        var items = CreateItems(3);
        using var adapter = new DataGridSourceAdapter<SessionRecordingItemViewModel>(items, snapshot: true);
        var grid = new DataGrid { SelectionMode = DataGridSelectionMode.Extended };
        var keys = items.Take(2).Select(adapter.GetKey).ToImmutableArray();
        grid.Selection = new DataGridSelectionState(
            keys,
            null,
            ImmutableArray<DataGridSelectionInterval>.Empty,
            ImmutableArray<DataGridRowKey>.Empty);

        var selected = adapter.GetSelectedItems(grid);

        Assert.Equal(items.Take(2), selected);
    }

    [Fact]
    public void GetSelectedItems_ExpandsIndexIntervalsForExtendedSelection()
    {
        var items = CreateItems(4);
        using var adapter = new DataGridSourceAdapter<SessionRecordingItemViewModel>(items, snapshot: true);
        var grid = new DataGrid { SelectionMode = DataGridSelectionMode.Extended };
        var scope = new DataGridSelectionScope(
            adapter.Source,
            DataGridQuery.Empty,
            new DataGridSnapshotId("recording-selection-test"));
        grid.Selection = new DataGridSelectionState(
            ImmutableArray<DataGridRowKey>.Empty,
            null,
            [new DataGridSelectionInterval(1, 3, scope)],
            ImmutableArray<DataGridRowKey>.Empty);

        var selected = adapter.GetSelectedItems(grid);

        Assert.Equal(items.Skip(1).Take(2), selected);
    }

    [Fact]
    public void GetSelectedItems_ResolvesKeyFromNestedProperty()
    {
        var sharedId = Guid.NewGuid();
        var items = new[]
        {
            new NestedKeyItem(new NestedKeyId { Id = sharedId }),
            new NestedKeyItem(new NestedKeyId { Id = sharedId })
        };
        using var adapter = new DataGridSourceAdapter<NestedKeyItem>(items, snapshot: true);

        var selected = SelectExplicitly(adapter, items[0]);

        Assert.Equal(new[] { items[0] }, selected);
    }

    [Fact]
    public void GetSelectedItems_ResolvesKeyFromDirectProperty()
    {
        var items = new[]
        {
            new DirectKeyItem { Name = "first" },
            new DirectKeyItem { Name = "first" }
        };
        using var adapter = new DataGridSourceAdapter<DirectKeyItem>(items, snapshot: true);

        var selected = SelectExplicitly(adapter, items[1]);

        Assert.Equal(new[] { items[1] }, selected);
    }

    [Fact]
    public void GetSelectedItems_FallsBackToInstanceIdentityWithoutKeyProperties()
    {
        var items = new[] { new BareItem(), new BareItem() };
        using var adapter = new DataGridSourceAdapter<BareItem>(items, snapshot: true);

        var selected = SelectExplicitly(adapter, items[0]);

        Assert.Equal(new[] { items[0] }, selected);
    }

    private static IReadOnlyList<T> SelectExplicitly<T>(DataGridSourceAdapter<T> adapter, T item)
    {
        var grid = new DataGrid { SelectionMode = DataGridSelectionMode.Extended };
        grid.Selection = new DataGridSelectionState(
            ImmutableArray.Create(adapter.GetKey(item)),
            null,
            ImmutableArray<DataGridSelectionInterval>.Empty,
            ImmutableArray<DataGridRowKey>.Empty);
        return adapter.GetSelectedItems(grid);
    }

    private sealed class NestedKeyItem(NestedKeyId session)
    {
        public NestedKeyId Session { get; } = session;
        public string Name { get; } = "shared-name";
    }

    private sealed class NestedKeyId
    {
        public Guid Id { get; init; }
    }

    private sealed class DirectKeyItem
    {
        public string Name { get; init; } = string.Empty;
    }

    private sealed class BareItem
    {
    }

    private static SessionRecordingItemViewModel[] CreateItems(int count)
    {
        return Enumerable.Range(0, count)
            .Select(index => new SessionRecordingItemViewModel(new SessionRecording
            {
                Id = Guid.NewGuid(),
                SessionLabel = $"session-{index}"
            }))
            .ToArray();
    }
}
