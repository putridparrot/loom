// THIS is the template to copy for your own project - not workflow.loom.cs at the repo
// root, which builds Loom from its own source and won't work anywhere else.
//
// This file needs no Loom csproj files nearby: "#:package" pulls the compiled Loom.Core/
// Loom.Tasks assemblies from a NuGet feed by id/version, the same way any other NuGet
// dependency works. Restored from the "local" feed configured in ../../nuget.config while
// Loom isn't published anywhere public yet - swap in a real feed URL (or nuget.org, once
// published there) for actual use from a different repo.
#:package Loom.Core@0.1.0
#:package Loom.Tasks@0.1.0

using Loom.Core;
using Loom.Tasks;

return await new Workflow("ConsumerApp")
    .WithVariable("environment", "dev")
    .Step("Switch appsettings to $(environment)", new TransformConfigTask(), s => s
        .Input("source", "appsettings.json")
        .Input("overlay", "appsettings.$(environment).json")
        .Input("output", "appsettings.generated.json"))
    .Step("Show dotnet version", new ExecTask(), s => s
        .Input("command", "dotnet")
        .Input("arguments", "--version"))
    .RunAsync(args);
