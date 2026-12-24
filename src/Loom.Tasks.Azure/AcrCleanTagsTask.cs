using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.Azure;

/// <summary>
/// Deletes old tags from repositories in an Azure Container Registry, so builds that push an image
/// each time don't fill it up. The newest <c>keep</c> tags always stay; of the rest, a tag goes when
/// it's older than <c>olderThanDays</c> (if given) and matches none of <c>keepTags</c>. By default
/// the tags are removed and the images stay (<c>az acr repository untag</c>); with
/// <c>deleteImages</c>, an image whose tags are all going is deleted, freeing its storage, while an
/// image that also has a tag being kept only loses the others. <c>dryRun</c> says what would go
/// without changing anything.
/// </summary>
[TaskDescription("Deletes old tags from Azure Container Registry repositories: keeps the newest n and any matching keepTags, and deletes the rest that are older than olderThanDays. Untags by default; deleteImages also deletes images left with no tag. dryRun only lists them.")]
public sealed class AcrCleanTagsTask : ITask, IRunsPrograms
{
    public string Name => "acr-clean-tags";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["az"];

    /// <summary>The registry's name, e.g. <c>myregistry</c>, or its login server, <c>myregistry.azurecr.io</c>. Required.</summary>
    [TaskInput(Required = true, Description = "The registry's name, e.g. myregistry, or its login server, myregistry.azurecr.io.")]
    public InputString Registry { get; init; }

    /// <summary>The repositories to clean, e.g. <c>myapp</c> or <c>team/myapp</c>. Required. The input is named <c>repository</c>.</summary>
    [TaskInput(Name = "repository", Required = true, Description = "The repositories to clean, e.g. myapp or team/myapp.")]
    public IReadOnlyList<InputString>? Repositories { get; init; }

    /// <summary>How many of each repository's newest tags (by when they were last updated) are always kept.</summary>
    [TaskInput(Description = "How many of each repository's newest tags, by when each was last pushed, are always kept. This, olderThanDays or both is required.")]
    public int? Keep { get; init; }

    /// <summary>Only delete tags last updated more than this many days ago.</summary>
    [TaskInput(Description = "Only delete tags last pushed more than this many days ago. This, keep or both is required.")]
    public int? OlderThanDays { get; init; }

    /// <summary>Tags never deleted, as patterns where <c>*</c> is any text and <c>?</c> one character, e.g. <c>latest</c> or <c>v*</c>.</summary>
    [TaskInput(Description = "Tags never deleted, as patterns where * is any text and ? is one character, e.g. latest or v*.")]
    public IReadOnlyList<InputString>? KeepTags { get; init; }

    /// <summary>Delete an image whose tags are all being deleted, freeing its storage, instead of leaving it untagged. Defaults to false.</summary>
    [TaskInput(Description = "Delete an image whose tags are all being deleted, freeing its storage, instead of only removing the tags. An image that keeps a tag is never deleted. Defaults to false.")]
    public bool? DeleteImages { get; init; }

    /// <summary>Only log what would be deleted. Defaults to false.</summary>
    [TaskInput(Description = "Only log what would be deleted, changing nothing. Defaults to false.")]
    public bool? DryRun { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>az</c>, e.g. <c>AZURE_CONFIG_DIR=...</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for az, e.g. AZURE_CONFIG_DIR.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    /// <summary>Now, for <see cref="OlderThanDays"/>; a test can fix it.</summary>
    internal Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;

    internal sealed record Tag(string Name, string Digest, DateTimeOffset LastUpdated);

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "registry", "repository", "keep", "olderThanDays", "keepTags", "deleteImages", "dryRun", "environmentVariables");
        var registryInput = options.GetRequired("registry", Registry).Trim();
        var registry = registryInput.Split('.')[0];
        var repositories = options.GetRequiredList("repository", Repositories);
        var keep = options.GetInt("keep", Keep);
        var olderThanDays = options.GetInt("olderThanDays", OlderThanDays);
        var keepTags = options.GetList("keepTags", KeepTags).Select(WildcardPattern).ToList();
        var deleteImages = options.GetBool("deleteImages", DeleteImages);
        var dryRun = options.GetBool("dryRun", DryRun);
        var environment = options.GetEnvironment("environmentVariables", EnvironmentVariables);

        if (registry.Length == 0)
        {
            throw Error($"'{registryInput}' isn't a registry name or login server.");
        }

        if (keep is null && olderThanDays is null)
        {
            throw Error("give keep, olderThanDays or both, so it can't delete every tag by accident.");
        }

        if (keep < 0 || olderThanDays < 0)
        {
            throw Error("keep and olderThanDays can't be negative.");
        }

        var cutoff = olderThanDays is { } days ? Clock() - TimeSpan.FromDays(days) : (DateTimeOffset?)null;

