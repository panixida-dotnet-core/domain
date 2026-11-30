; Unshipped analyzer release

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
PANENUM001 | Enumeration | Error | Enumeration and containing types must be partial.
PANENUM002 | Enumeration | Error | Enumeration and containing types cannot be file-local.
PANVO001 | ValueObject | Error | Generated value objects and containing types must be partial.
PANVO002 | ValueObject | Error | Generated value objects and containing types cannot be file-local.
PANVO003 | ValueObject | Error | Automatic equality requires public read-only or init-only auto-properties.
PANID001 | StronglyTypedId | Error | Generated identifier structs and containing types must be partial.
PANID002 | StronglyTypedId | Error | Generated identifier structs and containing types cannot be file-local.
PANDOM001 | DomainState | Warning | Aggregate state must use domain types.
PANDOM002 | DomainState | Warning | Entity state must use domain values.
PANDOM003 | DomainState | Warning | Domain state must be encapsulated.
PANDOM004 | DomainState | Warning | Public domain collections must use read-only types.
PANDOM005 | DomainState | Warning | Exposed domain collections must be protected.
PANDOM006 | DomainState | Warning | Aggregate roots cannot store aggregate roots.
