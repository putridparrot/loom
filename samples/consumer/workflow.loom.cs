// THIS is the template to copy for your own project - not workflow.loom.cs at the repo
// root, which builds Loom from its own source and won't work anywhere else.
//
// This file needs no Loom csproj files nearby: "#:package" pulls the compiled Loom.Core/
// Loom.Tasks assemblies (packages LoomRunner.Core/LoomRunner.Tasks) by id/version, the same
// way any other NuGet dependency works. In this repo they restore from the "local" feed in
// ../../nuget.config, after packing them there (see "Packaging" in the README); anywhere
// else they come from nuget.org.
#:package LoomRunner.Core@0.11.0
#:package LoomRunner.Tasks@0.11.0

using Loom.Core;
using Loom.Tasks;

return await new Workflow("ConsumerApp")
    .WithParameter("environment", "Which appsettings overlay to apply", defaultValue: "dev")
    .Step("Switch appsettings to $(environment)", new TransformConfigTask
    {
        Source = "appsettings.json",
        Overlays = ["appsettings.$(environment).json"],
        Output = "appsettings.generated.json",
    })
    .Step("Show dotnet version", new ExecTask { Command = "dotnet", Arguments = ["--version"] })
    .RunAsync(args);
