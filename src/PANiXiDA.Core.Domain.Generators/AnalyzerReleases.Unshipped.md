; Unshipped analyzer release

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
PDOMAIN101 | Enumeration | Error | Enumeration and containing types must be partial.
PDOMAIN102 | Enumeration | Error | Enumeration and containing types cannot be file-local.
PDOMAIN201 | ValueObject | Error | Generated value objects and containing types must be partial.
PDOMAIN202 | ValueObject | Error | Generated value objects and containing types cannot be file-local.
PDOMAIN203 | ValueObject | Error | Automatic equality requires public read-only or init-only auto-properties.
PDOMAIN301 | StronglyTypedId | Error | Generated identifier structs and containing types must be partial.
PDOMAIN302 | StronglyTypedId | Error | Generated identifier structs and containing types cannot be file-local.
PDOMAIN001 | DomainState | Warning | Aggregate state must use domain types.
PDOMAIN002 | DomainState | Warning | Entity state must use domain values.
PDOMAIN003 | DomainState | Warning | Domain state must be encapsulated.
PDOMAIN004 | DomainState | Warning | Public domain collections must use read-only types.
PDOMAIN005 | DomainState | Warning | Exposed domain collections must be protected.
PDOMAIN006 | DomainState | Warning | Aggregate roots cannot store aggregate roots.
