# PANiXiDA.Core.Domain

[![CI](https://github.com/panixida-dotnet-core/domain/actions/workflows/ci.yml/badge.svg)](https://github.com/panixida-dotnet-core/domain/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/PANiXiDA.Core.Domain.svg)](https://www.nuget.org/packages/PANiXiDA.Core.Domain)
[![NuGet downloads](https://img.shields.io/nuget/dt/PANiXiDA.Core.Domain.svg)](https://www.nuget.org/packages/PANiXiDA.Core.Domain)
[![Target Framework](https://img.shields.io/badge/target-net10.0-512BD4)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/github/license/panixida-dotnet-core/domain.svg)](LICENSE)

`PANiXiDA.Core.Domain` provides small, reusable domain model building blocks for .NET applications that use Domain-Driven Design patterns.

The package contains base abstractions for strongly typed identifiers, entities, aggregate roots, aggregate repositories, domain events, value objects, and extensible enumerations. It is intentionally lightweight and does not require runtime configuration or infrastructure dependencies.

## Installation

### Package Manager

```bash
dotnet add package PANiXiDA.Core.Domain
```

### PackageReference

```xml
<ItemGroup>
  <PackageReference Include="PANiXiDA.Core.Domain" Version="5.0.*" />
</ItemGroup>
```

## Requirements

- .NET 10
- Nullable reference types enabled in consuming projects is recommended

## Features

- Strongly typed `Entity<TId>` base class and non-generic `IEntity` contract.
- `AggregateRoot<TId>` base class and non-generic `IAggregateRoot` contract with domain event collection support.
- `IStronglyTypedId` contract for domain identifiers backed by `Guid` values.
- `IRepository<TId, TAggregateRoot>` contract for loading and persisting aggregate roots.
- `DomainEvent` base record with generated version 7 `Guid` identifiers and UTC timestamps.
- `IMessage` marker in `PANiXiDA.Core.Domain.Abstractions`, inherited by `IDomainEvent`.
- `ValueObject` base class with component-based equality.
- `Enumeration<TEnumeration>` base class for smart enum-style domain concepts.
- Deterministic lookup behavior for enumeration values by identifier or name.
- Source-generated enumeration lookups, value object methods, and identifier string representations.
- Compiler diagnostics and code fixes for domain conventions.

## Namespaces

```csharp
using PANiXiDA.Core.Domain.Abstractions;
using PANiXiDA.Core.Domain.AggregateRoots;
using PANiXiDA.Core.Domain.DomainEvents;
using PANiXiDA.Core.Domain.Entities;
using PANiXiDA.Core.Domain.Enumerations;
using PANiXiDA.Core.Domain.Identifiers;
using PANiXiDA.Core.Domain.ValueObjects;
```

## Source Generation

Source generators are included in the package. Reference it directly in each
project declaring generated types. Declare the type and any containing types as
`partial`; file-local types are not supported. Constructors, factories, and
validation are written manually.

With project references, reference `PANiXiDA.Core.Domain.SourceGenerators` and
`PANiXiDA.Core.Domain.Shared` as analyzers with `OutputItemType="Analyzer"` and
`ReferenceOutputAssembly="false"`. Add the same reference to
`PANiXiDA.Core.Domain.Analyzers` for diagnostics.

## Domain conventions

Reference the package directly in each project you want to analyze. The domain
analyzers check architecture conventions at compile time and report warnings by
default. In assemblies whose names end in `.Domain`, the project conventions
for immutable domain state, sealed classes, event payloads, static state, and
constructors also cover source-generated declarations. Domain event payloads
must be scalar, so an immutable collection can still violate the payload rule.
`PDOMAIN031` requires public classes in the `ValueObjects`, `Policies` and
`Specifications` namespaces and their subnamespaces in each `.Domain` assembly.
Location rules check names, namespaces, and declaration files relative to the
project directory. Repository placement is checked in production projects
that load the analyzer. Identifiers for owners in other
modules are checked for local name, placement, and usage. Verifying that the
external owner exists requires a separate check across the modules.

The package exposes `IsTestProject` and `IsTestingPlatformApplication` to Roslyn.
When either is `true`, state, architecture, and project convention checks are
skipped. Source generation and partial declaration checks still run.

To treat diagnostics as errors, configure the `PDomain` category in `.editorconfig`.

```ini
[*.cs]
dotnet_analyzer_diagnostic.category-pdomain.severity = error
```

Apply available fixes in the IDE or run `dotnet format analyzers` from the
solution root. Use `dotnet format analyzers --verify-no-changes` to verify
formatter changes and `dotnet build` to enforce diagnostics configured as
errors.

## Strongly Typed Identifier

Use `IStronglyTypedId` to distinguish domain identifiers from raw `Guid` values while keeping the underlying value type consistent.
The examples use a project named `Shop.Domain`.

**`Orders/Entities/Customers/CustomerId.cs`**

```csharp
using PANiXiDA.Core.Domain.Identifiers;

namespace Shop.Domain.Orders.Entities.Customers;

public readonly partial record struct CustomerId : IStronglyTypedId
{
    private CustomerId(Guid value)
    {
        Value = value;
    }

    public Guid Value { get; }

    public static CustomerId New()
    {
        return new CustomerId(Guid.CreateVersion7());
    }
}
```

For partial structs and record structs, the generator adds `ToString()` returning
`Value.ToString()`. An explicitly written `ToString()` takes precedence.

## Entity

Use `Entity<TId>` for domain objects identified by a stable value.
The identifier type must be a value type that implements `IStronglyTypedId`.
The `IEntity` contract is intentionally non-generic and does not expose identifiers; `Id` remains available on `Entity<TId>` implementations.

**`Orders/Entities/Customers/ValueObjects/CustomerName.cs`**

```csharp
using PANiXiDA.Core.Domain.ValueObjects;

namespace Shop.Domain.Orders.Entities.Customers.ValueObjects;

public sealed partial class CustomerName : ValueObject
{
    private CustomerName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public static CustomerName Create(string value) => new(value);
}
```

**`Orders/Entities/Customers/Customer.cs`**

```csharp
using PANiXiDA.Core.Domain.Entities;

using Shop.Domain.Orders.Entities.Customers.ValueObjects;

namespace Shop.Domain.Orders.Entities.Customers;

public sealed class Customer : Entity<CustomerId>
{
    private Customer(CustomerId id, CustomerName name)
        : base(id)
    {
        ArgumentNullException.ThrowIfNull(name);

        Name = name;
    }

    public CustomerName Name { get; private set; }

    public static Customer Create(CustomerId id, CustomerName name) => new(id, name);

    public void Rename(CustomerName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        Name = name;
    }
}
```

## Aggregate Root and Domain Events

Use `AggregateRoot<TId>` when an entity is the consistency boundary for a domain model and needs to collect domain events.
Its identifier type must be a value type that implements `IStronglyTypedId`.
The `IAggregateRoot` contract is intentionally non-generic and does not expose identifiers; `Id` remains available on `AggregateRoot<TId>` implementations.

**`Orders/OrderId.cs`**

```csharp
using PANiXiDA.Core.Domain.Identifiers;

namespace Shop.Domain.Orders;

public readonly partial record struct OrderId : IStronglyTypedId
{
    private OrderId(Guid value)
    {
        Value = value;
    }

    public Guid Value { get; }

    public static OrderId New()
    {
        return new OrderId(Guid.CreateVersion7());
    }
}
```

**`Orders/Order.cs`**

```csharp
using PANiXiDA.Core.Domain.AggregateRoots;

using Shop.Domain.Orders.Events;
using Shop.Domain.Orders.ValueObjects;

namespace Shop.Domain.Orders;

public sealed class Order : AggregateRoot<OrderId>
{
    private OrderStartState _startState = OrderStartState.Create(false);

    private Order(OrderId id)
        : base(id)
    {
    }

    public bool IsStarted => _startState.Value;

    public static Order Create(OrderId id) => new(id);

    public void Start()
    {
        if (IsStarted)
        {
            return;
        }

        _startState = OrderStartState.Create(true);

        AddDomainEvent(new OrderStarted(Id.Value));
    }
}
```

**`Orders/ValueObjects/OrderStartState.cs`**

```csharp
using PANiXiDA.Core.Domain.ValueObjects;

namespace Shop.Domain.Orders.ValueObjects;

public sealed partial class OrderStartState : ValueObject
{
    private OrderStartState(bool value)
    {
        Value = value;
    }

    public bool Value { get; }

    public static OrderStartState Create(bool value) => new(value);
}
```

**`Orders/Events/OrderStarted.cs`**

```csharp
using PANiXiDA.Core.Domain.DomainEvents;

namespace Shop.Domain.Orders.Events;

public sealed record OrderStarted(Guid OrderId) : DomainEvent;
```

Domain events are stored inside the aggregate root until the application layer reads and clears them.

```csharp
Order order = Order.Create(OrderId.New());
order.Start();

IReadOnlyCollection<DomainEvent> domainEvents = order.GetDomainEvents();

order.ClearDomainEvents();
```

`DomainEvent` assigns:

- `Id` with `Guid.CreateVersion7()`;
- `OccurredOnUtc` with `DateTimeOffset.UtcNow`.

The package only stores domain events. It does not dispatch, publish, persist, or serialize them.

## Repository Abstraction Ownership

Use `IRepository<TId, TAggregateRoot>` as the base contract for a repository that works with an aggregate root.
The identifier type must be a value type that implements `IStronglyTypedId`.

**`Orders/Abstractions/IOrdersRepository.cs`**

```csharp
using PANiXiDA.Core.Domain.Abstractions;

namespace Shop.Domain.Orders.Abstractions;

public interface IOrdersRepository : IRepository<OrderId, Order>
{
}
```

Use asynchronous `GetByIdAsync` to load an aggregate root. Synchronous `Add`, `Update`, and `Delete` register pending changes.

The persistence adapter is responsible for saving registered changes.

## Value Object

Use `ValueObject` for immutable concepts where equality is based on values instead of identity.

**`Orders/ValueObjects/Money.cs`**

```csharp
using PANiXiDA.Core.Domain.ValueObjects;

namespace Shop.Domain.Orders.ValueObjects;

public sealed partial class Money : ValueObject
{
    private Money(decimal amount, string currency)
    {
        Amount = amount;
        Currency = currency;
    }

    public decimal Amount { get; }

    public string Currency { get; }

    public static Money Create(decimal amount, string currency) => new(amount, currency);
}
```

```csharp
Money first = Money.Create(10m, "USD");
Money second = Money.Create(10m, "USD");

bool areEqual = first == second;
string text = first.ToString();
```

Here, `text` is `Money { Amount = 10, Currency = USD }`.

Value object equality uses:

- the same runtime type;
- the ordered sequence returned by `GetEqualityComponents()`.

For partial value objects, the generator supplies `GetEqualityComponents()` and
`ToString()`. Components are public instance auto-properties with a public getter
and either no setter or an `init` accessor, including inherited properties.
Fields, indexers, mutable properties, and computed getters are excluded.

Override either method to customize it independently; manual overrides, including
inherited ones, take precedence. For example, generate equality with custom text:

**`Orders/ValueObjects/Email.cs`**

```csharp
using PANiXiDA.Core.Domain.ValueObjects;

namespace Shop.Domain.Orders.ValueObjects;

public sealed partial class Email : ValueObject
{
    private Email(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static Email Create(string value) => new(value);

    public override string ToString() => Value;
}
```

Generated `ToString()` prints component names and values using invariant formatting.
With manual `GetEqualityComponents()`, labels are `[0]`, `[1]`, etc.
If there are no eligible auto-properties, implement `GetEqualityComponents()` explicitly.

## Enumeration

Use `Enumeration<TEnumeration>` for stable, named domain values that need behavior and lookup methods.

**`Orders/Enumerations/OrderStatus.cs`**

```csharp
using PANiXiDA.Core.Domain.Enumerations;

namespace Shop.Domain.Orders.Enumerations;

public sealed partial class OrderStatus : Enumeration<OrderStatus>
{
    public static readonly OrderStatus Draft = new(1, "Draft", rank: 10);
    public static readonly OrderStatus Submitted = new(2, "Submitted", rank: 20);
    public static readonly OrderStatus Cancelled = new(3, "Cancelled");

    private OrderStatus(int id, string name, int? rank = null)
        : base(id, name, rank)
    {
    }
}
```

```csharp
OrderStatus submitted = OrderStatus.FromId(2);
OrderStatus cancelled = OrderStatus.FromName("Cancelled");

bool found = OrderStatus.TryFromName(" Submitted ", out OrderStatus? status);
IReadOnlyList<OrderStatus> allStatuses = OrderStatus.GetAll();
```

The generator adds `GetAll`, `FromId`, `FromName`, `TryFromId`, and `TryFromName`
directly to the partial class. Declare values as public static readonly fields.
Do not call lookup methods from static field initializers or declare methods with
the same signatures as the generated methods.

Enumeration behavior:

- `GetAll()` returns public static values declared on the concrete type ordered by `Id`.
- `FromId(int)` and `FromName(string)` return a value or throw `InvalidOperationException`.
- `TryFromId(int, out TEnumeration?)` returns `false` when no value exists.
- `FromName(string)` and `TryFromName(string, out TEnumeration?)` share the same lookup and trim surrounding whitespace.
- `TryFromName` returns `false` for null, empty, whitespace, or unknown names; `FromName` throws `InvalidOperationException` in each of these cases.
- Names are compared with `StringComparer.Ordinal`.
- Duplicate identifiers or names throw `InvalidOperationException` on first use.
- The generator adds `EnumerationValueAttribute` to the class for each public static readonly field of the enumeration type whose direct constructor call supplies a constant `id` (int), `displayName` (string) or `rank` (int or nullable int). Check `HasId` to distinguish an unknown ID from zero. Roslyn consumers can read `Id` from the named arguments.
- `Rank` is optional sort metadata for consumers. It defaults to `null`, and multiple values can share the same rank.
- Equality and ordering are based on identifiers within the concrete enumeration type.

## Configuration

The package does not require runtime configuration, environment variables, external services, or dependency injection registration.

## Development

### Restore

```bash
dotnet restore
```

### Format

Build the solution before formatting so generated members are available.

```bash
dotnet build --no-restore
dotnet format
```

### Build

```bash
dotnet build --configuration Release
```

### Test

```bash
dotnet test --configuration Release
```

The source generator tests share a project with folders for enumerations,
strongly typed IDs, and value objects. The analyzer, code fix, and runtime suites
have their own projects.

### Test with Coverage

To collect coverage for one suite, run its project directly. CI collects and
combines reports from all suites.

```bash
dotnet test --project tests/Generators/PANiXiDA.Core.Domain.Analyzers.UnitTests --configuration Release --coverage --coverage-output-format xml --coverage-output coverage.xml --results-directory TestResults
```

### Pack

```bash
dotnet pack --configuration Release
```

### Continuous integration

Every pull request and push to `main` runs formatting, tests, and mandatory
SonarQube analysis. Publishing from `main` starts only after the SonarQube
Quality Gate succeeds.

## Repository Layout

`PANiXiDA.Core.Domain.Shared` provides declaration checks and diagnostic
definitions to `Analyzers` and `SourceGenerators`.

```text
.
|-- src/
|   |-- Generators/
|   |   |-- PANiXiDA.Core.Domain.Analyzers/
|   |   |-- PANiXiDA.Core.Domain.CodeFixes/
|   |   |-- PANiXiDA.Core.Domain.Shared/
|   |   `-- PANiXiDA.Core.Domain.SourceGenerators/
|   `-- PANiXiDA.Core.Domain/
|-- tests/
|   |-- Generators/
|   |   |-- PANiXiDA.Core.Domain.Analyzers.UnitTests/
|   |   |-- PANiXiDA.Core.Domain.CodeFixes.UnitTests/
|   |   `-- PANiXiDA.Core.Domain.SourceGenerators.UnitTests/
|   `-- PANiXiDA.Core.Domain.UnitTests/
|-- Directory.Build.props
|-- Directory.Build.targets
|-- Directory.Packages.props
|-- global.json
|-- version.json
|-- LICENSE
`-- README.md
```

## Package Metadata

- Package ID: `PANiXiDA.Core.Domain`
- Target framework: `net10.0`
- Repository: `https://github.com/panixida-dotnet-core/domain`
- License: Apache-2.0
- Versioning: Nerdbank.GitVersioning

## License

This project is licensed under the Apache-2.0 license.

See the [LICENSE](LICENSE) file for details.

## Maintainers

Maintained by PANiXiDA.
