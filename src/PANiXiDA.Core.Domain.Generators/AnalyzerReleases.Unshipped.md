; Unshipped analyzer release

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
PDOMAIN101 | PDomain | Error | Enumeration and containing types must be partial.
PDOMAIN102 | PDomain | Error | Enumeration and containing types cannot be file-local.
PDOMAIN201 | PDomain | Error | Generated value objects and containing types must be partial.
PDOMAIN202 | PDomain | Error | Generated value objects and containing types cannot be file-local.
PDOMAIN203 | PDomain | Error | Automatic equality requires public read-only or init-only auto-properties.
PDOMAIN301 | PDomain | Error | Generated identifier structs and containing types must be partial.
PDOMAIN302 | PDomain | Error | Generated identifier structs and containing types cannot be file-local.
PDOMAIN001 | PDomain | Warning | Aggregate state must use domain types.
PDOMAIN002 | PDomain | Warning | Entity state must use domain values.
PDOMAIN003 | PDomain | Warning | Domain state must be encapsulated.
PDOMAIN004 | PDomain | Warning | Public domain collections must use read-only types.
PDOMAIN005 | PDomain | Warning | Exposed domain collections must be protected.
PDOMAIN006 | PDomain | Warning | Aggregate roots cannot store aggregate roots.
