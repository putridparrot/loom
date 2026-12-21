using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Loom.Core;

/// <summary>What decides whether an incremental target is up to date; see <see cref="TargetBuilder.Incremental"/>.</summary>
internal sealed record IncrementalSpec(IReadOnlyList<string> Inputs, IReadOnlyList<string> Outputs, IReadOnlyList<string> Variables);

/// <summary>
/// Remembers, per target, a fingerprint of what went into its last successful run and a hash of
/// each output file it left, in <c>.loom/incremental.json</c> under the working directory. A target
/// is up to date when its fingerprint matches and its outputs are the same files, unchanged.
/// </summary>
internal sealed class IncrementalState
{
    internal const string DirectoryName = ".loom";
    private const string FileName = "incremental.json";
    private const int FormatVersion = 1;

    private readonly object _lock = new();
    private readonly string _workingDirectory;
    private readonly string _path;
    private Dictionary<string, TargetRecord>? _targets;

    public IncrementalState(string workingDirectory)
    {
        _workingDirectory = workingDirectory;
        _path = Path.Combine(workingDirectory, DirectoryName, FileName);
    }

    public void EnsureLoaded()
    {
        lock (_lock)
        {
            Load();
        }
    }

    /// <summary>A problem reading the state file, reported once and then treated as "nothing recorded".</summary>
    public string? LoadWarning { get; private set; }

    /// <summary>
    /// A hash of the input files (paths and contents), the named variables' values, and each step's
    /// task, display name and inputs, with <c>$(name)</c> expanded.
    /// </summary>
    public string Fingerprint(IncrementalSpec spec, IEnumerable<StepDefinition> steps, IReadOnlyDictionary<string, string> variables)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        Add(hash, $"loom-incremental {FormatVersion}");

        // The state file changes every run, so it never counts as an input.
        var patterns = spec.Inputs.Select(pattern => VariableExpander.Expand(pattern, variables)).Append($"!{DirectoryName}/**");
        foreach (var file in FileGlob.Match(_workingDirectory, patterns))
        {
            Add(hash, $"file {Normalize(file)} {HashFile(Path.Combine(_workingDirectory, file))}");
        }

        foreach (var name in spec.Variables)
        {
            Add(hash, variables.TryGetValue(name, out var value) ? $"variable {name}={value}" : $"variable {name} undefined");
        }

        foreach (var step in steps)
        {
            Add(hash, $"step {step.Task.Name} {VariableExpander.ExpandOrDefault(step.DisplayName, variables)}");
            foreach (var (key, value) in step.Inputs.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                Add(hash, $"input {key}={VariableExpander.ExpandOrDefault(value, variables)}");
            }

            foreach (var (key, values) in (step.ListInputs ?? new Dictionary<string, IReadOnlyList<string>>()).OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                Add(hash, $"list {key}={string.Join("\u001f", values.Select(value => VariableExpander.ExpandOrDefault(value, variables)))}");
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>True when the last successful run had this fingerprint and left exactly the outputs there are now, unchanged.</summary>
    public bool IsUpToDate(string target, string fingerprint, IncrementalSpec spec, IReadOnlyDictionary<string, string> variables)
    {
        TargetRecord? record;
        lock (_lock)
        {
            Load().TryGetValue(target, out record);
        }

        if (record is null || record.Fingerprint != fingerprint)
        {
            return false;
        }

        var outputs = HashOutputs(spec, variables);
        return outputs.Count > 0
            && outputs.Count == record.Outputs.Count
            && outputs.All(output => record.Outputs.TryGetValue(output.Key, out var recorded) && recorded == output.Value);
    }

    /// <summary>Records a successful run. Returns false, recording nothing, when the outputs match no files.</summary>
    public bool Record(string target, string fingerprint, IncrementalSpec spec, IReadOnlyDictionary<string, string> variables)
    {
        var outputs = HashOutputs(spec, variables);
        lock (_lock)
        {
            var targets = Load();
            if (outputs.Count == 0)
            {
                targets.Remove(target);
            }
            else
            {
                targets[target] = new TargetRecord(fingerprint, outputs);
            }

            Save(targets);
        }

        return outputs.Count > 0;
    }

    /// <summary>Forgets a target, so a failed or partial run never counts as up to date.</summary>
    public void Forget(string target)
    {
        lock (_lock)
        {
            var targets = Load();
            if (targets.Remove(target))
            {
                Save(targets);
            }
        }
    }

    private Dictionary<string, string> HashOutputs(IncrementalSpec spec, IReadOnlyDictionary<string, string> variables)
    {
        var patterns = spec.Outputs.Select(pattern => VariableExpander.Expand(pattern, variables)).Append($"!{DirectoryName}/**");
        return FileGlob.Match(_workingDirectory, patterns)
            .ToDictionary(Normalize, file => HashFile(Path.Combine(_workingDirectory, file)), StringComparer.Ordinal);
    }

    private Dictionary<string, TargetRecord> Load()
    {
        if (_targets is not null)
        {
            return _targets;
        }

        _targets = new Dictionary<string, TargetRecord>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_path))
        {
            return _targets;
        }

        try
        {
            var file = JsonSerializer.Deserialize(File.ReadAllText(_path), IncrementalStateJson.Default.StateFile);
            if (file?.Version == FormatVersion && file.Targets is not null)
            {
                foreach (var (name, record) in file.Targets)
                {
                    _targets[name] = record;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            LoadWarning = $"Ignoring '{_path}', which couldn't be read ({ex.Message}); every incremental target will run.";
        }

        return _targets;
    }

    private void Save(Dictionary<string, TargetRecord> targets)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(new StateFile(FormatVersion, targets), IncrementalStateJson.Default.StateFile));
        File.Move(temporary, _path, overwrite: true);
    }

    private static string Normalize(string relativePath) => relativePath.Replace('\\', '/');

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // Each entry ends with a separator no path or value contains, so two entries can't run together.
    private static void Add(IncrementalHash hash, string entry) => hash.AppendData(Encoding.UTF8.GetBytes(entry + "\u001e"));

    internal sealed record StateFile(int Version, Dictionary<string, TargetRecord>? Targets);

    internal sealed record TargetRecord(string Fingerprint, Dictionary<string, string> Outputs);
}

/// <summary>
/// Source-generated, because a file-based app (<c>dotnet run workflow.loom.cs</c>) turns off
/// reflection-based JSON serialization by default.
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(IncrementalState.StateFile))]
internal sealed partial class IncrementalStateJson : JsonSerializerContext;