        foreach (var repository in repositories)
        {
            var output = new StringBuilder();
            await AzureCli.RunAsync(
                context,
                "az acr repository show-tags",
                ["acr", "repository", "show-tags", "--name", registry, "--repository", repository, "--detail", "--output", "json"],
                environment,
                cancellationToken,
                output).ConfigureAwait(false);

            var tags = ReadTags(output.ToString(), repository);
            var plan = Plan(tags, keep ?? 0, cutoff, keepTags, deleteImages);
            var prefix = dryRun ? "Would delete" : "Deleting";

            foreach (var digest in plan.ImagesToDelete)
            {
                var names = string.Join(", ", tags.Where(tag => tag.Digest == digest).Select(tag => tag.Name));
                context.Workflow.Logger.LogInformation("{Prefix} image {Repository}@{Digest} (tags {Tags}).", prefix, repository, digest, names);
                if (!dryRun)
                {
                    await AzureCli.RunAsync(
                        context,
                        "az acr repository delete",
                        ["acr", "repository", "delete", "--name", registry, "--image", $"{repository}@{digest}", "--yes"],
                        environment,
                        cancellationToken).ConfigureAwait(false);
                }
            }

            foreach (var tag in plan.TagsToRemove)
            {
                context.Workflow.Logger.LogInformation("{Prefix} tag {Repository}:{Tag}.", prefix, repository, tag);
                if (!dryRun)
                {
                    await AzureCli.RunAsync(
                        context,
                        "az acr repository untag",
                        ["acr", "repository", "untag", "--name", registry, "--image", $"{repository}:{tag}"],
                        environment,
                        cancellationToken).ConfigureAwait(false);
                }
            }

            var removed = plan.TagsToRemove.Count + tags.Count(tag => plan.ImagesToDelete.Contains(tag.Digest));
            context.Workflow.Logger.LogInformation(
                dryRun
                    ? "{Repository}: would delete {Removed} of {Total} tag(s) ({Images} image(s)), keeping {Kept}."
                    : "{Repository}: deleted {Removed} of {Total} tag(s) ({Images} image(s)), keeping {Kept}.",
                repository,
                removed,
                tags.Count,
                plan.ImagesToDelete.Count,
                tags.Count - removed);
        }

        LoomTaskException Error(string message) => new($"Step '{context.DisplayName}': {message}");
    }

    /// <summary>The images to delete (by digest) and the tags to remove on their own.</summary>
    internal sealed record CleanPlan(IReadOnlyList<string> ImagesToDelete, IReadOnlyList<string> TagsToRemove);

    internal static CleanPlan Plan(IReadOnlyList<Tag> tags, int keep, DateTimeOffset? cutoff, IReadOnlyList<Regex> keepTags, bool deleteImages)
    {
        var going = tags
            .OrderByDescending(tag => tag.LastUpdated)
            .ThenBy(tag => tag.Name, StringComparer.Ordinal)
            .Skip(keep)
            .Where(tag => cutoff is null || tag.LastUpdated < cutoff)
            .Where(tag => !keepTags.Any(pattern => pattern.IsMatch(tag.Name)))
            .Select(tag => tag.Name)
            .ToHashSet(StringComparer.Ordinal);

        var images = new List<string>();
        if (deleteImages)
        {
            // Only an image none of whose tags is staying: deleting it removes every tag on it.
            images.AddRange(tags
                .Where(tag => tag.Digest.Length > 0)
                .GroupBy(tag => tag.Digest, StringComparer.Ordinal)
                .Where(image => image.All(tag => going.Contains(tag.Name)))
                .OrderByDescending(image => image.Max(tag => tag.LastUpdated))
                .ThenBy(image => image.Key, StringComparer.Ordinal)
                .Select(image => image.Key));
        }

        var tagsToRemove = tags
            .Where(tag => going.Contains(tag.Name) && !images.Contains(tag.Digest))
            .OrderByDescending(tag => tag.LastUpdated)
            .Select(tag => tag.Name)
            .ToList();

        return new CleanPlan(images, tagsToRemove);
    }

    /// <summary>A tag pattern: <c>*</c> is any text, <c>?</c> one character, everything else literal.</summary>
    internal static Regex WildcardPattern(string pattern) =>
        new("^" + Regex.Escape(pattern.Trim()).Replace(@"\*", ".*", StringComparison.Ordinal).Replace(@"\?", ".", StringComparison.Ordinal) + "$",
            RegexOptions.CultureInvariant);

    private static List<Tag> ReadTags(string json, string repository)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                var tags = new List<Tag>();
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("name", out var name) || name.GetString() is not { Length: > 0 } nameText)
                    {
                        throw new LoomTaskException($"'az acr repository show-tags' gave a tag of '{repository}' without a name.");
                    }

                    var digest = item.TryGetProperty("digest", out var digestValue) ? digestValue.GetString() ?? "" : "";
                    var updated = Timestamp(item, "lastUpdateTime") ?? Timestamp(item, "createdTime")
                        ?? throw new LoomTaskException($"'az acr repository show-tags' didn't say when {repository}:{nameText} was pushed.");
                    tags.Add(new Tag(nameText, digest, updated));
                }

                return tags;
            }
        }
        catch (JsonException)
        {
            // Reported below.
        }

        throw new LoomTaskException($"'az acr repository show-tags' didn't give a list of the tags of '{repository}'.");
    }

    private static DateTimeOffset? Timestamp(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
}
