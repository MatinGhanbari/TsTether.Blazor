; Unshipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
TTG001 | TsTether.Generator | Error | Invalid contract or events interface
TTG002 | TsTether.Generator | Error | Invalid JsContract method return type
TTG003 | TsTether.Generator | Error | Invalid JsEvents method return type
TTG004 | TsTether.Generator | Error | Unsupported type in interop contract
TTG005 | TsTether.Generator | Error | Invalid or conflicting ModulePath
TTG101 | TsTether.Generator | Warning | Possible precision loss for 64-bit integer in JavaScript number
