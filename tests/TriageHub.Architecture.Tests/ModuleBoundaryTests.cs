using System.Reflection;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetArchTest.Rules;

namespace TriageHub.Architecture.Tests;

/// <summary>ADR 0002: modules see each other only through <c>Contracts</c>; the host registers each module once.</summary>
public class ModuleBoundaryTests
{
    public static TheoryData<string> Modules => new(Solution.ModuleNames);

    [Fact]
    public void Phase_1_modules_exist()
    {
        string[] expected = ["Ai", "Audit", "Board", "Handover", "Identity", "Integration", "Ops", "Paper", "Registration", "Reporting", "Research", "Rules", "Triage", "Trial"];
        Assert.Equal(expected, Solution.ModuleNames);
    }

    [Fact]
    public void Host_registers_every_module_folder()
    {
        var referenced = Solution.Host.GetReferencedAssemblies()
            .Select(name => name.Name!)
            .Where(name => name.StartsWith(Solution.ModulePrefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        Assert.Equal(Solution.ModuleNames.Select(name => Solution.ModulePrefix + name), referenced);

        var result = Types.InAssembly(Solution.Host)
            .That().HaveName("ModuleRegistration")
            .Should().HaveDependencyOnAll(Solution.ModuleNames.Select(ModuleClass).ToArray())
            .GetResult();
        AssertPasses(result);
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Module_has_registration_extension_methods(string module)
    {
        var type = Solution.Module(module).GetType(ModuleClass(module));
        Assert.NotNull(type);
        Assert.True(type.IsPublic && type.IsAbstract && type.IsSealed, $"{type} must be a public static class");

        var add = type.GetMethod($"Add{module}Module", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceCollection), typeof(IConfiguration)]);
        var map = type.GetMethod($"Map{module}Module", BindingFlags.Public | BindingFlags.Static, [typeof(IEndpointRouteBuilder)]);
        Assert.NotNull(add);
        Assert.NotNull(map);
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Only_contracts_and_the_module_class_are_public(string module)
    {
        var result = Types.InAssembly(Solution.Module(module))
            .That().ArePublic()
            .And().DoNotHaveName($"{module}Module")
            .Should().ResideInNamespace($"{Solution.ModulePrefix}{module}.Contracts")
            .GetResult();
        AssertPasses(result);
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Contracts_do_not_depend_on_internals(string module)
    {
        var result = Types.InAssembly(Solution.Module(module))
            .That().ResideInNamespace($"{Solution.ModulePrefix}{module}.Contracts")
            .ShouldNot().HaveDependencyOn($"{Solution.ModulePrefix}{module}.Internal")
            .GetResult();
        AssertPasses(result);
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Nothing_outside_a_module_uses_its_internals(string module)
    {
        var result = Types.InAssemblies(Solution.AllExcept(module))
            .ShouldNot().HaveDependencyOn($"{Solution.ModulePrefix}{module}.Internal")
            .GetResult();
        AssertPasses(result);
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Only_the_host_registers_a_module(string module)
    {
        var others = Solution.AllExcept(module).Where(assembly => assembly != Solution.Host);
        var result = Types.InAssemblies(others)
            .ShouldNot().HaveDependencyOn(ModuleClass(module))
            .GetResult();
        AssertPasses(result);
    }

    [Fact]
    public void Modules_and_building_blocks_do_not_depend_on_the_host()
    {
        var result = Types.InAssemblies(Solution.ModuleNames.Select(Solution.Module).Append(Solution.BuildingBlocks))
            .ShouldNot().HaveDependencyOn("TriageHub.Api")
            .GetResult();
        AssertPasses(result);
    }

    [Fact]
    public void Building_blocks_do_not_depend_on_modules()
    {
        var result = Types.InAssembly(Solution.BuildingBlocks)
            .ShouldNot().HaveDependencyOn(Solution.ModulePrefix.TrimEnd('.'))
            .GetResult();
        AssertPasses(result);
    }

    /// <summary>ADR 0013, ADR 0029: AI never sets or changes a zone, so triage and the rule engine cannot even see the AI module.</summary>
    [Theory]
    [InlineData("Triage")]
    [InlineData("Rules")]
    public void Triage_and_the_rule_engine_never_reference_the_ai_module(string module)
    {
        Assert.DoesNotContain(Solution.Module(module).GetReferencedAssemblies(), name => name.Name == Solution.ModulePrefix + "Ai");
        var result = Types.InAssembly(Solution.Module(module))
            .ShouldNot().HaveDependencyOnAny(Solution.ModulePrefix + "Ai", "Microsoft.Extensions.AI")
            .GetResult();
        AssertPasses(result);
    }

    [Fact]
    public void No_mediator_mapper_or_bus_libraries()
    {
        var result = Types.InAssemblies(Solution.AllExcept(module: ""))
            .ShouldNot().HaveDependencyOnAny("MediatR", "AutoMapper", "MassTransit")
            .GetResult();
        AssertPasses(result);
    }

    private static string ModuleClass(string module) => $"{Solution.ModulePrefix}{module}.{module}Module";

    private static void AssertPasses(NetArchTest.Rules.TestResult result) =>
        Assert.True(result.IsSuccessful, "Breaking types: " + string.Join(", ", result.FailingTypeNames ?? []));
}
