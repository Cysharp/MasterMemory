namespace MasterMemory.SourceGenerator.Tests;

// An index whose key holds no reference has the keys of its rows in an array beside them, and its lookups search that
// array: the steps of a search then read memory that lies together, where the rows are objects wherever each one is.
// [assembly: MasterMemoryGeneratorOptions(ReduceMemoryUsage = true)] does without the arrays, for the memory they take.
public class KeyArrayTest(ITestOutputHelper outputHelper) : TestBase(outputHelper)
{
    const string Tables = """
public enum Kind : byte { A, B }
public struct Plain { public int X; public long Y; }
public struct WithReference { public int X; public string Y; }

[MemoryTable("item")]
public class Item
{
    [PrimaryKey] public int Id { get; set; }
    [SecondaryKey(0)] public int No { get; set; }
    [SecondaryKey(1), NonUnique] public Kind Kind { get; set; }
    [SecondaryKey(2, 0)] public int Area { get; set; }
    [SecondaryKey(2, 1)] public long Slot { get; set; }
    [SecondaryKey(3)] public string Code { get; set; }
    [SecondaryKey(4, 0), NonUnique] public int Group { get; set; }
    [SecondaryKey(4, 1), NonUnique] public string Name { get; set; }
    [SecondaryKey(5), NonUnique] public double Score { get; set; }
}

[MemoryTable("other")]
public class Other
{
    [PrimaryKey] public System.Guid Id { get; set; }
    [SecondaryKey(0)] public System.DateTime At { get; set; }
    [SecondaryKey(1)] public decimal Price { get; set; }
    [SecondaryKey(2), NonUnique] public bool Flag { get; set; }
    [SecondaryKey(3), NonUnique] public long? MaybeNo { get; set; }
    [SecondaryKey(4), NonUnique] public Plain Plain { get; set; }
    [SecondaryKey(5), NonUnique] public WithReference WithReference { get; set; }
    [SecondaryKey(6), NonUnique] public System.Version Version { get; set; }
}
""";

    const string Off = "[assembly: MasterMemoryGeneratorOptions(ReduceMemoryUsage = true)]\n";

    // which index has one: every key without a reference in it
    [Fact]
    public void AKeyWithoutAReferenceHasItsKeysInAnArray()
    {
        var codes = Helper.GenerateCode(Tables);
        var item = codes["MasterMemory.ItemTable.g.cs"];
        WriteLine(item);

        item.ShouldContain("readonly int[] secondaryIndex0Keys;");
        item.ShouldContain("readonly global::Kind[] secondaryIndex1Keys;");
        item.ShouldContain("readonly (int Area, long Slot)[] secondaryIndex2Keys;");
        item.ShouldContain("readonly double[] secondaryIndex5Keys;");

        // a string, alone or as a member: the array would hold a reference to it, and a search would still read the
        // string wherever it is
        item.ShouldNotContain("secondaryIndex3Keys");
        item.ShouldNotContain("secondaryIndex4Keys");

        var other = codes["MasterMemory.OtherTable.g.cs"];
        WriteLine(other);
        other.ShouldContain("readonly global::System.Guid[] primaryIndexKeys;");
        other.ShouldContain("readonly global::System.DateTime[] secondaryIndex0Keys;");
        other.ShouldContain("readonly decimal[] secondaryIndex1Keys;");
        other.ShouldContain("readonly bool[] secondaryIndex2Keys;");
        other.ShouldContain("readonly long?[] secondaryIndex3Keys;");
        other.ShouldContain("readonly global::Plain[] secondaryIndex4Keys;");

        // a struct with a reference in it, and a class
        other.ShouldNotContain("secondaryIndex5Keys");
        other.ShouldNotContain("secondaryIndex6Keys");
    }

    // the array is made by the sort of the index, which has the keys already; that of the primary index is read out
    // of the rows, which are in its order
    [Fact]
    public void WhereTheArraysComeFrom()
    {
        var codes = Helper.GenerateCode(Tables);
        var item = codes["MasterMemory.ItemTable.g.cs"];

        item.ShouldContain("this.secondaryIndex0 = CloneAndSortBy(this.secondaryIndex0Selector, System.Collections.Generic.Comparer<int>.Default, ref sortBuffer, out this.secondaryIndex0Keys);");
        item.ShouldContain("this.secondaryIndex2 = CloneAndSortBy(this.secondaryIndex2Selector, default(SecondaryIndex2KeyComparer), ref sortBuffer, out this.secondaryIndex2Keys);");
        item.ShouldContain("this.secondaryIndex3 = CloneAndSortBy(this.secondaryIndex3Selector, System.StringComparer.Ordinal, ref sortBuffer);");

        codes["MasterMemory.OtherTable.g.cs"].ShouldContain("this.primaryIndexKeys = KeysOf(data, this.primaryIndexSelector);");
    }

