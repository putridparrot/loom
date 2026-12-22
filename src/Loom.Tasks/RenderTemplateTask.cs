using Loom.Core;
using Microsoft.Extensions.Logging;
using Scriban;
using Scriban.Runtime;
using Scriban.Syntax;

namespace Loom.Tasks;

/// <summary>
/// Renders a <a href="https://github.com/scriban/scriban">Scriban</a> template against the workflow's
/// variables — loops, conditionals, and any text output, not just JSON. Complements
/// <see cref="TransformConfigTask"/>, which does a structural overlay-merge and is a better fit when
/// the file in question is JSON and the change is "only override these few keys".
/// </summary>
public sealed class RenderTemplateTask : ITask
{
    public string Name => "render-template";

    /// <summary>The Scriban template file. Required.</summary>
    [TaskInput(Required = true)]
    public InputString Template { get; init; }

    /// <summary>The file to write. Required.</summary>
    [TaskInput(Required = true)]
    public InputString Output { get; init; }

    /// <summary>Render a variable the workflow doesn't define as empty text instead of failing. Defaults to false.</summary>
    public bool? AllowUndefined { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "template", "output", "allowUndefined");
        var templatePath = Path.Combine(context.Workflow.WorkingDirectory, options.GetRequired("template", Template));
        var outputPath = Path.Combine(context.Workflow.WorkingDirectory, options.GetRequired("output", Output));
        var allowUndefined = options.GetBool("allowUndefined", AllowUndefined);

        if (!File.Exists(templatePath))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': template file not found: '{templatePath}'.");
        }

        var templateText = await File.ReadAllTextAsync(templatePath, cancellationToken).ConfigureAwait(false);
        var template = Scriban.Template.Parse(templateText, templatePath);
        if (template.HasErrors)
        {
            throw new LoomTaskException(
                $"Step '{context.DisplayName}': template '{templatePath}' failed to parse: {string.Join("; ", template.Messages)}");
        }

        var model = new ScriptObject();
        foreach (var (key, value) in context.Workflow.Variables)
        {
            model[key] = value;
        }

        var templateContext = new TemplateContext { StrictVariables = !allowUndefined };
        templateContext.PushGlobal(model);

        string rendered;
        try
        {
            rendered = await template.RenderAsync(templateContext).ConfigureAwait(false);
        }
        catch (ScriptRuntimeException ex)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': template '{templatePath}' failed to render: {ex.Message}", ex);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        await File.WriteAllTextAsync(outputPath, rendered, cancellationToken).ConfigureAwait(false);

        context.Workflow.Logger.LogInformation(
            "Rendered '{Template}' -> '{Output}'",
            Path.GetFileName(templatePath),
            outputPath);
    }
}
