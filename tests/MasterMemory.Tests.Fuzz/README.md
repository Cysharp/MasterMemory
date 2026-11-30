# MasterMemory.Tests.Fuzz

Coverage-guided fuzzing of the lookups (`FindBy` / `TryFindBy` / `FindClosestBy` / `FindRangeBy`, the searches under them, and the `RangeView` they return) with SharpFuzz + libFuzzer.

The fuzz targets live in `MasterMemory.Tests.Fuzz.Target` (`FindFuzzTargets`). Each one turns its input into a table and a list of keys, asks the table every kind of lookup for every key, and compares each answer with what a linear pass over the rows gives. A wrong answer throws `FindMismatchException`, so a finding is "a lookup answered wrongly", not only "something crashed".

There are two tiers over the same targets:

- `FindFuzzTest` in `MasterMemory.Tests` runs every target on the seeds and on 3,000 inputs from a fixed random sequence. It is an ordinary test and runs with the others.
- This project is the escalation: the same targets under libFuzzer, with execution feedback steering the inputs. Run it before a release, and after any change to the searches or to the generated lookups.

## Run

```powershell
# everything, until Ctrl+C
pwsh tests/MasterMemory.Tests.Fuzz/fuzz.ps1

# bounded run
pwsh tests/MasterMemory.Tests.Fuzz/fuzz.ps1 -MaxTotalTimeSec 600

# one target: FUZZ_TARGET is an exact target name, a substring, or an index
pwsh tests/MasterMemory.Tests.Fuzz/fuzz.ps1 -Target all-keys

# loading a database: its inputs are whole databases, so give them room
pwsh tests/MasterMemory.Tests.Fuzz/fuzz.ps1 -Target db -MaxLen 4096
```

The first run downloads `libfuzzer-dotnet-windows.exe` (the native libFuzzer bridge, github.com/Metalnem/libfuzzer-dotnet) next to the script and restores the `sharpfuzz` local dotnet tool.

## What it does

1. `dotnet publish` the harness (Release) into `publish/`.
2. `sharpfuzz` IL-instruments the code under test: `MasterMemory.dll` (the searches) and `MasterMemory.Tests.Fuzz.Target.dll` (the tables, and so the lookups generated for them). The harness exe and the SharpFuzz runtime stay uninstrumented.
3. Writes the seeds into `corpus/`, every run (the same bytes under the same names each time, so a target added later gets its seeds in a corpus that already exists): the payloads of `FindFuzzTargets.SeedCorpus(target)` for each target, with the one-byte target selector prepended.
4. `libfuzzer-dotnet-windows.exe` drives the harness in persistent mode.

Input format: `input[0]` selects the target, the rest is what the target builds its table and its keys from. Past its end an input reads as zero, so every input is a valid table.

| Target | What it builds | What it checks |
|---|---|---|
| `table/all-keys` | up to 32 `FuzzRow`s: ids with or without gaps starting at one of several values (the ends of `int` among them), and a group, a name, a kind, a code and a score per row | every lookup of all ten keys: unique `int` (primary), unique `long`, shared `int`, unique `(int, int)`, shared ordinal string, shared `(string, enum)` (through the comparer generated for a composite key), shared enum, unique string ignoring case, shared `double`, unique `(int, enum, int)`; and the lookups by the heads of that last key, `int` and `(int, enum)`, which have no key of their own |
| `search/int` | a sorted `int[]` of up to 40 elements with repeated values | `Find`, `FindBranchless`, `FindClosest`, `LowerBound`, `UpperBound`, `LowerBoundClosest`, `UpperBoundClosest` of `Internal.BinarySearch` |
| `pk/long`, `pk/uint`, `pk/byte`, `pk/sbyte`, `pk/short`, `pk/ushort`, `pk/char` | a table whose unique primary key is of that type, ids going up by 1 to 4 from the minimum, zero, near the maximum, or 10 | every lookup of the primary key, which reads a table without gaps at `key - first key` |