    // A unique primary key of one integer is found at (key - first key) when its values run without a gap. The table
    // then has no array for it, which would be memory for nothing, and what is left to search is searched in the rows.
    [Fact]
    public void APrimaryKeyWithoutAGapHasNoArray()
    {
        var item = Helper.GenerateCode(Tables)["MasterMemory.ItemTable.g.cs"];

        item.ShouldContain("readonly int[]? primaryIndexKeys;");
        item.ShouldContain("""
            if (this.primaryIndexDenseLength == 0)
            {
                this.primaryIndexKeys = KeysOf(data, this.primaryIndexSelector);
            }
""".ReplaceLineEndings("\n"));

        // Find and TryFind: the keys when there are any, else the rows
        item.ShouldContain("if (keys == null) { return FindIndexByIdInRows(key); }");
        item.ShouldContain("return (keys.Length <= BranchlessKeySearchMaxLength) ? FindIndexByBranchlessSearch(keys, comparable) : FindIndexByBinarySearch(keys, comparable);");
        item.ShouldContain("var comparable = new PrimaryIndexRowComparable(key);");
        item.ShouldContain("return (data.Length <= BranchlessSearchMaxLength) ? FindIndexByBranchlessSearch(data, comparable) : FindIndexByBinarySearch(data, comparable);");

        // FindClosest and FindRange
        item.ShouldContain("? FindUniqueClosestCore(data, keys, new PrimaryIndexComparable(key), selectLower)");
        item.ShouldContain(": FindUniqueClosestCore(data, new PrimaryIndexRowComparable(key), selectLower);");
        item.ShouldContain("? FindUniqueRangeCore(data, keys, new PrimaryIndexComparable(min), new PrimaryIndexComparable(max))");
        item.ShouldContain(": FindUniqueRangeCore(data, new PrimaryIndexRowComparable(min), new PrimaryIndexRowComparable(max));");

        // no other key has two ways
        item.Split("RowComparable :").Length.ShouldBe(2);
    }

    // every lookup of an index with an array searches the array, and reads rows out of the index at what it found
    [Fact]
    public void TheLookupsSearchTheArray()
    {
        var item = Helper.GenerateCode(Tables)["MasterMemory.ItemTable.g.cs"];

        // unique
        item.ShouldContain("return (secondaryIndex0Keys.Length <= BranchlessKeySearchMaxLength) ? FindIndexByBranchlessSearch(secondaryIndex0Keys, comparable) : FindIndexByBinarySearch(secondaryIndex0Keys, comparable);");
        item.ShouldContain("if (index >= 0) { return secondaryIndex0[index]; }");
        item.ShouldContain("return FindUniqueClosestCore(secondaryIndex0, secondaryIndex0Keys, new SecondaryIndex0Comparable(key), selectLower);");
        item.ShouldContain("return FindUniqueRangeCore(secondaryIndex0, secondaryIndex0Keys, new SecondaryIndex0Comparable(min), new SecondaryIndex0Comparable(max));");
        item.ShouldContain("return FindIndexByBinarySearch(secondaryIndex2Keys, comparable);");

        // shared: the nearest key is read out of the array, and no row is
        item.ShouldContain("return FindManyCore(secondaryIndex1, secondaryIndex1Keys, new SecondaryIndex1Comparable(key));");
        item.ShouldContain("var closest = FindClosestIndex(secondaryIndex1Keys, new SecondaryIndex1Comparable(key), selectLower);");
        item.ShouldContain("if ((closest == -1) || (closest >= secondaryIndex1Keys.Length)) { return RangeView<global::Item>.Empty; }");
        item.ShouldContain("return FindManyCore(secondaryIndex1, secondaryIndex1Keys, new SecondaryIndex1Comparable(secondaryIndex1Keys[closest]));");
        item.ShouldContain("return FindManyRangeCore(secondaryIndex1, secondaryIndex1Keys, new SecondaryIndex1Comparable(min), new SecondaryIndex1Comparable(max));");

        // the head of a composite key, through the array of the whole key
        item.ShouldContain("return FindManyCore(secondaryIndex2, secondaryIndex2Keys, new SecondaryIndex2Prefix1Comparable(key));");
        item.ShouldContain("readonly struct SecondaryIndex2Prefix1Comparable : IComparable<(int Area, long Slot)>");
        item.ShouldContain("return (key < other.Area) ? -1 : (key > other.Area) ? 1 : 0;");

        // an index without one is searched in its rows, as it always was
        item.ShouldContain("return FindIndexByBinarySearch(secondaryIndex3, comparable);");
        item.ShouldContain("readonly struct SecondaryIndex3Comparable : IComparable<global::Item>");
        item.ShouldContain("return FindManyCore(secondaryIndex4, new SecondaryIndex4Comparable(row.Group, row.Name));");
        item.ShouldContain("return FindManyCore(secondaryIndex4, new SecondaryIndex4Prefix1Comparable(key));");
    }

