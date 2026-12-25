using Vilco.Application.Common;
using Vilco.Domain.Projects;

namespace Vilco.UnitTests;

public sealed class ArchitectureTests
{
    [Fact]
    public void Domain_depends_only_on_the_runtime() =>
        Assert.All(
            typeof(Project).Assembly.GetReferencedAssemblies(),
            reference => Assert.StartsWith("System", reference.Name, StringComparison.Ordinal));

    [Fact]
    public void Application_does_not_depend_on_outer_layers() =>
        Assert.DoesNotContain(
            typeof(AccessControl).Assembly.GetReferencedAssemblies(),
            reference => reference.Name is "Vilco.Infrastructure" or "Vilco.Api"
                || reference.Name!.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
                || reference.Name.Contains("SqlServer", StringComparison.Ordinal));
}
