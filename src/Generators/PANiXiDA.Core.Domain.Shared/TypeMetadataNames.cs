namespace PANiXiDA.Core.Domain.Shared;

internal static class TypeMetadataNames
{
    internal const string AggregateRoot = "PANiXiDA.Core.Domain.AggregateRoots.IAggregateRoot";
    internal const string Entity = "PANiXiDA.Core.Domain.Entities.IEntity";
    internal const string EntityBase = "PANiXiDA.Core.Domain.Entities.Entity`1";
    internal const string DomainEvent = "PANiXiDA.Core.Domain.DomainEvents.DomainEvent";
    internal const string Repository = "PANiXiDA.Core.Domain.Abstractions.IRepository`2";
    internal const string Specification = "PANiXiDA.Core.SpecificationPattern.Abstractions.ISpecification`1";
    internal const string Enumerable = "System.Linq.Enumerable";
    internal const string AsyncEnumerable = "System.Collections.Generic.IAsyncEnumerable`1";
    internal const string Task = "System.Threading.Tasks.Task";
    internal const string GenericTask = "System.Threading.Tasks.Task`1";
    internal const string ValueTask = "System.Threading.Tasks.ValueTask";
    internal const string GenericValueTask = "System.Threading.Tasks.ValueTask`1";
    internal const string Enumeration = "PANiXiDA.Core.Domain.Enumerations.Enumeration`1";
    internal const string CompilerGeneratedAttribute = "System.Runtime.CompilerServices.CompilerGeneratedAttribute";
    internal const string GeneratedCodeAttribute = "System.CodeDom.Compiler.GeneratedCodeAttribute";
    internal const string Lazy = "System.Lazy`1";
    internal const string StronglyTypedId = "PANiXiDA.Core.Domain.Identifiers.IStronglyTypedId";
    internal const string ValueObject = "PANiXiDA.Core.Domain.ValueObjects.ValueObject";
    internal const string List = "System.Collections.Generic.List`1";
    internal const string ReadOnlyCollection = "System.Collections.ObjectModel.ReadOnlyCollection`1";
}
