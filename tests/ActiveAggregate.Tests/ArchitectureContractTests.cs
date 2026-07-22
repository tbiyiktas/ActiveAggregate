using System.Reflection;
using ActiveAggregate.Domain;
using ActiveAggregate.Examples.ExamAttempt.Domain;
using ActiveAggregate.Runtime;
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

    [Fact]
    public void Project_dependencies_follow_clean_direction()
    {
        AssertReferences(
            typeof(ActiveAggregateRoot<,>).Assembly,
            allowedReferences: []);

        AssertReferences(
            typeof(ICommandDispatcher<,>).Assembly,
            allowedReferences: ["ActiveAggregate.Domain"]);

        AssertReferences(
#pragma warning disable CS0618
            typeof(ActiveAggregate.Persistence.Json.JsonFileAtomicAggregateStore<,,>).Assembly,
#pragma warning restore CS0618
            allowedReferences: ["ActiveAggregate.Domain", "ActiveAggregate.Runtime"]);

        AssertReferences(
            typeof(ActiveAggregate.Persistence.Sqlite.SqliteAtomicAggregateStore<,,>).Assembly,
            allowedReferences: ["ActiveAggregate.Domain", "ActiveAggregate.Runtime"]);

        AssertReferences(
            typeof(ExamAttempt).Assembly,
            allowedReferences: ["ActiveAggregate.Domain"]);

        AssertReferences(
            typeof(ActiveAggregate.Examples.ExamAttempt.Infrastructure.ExamAttemptSnapshotCodec).Assembly,
            allowedReferences: [
                "ActiveAggregate.Domain",
                "ActiveAggregate.Runtime",
                "ActiveAggregate.Examples.ExamAttempt.Domain"]);
    }

    [Fact]
    public void Public_dispatcher_contract_does_not_accept_trusted_envelope()
    {
        var publicDispatchParameters = typeof(ICommandDispatcher<Guid, ExamAttemptCommand>)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Where(method => method.Name == nameof(ICommandDispatcher<Guid, ExamAttemptCommand>.DispatchAsync))
            .Select(method => method.GetParameters().First().ParameterType)
            .ToArray();

        Assert.Single(publicDispatchParameters);
        Assert.Equal(
            typeof(UnstampedAggregateCommand<Guid, ExamAttemptCommand>),
            publicDispatchParameters.Single());
    }

    [Fact]
    public void Concrete_dispatcher_trusted_envelope_dispatch_is_not_public()
    {
        var publicEnvelopeDispatch = typeof(ActiveAggregateDispatcher<ExamAttempt, Guid, ExamAttemptCommand>)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Where(method => method.Name == nameof(ICommandDispatcher<Guid, ExamAttemptCommand>.DispatchAsync))
            .Any(method => method.GetParameters().FirstOrDefault()?.ParameterType ==
                typeof(AggregateCommandEnvelope<Guid, ExamAttemptCommand>));

        Assert.False(publicEnvelopeDispatch);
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

    private static void AssertReferences(Assembly assembly, IReadOnlyCollection<string> allowedReferences)
    {
        var activeAggregateReferences = assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name)
            .Where(name => name != null && name.StartsWith("ActiveAggregate.", StringComparison.Ordinal))
            .Cast<string>()
            .ToArray();

        foreach (var reference in activeAggregateReferences)
        {
            Assert.Contains(reference, allowedReferences);
        }
    }
}
