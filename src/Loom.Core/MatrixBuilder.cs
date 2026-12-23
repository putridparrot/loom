using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Loom.Core;

/// <summary>
/// The axes of a <see cref="Workflow.Matrix"/>: each axis is a name and its values, and the matrix
/// has one target for every combination, less any <see cref="Exclude">excluded</see>.
/// </summary>
public sealed partial class MatrixBuilder
{
    private readonly List<(string Name, IReadOnlyList<string> Values)> _axes = [];
    private readonly List<Func<MatrixCell, bool>> _exclusions = [];

    /// <summary>
    /// Adds an axis, e.g. <c>Axis("framework", "net8.0", "net10.0")</c>. Its name is letters, digits,
    /// <c>_</c> and <c>-</c>; each value is used in the cell's target name, so it can't be empty or
    /// hold whitespace.
    /// </summary>
    public MatrixBuilder Axis(string name, params string[] values)
    {
        if (string.IsNullOrWhiteSpace(name) || !AxisName().IsMatch(name))
        {
            throw new LoomException($"Matrix axis '{name}' needs a name of letters, digits, '_' and '-', starting with a letter or '_'.");
        }

        if (_axes.Any(axis => string.Equals(axis.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new LoomException($"Matrix axis '{name}' is given twice.");
        }

        if (values.Length == 0)
        {
            throw new LoomException($"Matrix axis '{name}' needs at least one value.");
        }

        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsWhiteSpace))
            {
                throw new LoomException($"Matrix axis '{name}' has the value '{value}': a value goes into a target's name, so it can't be empty or hold spaces.");
            }
        }

        var duplicate = values.GroupBy(value => value, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new LoomException($"Matrix axis '{name}' has the value '{duplicate.Key}' twice.");
        }

        _axes.Add((name, [.. values]));
        return this;
    }

    /// <summary>Leaves out every combination <paramref name="exclude"/> returns true for, e.g. <c>cell =&gt; cell["os"] == "windows" &amp;&amp; cell["framework"] == "net8.0"</c>.</summary>
    public MatrixBuilder Exclude(Func<MatrixCell, bool> exclude)
    {
        ArgumentNullException.ThrowIfNull(exclude);
        _exclusions.Add(exclude);
        return this;
    }

    /// <summary>Every combination, in axis order with the first axis varying slowest, less the excluded ones.</summary>
    internal IReadOnlyList<MatrixCell> Cells(string matrixName)
    {
        if (_axes.Count == 0)
        {
            throw new LoomException($"Matrix '{matrixName}' needs at least one axis.");
        }

        IEnumerable<List<(string Axis, string Value)>> combinations = [[]];
        foreach (var (name, values) in _axes)
        {
            combinations = combinations.SelectMany(cell => values.Select(value => new List<(string, string)>(cell) { (name, value) }));
        }

        var cells = combinations
            .Select(cell => new MatrixCell(cell))
            .Where(cell => !_exclusions.Any(exclude => exclude(cell)))
            .ToList();

        return cells.Count > 0
            ? cells
            : throw new LoomException($"Matrix '{matrixName}' excludes every combination, so it has no targets.");
    }

    internal IReadOnlyList<string> AxisNames => [.. _axes.Select(axis => axis.Name)];

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_-]*$")]
    private static partial Regex AxisName();
}

/// <summary>One combination of a matrix's values, keyed by axis name (ignoring case), e.g. <c>cell["framework"]</c>.</summary>
public sealed class MatrixCell : IReadOnlyDictionary<string, string>
{
    private readonly IReadOnlyList<(string Axis, string Value)> _values;
    private readonly Dictionary<string, string> _byAxis;

    internal MatrixCell(IReadOnlyList<(string Axis, string Value)> values)
    {
        _values = values;
        _byAxis = values.ToDictionary(pair => pair.Axis, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The values in axis order, joined with <c>-</c>: what follows the matrix's name in the cell's target name.</summary>
    public string Suffix => string.Join("-", _values.Select(pair => pair.Value));

    /// <summary>Each axis and value, e.g. <c>framework=net8.0, os=linux</c>.</summary>
    public override string ToString() => string.Join(", ", _values.Select(pair => $"{pair.Axis}={pair.Value}"));

    public string this[string key] => _byAxis.TryGetValue(key, out var value)
        ? value
        : throw new KeyNotFoundException($"The matrix has no axis '{key}'; its axes are {string.Join(", ", _values.Select(pair => pair.Axis))}.");

    public IEnumerable<string> Keys => _values.Select(pair => pair.Axis);

    public IEnumerable<string> Values => _values.Select(pair => pair.Value);

    public int Count => _values.Count;

    public bool ContainsKey(string key) => _byAxis.ContainsKey(key);

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out string value) => _byAxis.TryGetValue(key, out value);

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() =>
        _values.Select(pair => new KeyValuePair<string, string>(pair.Axis, pair.Value)).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
