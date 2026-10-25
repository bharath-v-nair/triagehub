using System.Reflection;

namespace TriageHub.Architecture.Tests;

/// <summary>Finds the host, the building blocks and every module folder under <c>src/Modules</c>.</summary>
internal static class Solution
{
    public const string ModulePrefix = "TriageHub.Modules.";

    public static readonly string Root = FindRoot();

    public static IReadOnlyList<string> ModuleNames { get; } =
        Directory.GetDirectories(Path.Combine(Root, "src", "Modules"))
            .Select(path => Path.GetFileName(path)!)
            .Order(StringComparer.Ordinal)
            .ToArray();

    public static Assembly Host => typeof(Program).Assembly;

    public static Assembly BuildingBlocks => Assembly.Load("TriageHub.BuildingBlocks");

    public static Assembly Module(string name) => Assembly.Load(ModulePrefix + name);

    public static IEnumerable<Assembly> AllExcept(string module) =>
        ModuleNames.Where(name => name != module).Select(Module).Append(BuildingBlocks).Append(Host);

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TriageHub.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("TriageHub.slnx not found above the test output folder.");
    }
}
