# Closed hierarchies and union types (C# 15 / .NET 11)

**Status: `future` — do not use or recommend yet.** C# 15 shipped with
.NET 11, GA on **2026-11-10**. GeoAssets stays on **.NET 10 (LTS) / C# 14**;
adoption is deferred to **.NET 12 (LTS)** and re-evaluated at .NET 12 RC1
(~September 2027). Evaluation: Jira XD01-25 (2026-12-04).

**Sources (official)**:
- [What's new in C# 15](https://learn.microsoft.com/dotnet/csharp/whats-new/csharp-15)
- [`closed` modifier](https://learn.microsoft.com/dotnet/csharp/language-reference/keywords/closed)
- [Union types](https://learn.microsoft.com/dotnet/csharp/language-reference/builtin-types/union)
- [.NET support policy](https://dotnet.microsoft.com/platform/support/policy/dotnet-core)
  — .NET 11 is **STS**, end of support 2028-11-14; .NET 10 is **LTS**, end of
  support **also 2028-11-14**. Moving to 11 buys no support time.

**Closed enums did not ship in C# 15.** The pre-GA article this file used to
cite listed them as a third feature; they are not in the language. A wire
enum still needs its defensive `_ => throw` arm.

## The problem

C# had only `abstract` (open to any assembly) or `sealed` (closed to all).
An exhaustive `switch` over an abstract hierarchy always needs a `_` arm,
because the compiler can't prove no other assembly added a subtype — so a
new subtype fails at run time, not at compile time.

## `closed` hierarchies (as shipped)

```csharp
public closed class Shape { }
public sealed class Circle : Shape { }
public sealed class Square : Shape { }

static double Area(Shape s) => s switch { Circle c => …, Square q => … }; // no _ arm
```

- Classes and record classes only. Implicitly `abstract`; can't be combined
  with `sealed`, `static` or `abstract`. Contextual keyword (`@closed`
  escapes a naming collision).
- Direct subtypes must be in the **same assembly and module**. **Not
  transitive**: a non-sealed child stays open unless it is `closed` too.
- A derived class's type parameters must all be used in its base type.
- **Only switch *expressions* are checked.** A missing case is **CS8509**, a
  warning — an error here only because of `TreatWarningsAsErrors`.
  A switch *statement* with a missing case compiles silently, exactly as
  today. A nullable input still needs a `null` arm.
- The compiler marks the type with
  `System.Runtime.CompilerServices.IsClosedTypeAttribute` (in the .NET 11
  BCL). Targeting net10.0 with `LangVersion` 15 fails with
  `CS0656 … IsClosedTypeAttribute..ctor` unless the attribute is
  polyfilled (see *Polyfill path* below).

## `union` types (as shipped)

```csharp
public union Pet(Cat, Dog);
static string Name(Pet p) => p switch { Cat c => c.Name, Dog d => d.Name };
```

- For a closed set of **unrelated** types. Compiles to a struct marked
  `[System.Runtime.CompilerServices.Union]` implementing `IUnion`, holding
  the value as `object? Value` — value-type cases are boxed.
- Pattern matching unwraps the value. No instance fields or auto-properties
  in the declaration.
- `default(Pet)` holds no case: a switch without a `null` arm throws
  `SwitchExpressionException` on it. Diagnostics: CS8509 (missing case),
  CS8121 / CS8655 (pattern can't match / unhandled null).
- A hand-written type with `[Union]` is recognized too (no boxing).
- `UnionAttribute` and `IUnion` live in the .NET 11 runtime; on net10.0 the
  build fails with `CS0518 IUnion` / `CS0656 UnionAttribute..ctor` without a
  polyfill.

## Decision rule (once adoptable)

- Cases **share a conceptual identity** → `closed` hierarchy.
- Cases are **unrelated types** composed for one purpose → `union`.
- An extension point for **consumers you don't control** (plugins) → keep
  plain `abstract`.
- `closed` only pays where a **switch expression** over the hierarchy
  exists, or is written as part of the change. Converting a statement switch
  to an expression is what turns the gap into a compile error.

## GeoAssets candidates (XD01-25 sweep)

| Candidate | Shape | Switches today | What `closed`/`union` would add |
|---|---|---|---|
| `GeoGeometry` → `GeoPoint`, `GeoLineString`, `GeoPolygon`, **`GeoRawGeometry`** (`core/GeoAssets.Core/Models/Geometry/`) | closed hierarchy, all in Core | `GeoGeometryConverter.Write`: statement switch with **no default** — a new subtype silently writes nothing. `FileGeodatabaseExportService.BuildOgrGeometry`: partial by design (`default: throw`). | Real, but only after `Write` becomes a switch expression. Rewritten today as a switch expression with `_ => throw new UnreachableException()`, it already fails loudly. Low value: the set is stable, and `GeoRawGeometry` (XD01-430) absorbs every other GeoJSON type. |
| `MenuItemBase` → `MenuSectionItem`, `MenuLeafItem`, `MenuGroupItem` (`core/GeoAssets.Core/Navigation/`) | hierarchy; verticals and tests derive from level-2 types | `NavMenu.razor`: statement switch | None. Can close only the root (`MenuLeafItem` is subclassed outside Core, e.g. the tests' abstract dummy item). |
| `OrderActionOutcome` (`core/GeoAssets.Workflow/Orders/`) | sealed record, `Kind` enum + nullable fields per kind | `OrderActionResults`: switch on `Kind` with `outcome.Verdict!` and `_ => throw` | **Best future candidate**: a closed record hierarchy removes the `!` and the throw arm. A redesign, not a keyword. |
| `TargetLedgerEvent` (`core/GeoAssets.Workflow/Notifications/`) | three sealed records | none | None until something switches over it. |
| `InProcessIntegrationRoute` | route records | none | None. |
| 31 `_ => throw` arms over enums (e.g. `AssetMutationBatchApplier`: `MutationKind`, `AssetGeometrySnapshot.Kind`) | wire enums | switch expressions | None — closed enums didn't ship, and wire values need the arm anyway. |
| `union` fits | — | — | None found: no API returns "one of several unrelated types" today. |

## .NET 11 migration findings (throwaway spike, 2026-12-04)

Full solution on net11.0 + C# 15, GA packages only (no prereleases):

- **Packages**: EF Core / ASP.NET Core / Extensions / Npgsql / `System.*`
  11.0.0, `Microsoft.Maui.Controls` 11.0.10, NetAnalyzers 11.0.100,
  `Microsoft.OpenApi` 3.x, `SQLitePCLRaw.bundle_e_sqlite3` 3.x,
  Microsoft.Identity.Web 4.18 / Identity.Client 4.93 (needed to drop the
  `System.Security.Cryptography.Pkcs` advisory pins); 26 package references
  become NU1510 (now in the framework) and must go.
- **New diagnostics under `/warnaserror`: ~240** — BL0012 (61), BL0016 (58),
  BL0013 (4) from ASP.NET Core 11's Blazor analyzers; CA2026 (31+), MA0005
  (24+, from `[.. ]` into `TheoryData`), CA1307 (23+), CA2016 (13),
  MA0074 (10), CA2027 (3), CS0618 (2, `ExecuteSqlInterpolatedAsync`).
- **One EF Core 11 compile break**: `IIndex.Properties` is
  `IPropertyBase` (`MovedTableCatalog`).
- **Runtime behaviour change — `(decimal)double` is exact on .NET 11**:
  `(decimal)0.2d` is `0.2` on .NET 10 (rounded to 15 significant digits)
  and `0.2000000000000000111022302463` on .NET 11. The SDK 11 compiler
  folds constant conversions the same new way **even when targeting
  net10.0**. It broke
  `CompensationCalculator` (ANEEL continuity compensation: `350.0000000000000055…`
  instead of `350`). Any adoption must round or avoid every `double` →
  `decimal` conversion first.
- **Tests**: everything else passed (~17,000 tests, Testcontainers suites
  included; one feature-cache replica timeout passed on re-run). The one
  other failure was a container image pinned to SDK 10.0.404
  (`LinuxNativeProviderChecksTests`). Dockerfiles (`sdk:10.0.404`,
  `aspnet:10.0.15`) and CI (`dotnet-version: '10.x'`) need bumps; the
  `sdk:11.0` / `aspnet:11.0` images exist.
- **MAUI**: net11.0-android needs the Android API 37 platform (XA5207) —
  not verified here.

## Polyfill path (net10.0 + `LangVersion` 15)

Declaring `IsClosedTypeAttribute` (and, for unions, `UnionAttribute` +
`IUnion`) under `System.Runtime.CompilerServices` lets the SDK 11 compiler
emit C# 15 for net10.0, across assemblies too. It works, but it is an
**unsupported** combination (C# 15 is supported only on .NET 11), still
requires SDK 11 on every machine, CI agent and Docker build stage, and
brings the compiler's constant-folding change above. Under SDK 11 the
solution on net10.0 also gets **74 new diagnostics** (CA2026, CA2027 from
the SDK-bundled analyzers; MA0005) — the gatekeeper fails at Stage 20.
Not recommended.

In the spike, `closed` on `GeoGeometry` plus `GeoGeometryConverter.Write` as
a switch expression did what it promises: adding a subtype made the build
fail with `GeoGeometryConverter.cs: error CS8509 … the pattern
'GeoProbeGeometry' is not covered`.

## Why not now

1. No existing switch **expression** over a class hierarchy gains anything;
   the one silent gap (`GeoGeometryConverter.Write`) is fixable today with
   a switch expression and an `UnreachableException` arm.
2. Closed enums — where most of the repo's `_ => throw` arms are — didn't
   ship.
3. .NET 11 (STS) ends support on the same day as .NET 10 (LTS); the
   migration costs ~240 diagnostics, package-major bumps and a money-arithmetic
   behaviour change, for no support time.

Revisit at .NET 12 RC1: redo the spike on net12.0, start with
`OrderActionOutcome` and `GeoGeometry`, and check whether closed enums have
shipped.
