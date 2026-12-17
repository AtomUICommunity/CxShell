using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using AtomUI.Desktop.Controls;
using Avalonia.Data;

namespace CxShell.Controls;

/// <summary>
/// Creates the range-based local source required by AtomUI DataGrid 6.2 and
/// keeps the source's row keys mapped to the application's item instances.
/// This is deliberately a data-source helper, not a replacement DataGrid.
/// </summary>
public sealed class DataGridSourceAdapter<T> : IDisposable
{
    private static readonly string[] NestedKeyPropertyNames = ["Session", "Entry", "Recording"];
    private static readonly string[] DirectKeyPropertyNames = ["Id", "Key", "FullPath", "Path", "Name"];
    private static readonly ConcurrentDictionary<Type, KeyPlan> KeyPlans = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> IdProperties = new();
    private static readonly IComparer<object?> ObjectComparer = Comparer<object?>.Create(CompareValues);
    private readonly IReadOnlyList<T> _items;
    private readonly Dictionary<DataGridRowKey, T> _itemsByKey = new();
    private readonly DataGridLocalSource<T> _source;
    private bool _disposed;

    public DataGridSourceAdapter(IReadOnlyList<T> items, bool snapshot = false)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = snapshot ? items.ToArray() : items;

        var descriptor = DataGridLocalSourceDescriptor.For<T>(GetRowKey);
        foreach (var property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetMethod == null || property.GetIndexParameters().Length != 0)
                continue;