| `db/load` | nothing: the input is handed to `new MemoryDatabase(bytes)` as a database binary. Its seeds are databases as they are built (none, one row, tables below and above the size that is stored compressed) | loading ends in a database or in an `InvalidOperationException` / `MessagePackSerializationException`, never in an exception from somewhere inside or in an allocation the size of a damaged length field; and a database that did load answers every lookup that does not throw for a missing key. That the rows found are the right ones is not checked: bytes that decode to rows out of order are a database with wrong content, not a malformed one |

`FindFuzzTest.DamagedDatabases` is the blind tier of `db/load`: the seed databases cut short, with a bit flipped, bytes overwritten, a length set to an extreme, bytes missing or added.

## Findings

libFuzzer writes `crash-*` / `timeout-*` / `oom-*` files into `findings/`; the harness also logs `FINDING <ExceptionType> on <target>: <the question, the answer, the expected answer>` and the payload in hex to stderr just before the crash is recorded. Reproduce under a debugger-friendly single run:

```powershell
dotnet tests/MasterMemory.Tests.Fuzz/publish/MasterMemory.Tests.Fuzz.dll findings/crash-<hash>
```

Use the same `FUZZ_TARGET` environment value the campaign ran with (the selector byte indexes into the *filtered* target set). After fixing a bug, keep the input as a deterministic regression test in `MasterMemory.Tests`.

`publish/`, `corpus/`, `findings/`, and the downloaded exe are gitignored; the corpus regenerates deterministically and grows per machine.

## Campaign log

| Date | HEAD | Duration | Targets | Executions | Findings |
|---|---|---|---|---|---|
| 2026-11-21 | the commit that adds this project | 181 s bounded (`-MaxTotalTimeSec 180`), Windows x64, .NET 9 | all | 498,116 (about 2.7k exec/s), corpus grew to 653 inputs | none. To see that a finding looks like one, `LowerBound` was then broken on purpose (`c < 0` for `c <= 0`): libFuzzer reported it on the first seed as `Group FindClosestBy(-2, upper) -> 0 rows [], expected 1 rows [-1]`, and by four of the `FindFuzzTest` cases. |
| 2026-11-21 | the commit that reads tables from symbols | 151 s bounded (`-MaxTotalTimeSec 150`), Windows x64, .NET 9, on the corpus of the campaign above | all, with `pk/short`, `pk/ushort` and `pk/char` added and the composite key of `table/all-keys` going through its generated comparer | 636,002 (about 4.2k exec/s), corpus grew to 1,528 inputs | none |
| 2026-11-21 | the commit that adds lookups by the head of a composite key | 121 s bounded (`-MaxTotalTimeSec 120`), Windows x64, .NET 9, on the corpus of the campaigns above | all; `table/all-keys` with the key of three and its two heads | 337,047 (about 2.8k exec/s), corpus grew to 1,856 inputs | none. Breaking the comparison of a head on purpose (the row compared to the key, not the key to the row) is reported by `FindFuzzTest` on the seeds. |
| 2026-11-21 | the commit that adds `db/load` | three runs of `-Target db -MaxLen 4096`, each stopped by a finding or bounded, the last 181 s; Windows x64, .NET 9 | `db/load` | the last run 3,376,895 (about 18.7k exec/s), peak 32 MB | three, all fixed, each now a case of `DamagedDatabaseTest`: a table the header places outside the data (`ArgumentOutOfRangeException` from a slice; first seen by `FindFuzzTest.DamagedDatabases`), nil in place of a row (`NullReferenceException` in the constructor of the table), a table listed twice in the header (`ArgumentException` from the dictionary). The last run, after the fixes: none. |
| 2026-11-30 | `9852bdf`, after `MemoryDatabaseOptions` (the pool of interned strings, no compression by default) and the write buffer that grows past 1 GB | 181 s bounded (`-MaxTotalTimeSec 180`), Windows x64, .NET 9, on a corpus seeded anew | all | 558,481 (about 3.1k exec/s), 3,149 inputs added, peak 36 MB | none |
| 2026-11-30 | the same | 181 s bounded (`-Target db -MaxLen 4096 -MaxTotalTimeSec 180`), on the corpus of the run above | `db/load` | 4,507,910 (about 24.9k exec/s), 1,395 inputs added, peak 34 MB | none |
