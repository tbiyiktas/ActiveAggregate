using System.Reflection;
using ActiveAggregate.Domain;
using ActiveAggregate.Examples.ExamAttempt.Domain;
using Xunit;

namespace ActiveAggregate.Tests;

public sealed class ArchitectureContractTests
{
    [Fact]
    public void Exam_attempt_domain_does_not_reference_runtime_or_persistence()
    {
        var references = typeof(ExamAttempt).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name)
            .Where(name => name is not null)
            .ToArray();

        Assert.DoesNotContain("ActiveAggregate.Runtime", references);
        Assert.DoesNotContain("ActiveAggregate.Persistence.Json", references);
        Assert.DoesNotContain("ActiveAggregate.Examples.ExamAttempt.Infrastructure", references);
    }

    [Theory]
    [InlineData("RecordAnswer")]
    [InlineData("ClearAnswer")]
    [InlineData("SetFlag")]
    public void Child_entity_mutation_is_not_public(string methodName)
    {
        var method = typeof(AttemptQuestion).GetMethod(
            methodName,
            BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(method);
        Assert.True(method.IsAssembly);
    }

    [Fact]
    public void Child_collection_is_exposed_as_read_only_contract()
    {
        var property = typeof(ExamAttempt).GetProperty(nameof(ExamAttempt.Questions));

        Assert.NotNull(property);
        Assert.Equal(typeof(IReadOnlyCollection<AttemptQuestion>), property.PropertyType);
        Assert.False(property.CanWrite);
    }

    [Fact]
    public void Aggregate_runtime_entry_point_is_not_public()
    {
        var method = typeof(ActiveAggregateRoot<Guid, ExamAttemptCommand>).GetMethod(
            "Execute",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        Assert.NotNull(method);
        Assert.True(method.IsAssembly);
    }
}