    // what is validated is the rows, with or without an array
    [Fact]
    public void ValidationReadsTheRows()
    {
        var item = Helper.GenerateCode(Tables)["MasterMemory.ItemTable.g.cs"];

        item.ShouldContain("ValidateUniqueCore(data, primaryIndexSelector, System.Collections.Generic.Comparer<int>.Default, \"Id\", resultSet);");
        item.ShouldContain("ValidateUniqueCore(secondaryIndex0, secondaryIndex0Selector, System.Collections.Generic.Comparer<int>.Default, \"No\", resultSet);");
    }

    // ReduceMemoryUsage = true: no array anywhere, and every lookup compares its key to a row
    [Fact]
    public void ReduceMemoryUsageHasNoKeyArrays()
    {
        var codes = Helper.GenerateCode(Off + Tables);

        foreach (var name in new[] { "MasterMemory.ItemTable.g.cs", "MasterMemory.OtherTable.g.cs" })
        {
            var table = codes[name];
            table.ShouldNotContain("IndexKeys", customMessage: name);
            table.ShouldNotContain("Keys;", customMessage: name);
            table.ShouldNotContain("KeysOf(", customMessage: name);
            table.ShouldNotContain("RowComparable", customMessage: name);
            table.ShouldNotContain("out this.", customMessage: name);
            table.ShouldNotContain("InRows", customMessage: name);
        }

        var item = codes["MasterMemory.ItemTable.g.cs"];
        WriteLine(item);
        item.ShouldContain("readonly struct PrimaryIndexComparable : IBranchlessComparable<global::Item>");
        item.ShouldContain("return unchecked((int)(((long)other.Id - key - 1) >> 63));");
        item.ShouldContain("return (data.Length <= BranchlessSearchMaxLength) ? FindIndexByBranchlessSearch(data, comparable) : FindIndexByBinarySearch(data, comparable);");
        item.ShouldContain("return FindUniqueClosestCore(data, new PrimaryIndexComparable(key), selectLower);");
        item.ShouldContain("this.secondaryIndex0 = CloneAndSortBy(this.secondaryIndex0Selector, System.Collections.Generic.Comparer<int>.Default, ref sortBuffer);");
        item.ShouldContain("return (secondaryIndex0.Length <= BranchlessSearchMaxLength) ? FindIndexByBranchlessSearch(secondaryIndex0, comparable) : FindIndexByBinarySearch(secondaryIndex0, comparable);");
        item.ShouldContain("readonly struct SecondaryIndex0Comparable : IBranchlessComparable<global::Item>");
        item.ShouldContain("return (key < other.No) ? -1 : (key > other.No) ? 1 : 0;");
        item.ShouldNotContain("BranchlessKeySearchMaxLength"); // the switch of a search in keys, and no lookup searches any
        item.ShouldContain("return FindManyCore(secondaryIndex1, new SecondaryIndex1Comparable(row.Kind));");
        item.ShouldContain("readonly struct SecondaryIndex2Prefix1Comparable : IComparable<global::Item>");

        // the gapless primary key is still read at its position
        item.ShouldContain("var offset = unchecked((uint)(key - primaryIndexFirstKey));");
    }

    // the option changes the table classes and nothing else
    [Fact]
    public void OnlyTheTablesDiffer()
    {
        var on = Helper.GenerateCode(Tables);
        var off = Helper.GenerateCode(Off + Tables);

        foreach (var name in on.Keys)
        {
            if (name.EndsWith("Table.g.cs"))
            {
                off[name].ShouldNotBe(on[name], customMessage: name);
            }
            else
            {
                off[name].ShouldBe(on[name], customMessage: name);
            }
        }

        // and the default is the same as saying so
        var explicitlyOn = Helper.GenerateCode("[assembly: MasterMemoryGeneratorOptions(ReduceMemoryUsage = false)]\n" + Tables);
        foreach (var name in on.Keys)
        {
            explicitlyOn[name].ShouldBe(on[name], customMessage: name);
        }
    }

    // Both ways have to compile against TableBase: the searches are generic in what they search, and the generated
    // code relies on the compiler to tell rows from keys.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheGeneratedCodeCompiles(bool useKeyArrays)
    {
        var (compilation, diagnostics) = CSharpGeneratorRunner.RunGenerator((useKeyArrays ? "" : Off) + Tables);
        diagnostics.ShouldBeEmpty();

        // CS0246 / CS0234 / CS0012 are the references this test compilation does not have (MessagePack)
        var errors = compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(x => x.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Where(x => x.Id is not ("CS0246" or "CS0234" or "CS0012"))
            .Where(x => x.Location.SourceTree?.FilePath.EndsWith("Table.g.cs") == true)
            .Select(x => x.ToString())
            .ToArray();
        errors.ShouldBeEmpty();
    }
}
