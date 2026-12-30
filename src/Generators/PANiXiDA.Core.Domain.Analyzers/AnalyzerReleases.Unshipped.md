; Unshipped analyzer release

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
PDOMAIN001 | PDomain | Warning | Aggregate state must use domain types.
PDOMAIN002 | PDomain | Warning | Entity state must use domain values.
PDOMAIN003 | PDomain | Warning | Domain state must be encapsulated.
PDOMAIN004 | PDomain | Warning | Public domain collections must use read-only types.
PDOMAIN005 | PDomain | Warning | Exposed domain collections must be protected.
PDOMAIN006 | PDomain | Warning | Aggregate roots cannot store aggregate roots.
PDOMAIN007 | PDomain | Warning | Value object state must be immutable.
PDOMAIN008 | PDomain | Warning | Enumeration state must be immutable.
PDOMAIN009 | PDomain | Warning | Domain event state must be immutable.
PDOMAIN010 | PDomain | Warning | Strongly typed ID state must be immutable.
PDOMAIN011 | PDomain | Warning | Repository signatures must use domain types.
PDOMAIN012 | PDomain | Warning | Entity and aggregate methods must accept domain types.
PDOMAIN013 | PDomain | Warning | Value object and enumeration properties must be get-only.
PDOMAIN014 | PDomain | Warning | Strongly typed ID constructors must be private.
PDOMAIN015 | PDomain | Warning | Strongly typed ID properties must be get-only.
PDOMAIN016 | PDomain | Warning | Do not create default strongly typed IDs.
PDOMAIN017 | PDomain | Warning | Strongly typed IDs must use their factories.
PDOMAIN018 | PDomain | Warning | Concrete domain classes must be sealed.
PDOMAIN019 | PDomain | Warning | Domain events must use scalar payloads.
PDOMAIN020 | PDomain | Warning | Domain static state must be immutable.
PDOMAIN021 | PDomain | Warning | Domain object constructors must be private.
PDOMAIN022 | PDomain | Warning | Entities must follow their owner's layout.
PDOMAIN023 | PDomain | Warning | Value objects must be located under their owner.
PDOMAIN024 | PDomain | Warning | Enumerations must be located under their owner or in Common.
PDOMAIN025 | PDomain | Warning | Domain events must be located in an Events folder and namespace.
PDOMAIN026 | PDomain | Warning | Repositories must be located in Domain abstractions.
PDOMAIN027 | PDomain | Warning | Repositories must match the plural name of the aggregate root.
PDOMAIN028 | PDomain | Warning | Aggregate roots must be located in their plural folder and namespace.
PDOMAIN029 | PDomain | Warning | Strongly typed IDs must match their owner and its layout.
PDOMAIN030 | PDomain | Warning | Checks compiled Domain abstraction types and their authored source layout.
PDOMAIN031 | PDomain | Warning | Classes in ValueObjects, Policies and Specifications must be public.
