using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("MasterMemory.Tests")]
[assembly: InternalsVisibleTo("MasterMemory.Tests.Fuzz.Target")] // the fuzz target of the searches (Internal.BinarySearch)
[assembly: InternalsVisibleTo("MasterMemory.Tests.Fuzz.Target.NoKeyArrays")] // the same sources, generated with ReduceMemoryUsage = true