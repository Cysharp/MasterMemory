# Benchmark

MasterMemory beside other embedded stores, for the same rows and the same questions: a row by its primary key, opening a database, and the size of what is stored. The numbers in the README of the repository are from here.

```powershell
cd sandbox/Benchmark

dotnet run -c Release -- --filter *                 # every benchmark, until the results are stable (half an hour)
dotnet run -c Release -- --filter * --job short     # a quick look: three iterations each
dotnet run -c Release -- --filter *Lookup*          # one class
dotnet run -c Release -- size                       # the sizes
```

The rows are `TestDoc`: an `int` id, a GUID as a string, and about 300 characters of lorem ipsum, from a fixed seed (`TestData`). Every engine is given the same rows and asked for the same keys, and every lookup returns the row as a `TestDoc`: MasterMemory and `Dictionary` hold the rows as objects and return the object they hold, the other engines hold bytes or columns and make the object for each lookup, which is what a program that wants the row pays.

## Results

2026-11-30, commit `9852bdf`; the rows of MasterMemory again on 2026-12-02, commit `c9f1aee`, which changed its lookups (`Dictionary` and SQLite in memory were measured with them and came out as before, within 6%). BenchmarkDotNet 0.16.0-preview.2, default job. Windows 11, 13th Gen Intel Core i7-13700KF, .NET 11.0.0 (X64 RyuJIT x86-64-v3). MessagePack for C# 4.0.0-rc.1, DryDB 1.1.0, RocksDB 11.12.0, System.Data.SQLite 2.0.4 (SQLite 3.53.4), LiteDB 5.0.21.

### A row by its primary key (`LookupBenchmark`)

Mean time of one lookup, for random ids of rows that exist.

| | 100 rows | 10,000 rows | 100,000 rows | Allocated per lookup |
|---|---:|---:|---:|---:|
| MasterMemory | 7.2 ns | 19.9 ns | 66.6 ns | 0 |
| MasterMemory (ids without a gap) | 0.6 ns | 1.1 ns | 3.4 ns | 0 |
| `Dictionary<int, TestDoc>` | 5.2 ns | 6.7 ns | 9.6 ns | 0 |
| DryDB | 146.6 ns | 243.2 ns | 535.9 ns | 0.9 KB |
| DryDB (raw bytes, no object) | 51.1 ns | 94.8 ns | 214.4 ns | 0 |
| RocksDB | 687.2 ns | 826.4 ns | 2,651.3 ns | 1.3 KB |
| SQLite in memory (prepared statement) | 785.4 ns | 953.7 ns | 1,267.7 ns | 1.3 KB |
| SQLite in memory (command per query) | 2,533.7 ns | 2,803.3 ns | 3,133.9 ns | 2.2 KB |
| SQLite file (prepared, immutable) | 796.6 ns | 2,382.3 ns | 4,091.7 ns | 1.3 KB |
| SQLite file (command per query) | 35,713.0 ns | 38,376.4 ns | 40,297.0 ns | 2.2 KB |
| LiteDB in memory | 5,978.8 ns | 8,613.4 ns | 10,491.8 ns | 23 to 38 KB |
| LiteDB file | 6,284.9 ns | 8,287.2 ns | 15,763.7 ns | 23 to 38 KB |

- MasterMemory searches a sorted array of the keys: the time grows with the logarithm of the rows.
- "ids without a gap" are ids 1, 2, 3, ...: the row is read at its position and nothing is searched.
- At 10,000 rows MasterMemory is 48 times faster than SQLite in memory with a prepared statement and 141 times faster than SQLite with a command created for every query.

### Opening a database and reading one row (`LoadBenchmark`)

The other side of the lookups. MasterMemory reads the whole file and makes an object of every row before the first lookup; an engine that reads pages on demand opens at once and pays at each lookup. The operating system has the files in its cache.

| | 100 rows | 10,000 rows | 100,000 rows |
|---|---:|---:|---:|
| MasterMemory | 0.11 ms | 15.1 ms | 114.8 ms |
| DryDB | 0.12 ms | 0.29 ms | 0.54 ms |
| RocksDB | 2.66 ms | 2.69 ms | 2.68 ms |
| SQLite | 0.20 ms | 0.21 ms | 0.21 ms |
| LiteDB | 0.31 ms | 0.37 ms | 0.51 ms |

MasterMemory allocates what the rows are: 0.14 MB, 13.8 MB and 137 MB. The table is read on one thread here; a database of several tables reads them at the same time with `maxDegreeOfParallelism`.

### The size of what is stored (`size`)

| Rows | MessagePack | MasterMemory | + LZ4 | DryDB | SQLite | LiteDB | RocksDB |
|-----:|------------:|-------------:|------:|------:|-------:|-------:|--------:|
| 100 | 41 KB | 41 KB | 19 KB | 45 KB | 52 KB | 88 KB | 70 KB |
| 10,000 | 4,078 KB | 4,078 KB | 1,823 KB | 4,517 KB | 4,196 KB | 6,472 KB | 2,218 KB |
| 100,000 | 40,958 KB | 40,958 KB | 18,220 KB | 45,352 KB | 41,936 KB | 64,496 KB | 21,791 KB |

"MessagePack" is the rows serialized one after another, the size of the data itself. A MasterMemory database is that and a header, and compresses nothing unless it is given a processor: "+ LZ4" is the same database built with the `Lz4BlockProcessor` of MessagePack.LZ4. The other engines are built with their defaults (RocksDB compresses by default; DryDB and SQLite do not).

### Member names and integer keys (`size`, `KeyFormatBenchmark`)

A table with `[MessagePackObject(true)]` carries the name of every member in every row; with `[MessagePackObject]` and `[Key(n)]` a row is an array of its values. 10,000 rows of each kind, sizes of the table as a database stores it:

| Rows | Member names | + LZ4 | Integer keys | + LZ4 |
|---|---:|---:|---:|---:|
| numbers: 18 columns | 1,980 KB | 623 KB | 486 KB | 395 KB |
| text: id, key, speaker, body | 2,350 KB | 1,259 KB | 2,155 KB | 1,251 KB |
| the benchmark: id, GUID, lorem ipsum | 4,078 KB | 1,823 KB | 3,942 KB | 1,820 KB |

and the time to read them (deserializing the 10,000 rows, which is what loading a table is):

| Rows | Member names | Integer keys |
|---|---:|---:|
| numbers: 18 columns | 1.11 ms | 0.61 ms |
| text: id, key, speaker, body | 1.25 ms | 1.20 ms |

- In a table of numbers the names are three quarters of the bytes: integer keys make it a quarter of the size and nearly twice as fast to read, and smaller without compression than the named table is with it.
- In a table that is mostly text the keys hardly count, and it is compression that halves it.

All of these rows are made up, from a fixed seed (`KeyFormatReport`). The numbers are spread evenly over their ranges, which master data seldom is: real tables repeat values more and compress better. The text is English-like words from a vocabulary of 3,000; other languages were not measured.