            AddReflectedField(descriptor, property);
        }

        _source = DataGridLocalSource<T>.Create(
            _items,
            descriptor,
            new DataGridLocalSourceOptions());
    }

    public IDataGridSource Source => _source;

    public ValueTask<DataGridMutationResult> MoveAsync(
        DataGridMoveRequest request,
        CancellationToken cancellationToken) =>
        _source is IDataGridMovableSource movableSource
            ? movableSource.MoveAsync(request, cancellationToken)
            : ValueTask.FromResult(new DataGridMutationResult(null));

    public bool TryGetItem(DataGridRowKey key, out T item)
    {
        RebuildKeyMap();
        return _itemsByKey.TryGetValue(key, out item!);
    }

    public DataGridRowKey GetKey(T item)
    {
        RebuildKeyMap();
        return GetKeyForItem(item);
    }

    public IReadOnlyList<T> GetSelectedItems(DataGrid grid)
    {
        RebuildKeyMap();
        var selection = grid.Selection;
        var scopes = selection.IndexIntervals
            .Select(interval => interval.Scope)
            .Append(selection.AllMatchingQuery)
            .Where(scope => scope != null && ReferenceEquals(scope.Source, _source))
            .Cast<DataGridSelectionScope>()
            .Distinct()
            .ToArray();
        var selected = new List<T>();

        for (var index = 0; index < _items.Count; index++)
        {
            var item = _items[index];
            var key = GetKeyForItem(item);
            var isSelected = selection.ExplicitKeys.Contains(key) &&
                             !selection.ExcludedKeys.Contains(key);
            if (!isSelected)
            {
                isSelected = scopes.Any(scope => selection.Contains(key, index, scope));
            }

            if (isSelected)
                selected.Add(item);
        }

        return selected;
    }

    public void SetSelectedItems(DataGrid grid, IEnumerable<T> items)
    {
        RebuildKeyMap();
        var selectedKeys = items
            .Select(GetKeyForItem)
            .Where(key => key.IsValid)
            .Distinct()
            .ToImmutableArray();

        grid.Selection = selectedKeys.IsDefaultOrEmpty
            ? DataGridSelectionState.Empty
            : new DataGridSelectionState(
                selectedKeys,
                null,
                ImmutableArray<DataGridSelectionInterval>.Empty,
                ImmutableArray<DataGridRowKey>.Empty);
        grid.CurrentRowKey = selectedKeys.IsDefaultOrEmpty ? null : selectedKeys[0];
    }

    public T? GetCurrentItem(DataGrid grid)
    {
        RebuildKeyMap();
        return grid.CurrentRowKey is { } key && _itemsByKey.TryGetValue(key, out var item)
            ? item
            : grid.Selection.ExplicitKeys.FirstOrDefault() is { } selectedKey &&
              _itemsByKey.TryGetValue(selectedKey, out item)
                ? item
                : default;
    }

    public void ConfigureColumns(DataGrid grid)
    {
        var fields = _source.Schema.Fields.Select(field => field.Id).ToHashSet();
        foreach (var column in grid.Columns)
        {
            if (column.FieldId is { IsValid: true } ||
                column is not DataGridBoundColumn boundColumn ||
                TryGetBindingPath(boundColumn.Binding) is not { } path)
                continue;

            var fieldId = new DataGridFieldId(path);
            if (fields.Contains(fieldId))
                column.FieldId = fieldId;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _source.Dispose();
    }

    private DataGridRowKey GetRowKey(T item)
    {
        var key = DataGridRowKey.FromString(GetStableKeyText(item));
        _itemsByKey[key] = item;
        return key;
    }

    private DataGridRowKey GetKeyForItem(T item)
    {
        var key = DataGridRowKey.FromString(GetStableKeyText(item));
        return _itemsByKey.ContainsKey(key) && ReferenceEquals(_itemsByKey[key], item)
            ? key
            : _itemsByKey.FirstOrDefault(pair => ReferenceEquals(pair.Value, item)).Key;
    }

    private void RebuildKeyMap()
    {
        _itemsByKey.Clear();
        foreach (var item in _items)
            GetRowKey(item);
    }

    private static void AddReflectedField(
        DataGridLocalSourceDescriptor<T> descriptor,
        PropertyInfo property)
    {
        var fieldId = new DataGridFieldId(property.Name);
        Func<T, object?> getter = item => property.GetValue(item);

        descriptor.Field(
            fieldId,
            getter,
            ObjectComparer,
            static value => ToScalar(value),
            sortDirections: SupportsScalar(property.PropertyType)
                ? DataGridSortDirections.All
                : DataGridSortDirections.None);
    }

    private static int CompareValues(object? left, object? right)
    {
        if (ReferenceEquals(left, right))
            return 0;
        if (left is null)
            return -1;
        if (right is null)
            return 1;

        if (left.GetType() == right.GetType() && left is IComparable comparable)
            return comparable.CompareTo(right);

        return StringComparer.Ordinal.Compare(left.ToString(), right.ToString());
    }

    private static DataGridScalar ToScalar(object? value)
    {
        return value switch
        {
            null => DataGridScalar.Null,
            bool item => DataGridScalar.FromBoolean(item),
            sbyte item => DataGridScalar.FromInt64(item),
            short item => DataGridScalar.FromInt64(item),
            int item => DataGridScalar.FromInt64(item),
            long item => DataGridScalar.FromInt64(item),
            byte item => DataGridScalar.FromUInt64(item),
            ushort item => DataGridScalar.FromUInt64(item),
            uint item => DataGridScalar.FromUInt64(item),
            ulong item => DataGridScalar.FromUInt64(item),
            float item => DataGridScalar.FromDouble(item),
            double item => DataGridScalar.FromDouble(item),
            decimal item => DataGridScalar.FromDecimal(item),
            string item => DataGridScalar.FromString(item),
            Guid item => DataGridScalar.FromGuid(item),
            DateOnly item => DataGridScalar.FromDateOnly(item),
            TimeOnly item => DataGridScalar.FromTimeOnly(item),
            DateTimeOffset item => DataGridScalar.FromDateTimeOffset(item),
            _ => DataGridScalar.FromString(value.ToString() ?? string.Empty)
        };
    }

    private static bool SupportsScalar(Type type)
    {
        var nonNullable = Nullable.GetUnderlyingType(type) ?? type;
        return nonNullable.IsEnum ||
               nonNullable == typeof(bool) ||
               nonNullable == typeof(string) ||
               nonNullable == typeof(Guid) ||
               nonNullable == typeof(DateOnly) ||
               nonNullable == typeof(TimeOnly) ||
               nonNullable == typeof(DateTimeOffset) ||
               nonNullable == typeof(decimal) ||
               nonNullable == typeof(double) ||
               nonNullable == typeof(float) ||
               nonNullable == typeof(byte) ||
               nonNullable == typeof(sbyte) ||
               nonNullable == typeof(short) ||
               nonNullable == typeof(ushort) ||
               nonNullable == typeof(int) ||
               nonNullable == typeof(uint) ||
               nonNullable == typeof(long) ||
               nonNullable == typeof(ulong);
    }

    private static string? TryGetBindingPath(BindingBase? binding) => binding switch
    {
        ReflectionBinding reflectionBinding => reflectionBinding.Path,
        CompiledBinding compiledBinding => compiledBinding.Path?.ToString(),
        _ => null
    };

    /// <summary>
    /// Property lookups that produce a row key, resolved once per item type. Row keys are
    /// rebuilt on every selection query, so scanning the type with reflection per item made
    /// selection cost grow with the number of properties instead of the number of rows.
    /// </summary>
    private sealed class KeyPlan
    {
        public required string TypeName { get; init; }
        public required (string Name, PropertyInfo Property)[] Nested { get; init; }
        public required (string Name, PropertyInfo Property)[] Direct { get; init; }
    }

    private static KeyPlan BuildKeyPlan(Type type)
    {
        var properties = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetMethod == null || property.GetIndexParameters().Length != 0)
                continue;

            properties.TryAdd(property.Name, property);
        }

        return new KeyPlan
        {
            TypeName = type.FullName ?? string.Empty,
            Nested = Collect(NestedKeyPropertyNames),
            Direct = Collect(DirectKeyPropertyNames)
        };

        (string, PropertyInfo)[] Collect(string[] names)
        {
            var found = new List<(string, PropertyInfo)>(names.Length);
            foreach (var name in names)
            {
                if (properties.TryGetValue(name, out var property))
                    found.Add((name, property));
            }

            return found.ToArray();
        }
    }

    private string GetStableKeyText(T item)
    {
        if (item == null)
            return "null";

        var plan = KeyPlans.GetOrAdd(item.GetType(), static type => BuildKeyPlan(type));
        var hash = RuntimeHelpers.GetHashCode(item);

        foreach (var (name, property) in plan.Nested)
        {
            var nested = property.GetValue(item);
            if (nested == null)
                continue;

            var idProperty = IdProperties.GetOrAdd(
                nested.GetType(),
                static nestedType => nestedType.GetProperty("Id", BindingFlags.Public | BindingFlags.Instance));
            if (idProperty?.GetValue(nested) is { } nestedId)
                return $"{plan.TypeName}:{name}:{nestedId}:{hash}";
        }

        foreach (var (name, property) in plan.Direct)
        {
            var value = property.GetValue(item);
            if (value != null && !string.IsNullOrWhiteSpace(value.ToString()))
                return $"{plan.TypeName}:{name}:{value}:{hash}";
        }

        return $"{plan.TypeName}:{hash}";
    }
}
