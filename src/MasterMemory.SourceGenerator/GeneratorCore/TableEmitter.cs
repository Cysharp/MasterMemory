using MasterMemory.SourceGenerator;

namespace MasterMemory.GeneratorCore;

/// <summary>
/// Emits one table class: the secondary indexes (each a copy of the rows sorted by that key), the Find / TryFind /
/// FindClosest / FindRange methods of every key, the uniqueness validation and the metadata of the table.
/// </summary>
/// <remarks>
/// Every lookup goes through a struct declared per key that compares the key to what the index is searched in: a row,
/// or the key of a row (see <see cref="KeyAccess"/>). The searches are TableBase's and take that struct as a type
/// argument (the shape of SpanHelpers.BinarySearch in the BCL), so the comparison of each key is compiled into the
/// search: no selector delegate, no IComparer, no tuple built per probe. What the struct compares with is exactly what
/// the index was sorted with (KeyBase.BuildComparer), member by member: for a composite key both are written here from
/// the same expression (CompareExpression), so they cannot drift apart.
/// </remarks>
static class TableEmitter
{
    const string AggressiveInlining = "[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]";

    /// <summary>What the lookups of an index search in.</summary>
    enum KeyAccess
    {
        // The rows: the key is read out of a row at every step of a search, one object after another, each wherever
        // it is in memory. A key with a string in it, and every key when ReduceMemoryUsage is set.
        Rows,
        // The keys of the rows, in an array beside them: the steps of a search read memory that lies together, and a
        // row is read only once it is found. What it costs is the array, the size of the key for every row.
        Keys,
        // A unique primary key of one integer. When its values run without a gap a row is at (key - first key) and
        // found without a search: the table then has no key array, which would be memory for nothing, and what is left
        // to search for is searched in the rows. With gaps it has the array, as Keys.
        KeysOrRows,
    }

    static KeyAccess AccessOf(KeyBase key, bool useKeyArrays)
    {
        if (!useKeyArrays || !key.CanHaveKeyArray) return KeyAccess.Rows;
        return key.CanInlineBinarySearch ? KeyAccess.KeysOrRows : KeyAccess.Keys;
    }

    public static string Emit(string @namespace, GenerationContext table, bool hasMaybeNullWhen, bool generateMetaDatabase, bool generateValidator, bool useKeyArrays)
    {
        var writer = CodeWriter.Rent();
        var element = table.FullTypeName;
        var primaryKey = table.PrimaryKey;
        var keys = table.Keys;
        var primaryAccess = AccessOf(primaryKey, useKeyArrays);

        // ITableUniqueValidate is what MemoryDatabase.Validate() calls a table through, and is generated with it
        var interfaces = generateValidator ? ", ITableUniqueValidate" : "";

        using (DatabaseModel.BeginFile(writer, DatabaseModel.CommonUsings, @namespace + ".Tables"))
        using (writer.Block($"{table.Accessibility} sealed partial class {table.ClassName}Table : TableBase<{element}>{interfaces}"))
        {
            writer.Line($"public Func<{element}, {primaryKey.BuildTypeName()}> PrimaryKeySelector => {primaryKey.SelectorName};");
            writer.Line($"readonly Func<{element}, {primaryKey.BuildTypeName()}> {primaryKey.SelectorName};");
            if (primaryKey.CanInlineBinarySearch)
            {
                writer.Line("// When the primary keys run without a gap (1, 2, 3, ...), a row is at (key - first key) and needs no search:");
                writer.Line("// primaryIndexDenseLength is then the row count, and 0 for every other table.");
                writer.Line($"readonly {primaryKey.BuildTypeName()} primaryIndexFirstKey;");
                writer.Line("readonly int primaryIndexDenseLength;");
            }
            if (primaryAccess == KeyAccess.Keys)
            {
                writer.Line("// the key of every row, in the order of the rows: what the lookups search");
                writer.Line($"readonly {primaryKey.BuildTypeName()}[] {primaryKey.KeysName};");
            }
            else if (primaryAccess == KeyAccess.KeysOrRows)
            {
                writer.Line("// The key of every row, in the order of the rows: what the lookups search. Null when the keys run without a");
                writer.Line("// gap: a row is then found without a search, and the array would be memory for nothing.");
                writer.Line($"readonly {primaryKey.BuildTypeName()}[]? {primaryKey.KeysName};");
            }
            writer.Line();
            foreach (var key in table.SecondaryKeys)
            {
                writer.Line($"readonly {element}[] {key.TableName};");
                if (AccessOf(key, useKeyArrays) == KeyAccess.Keys)
                {
                    writer.Line($"readonly {key.BuildTypeName()}[] {key.KeysName}; // the key of every row of {key.TableName}: what its lookups search");
                }
                writer.Line($"readonly Func<{element}, {key.BuildTypeName()}> {key.SelectorName};");
            }

            writer.Line();
            // v3 stored a primary key with a string member in another order (see EmitSortedByPrimaryKey)
            var checksOrder = primaryKey.Properties.ToArray().Any(x => x.Kind == KeyTypeKind.String);
            writer.Line($"public {table.ClassName}Table({element}[] sortedData)");
            writer.Indent().Line(checksOrder ? ": base(SortedByPrimaryKey(sortedData))" : ": base(sortedData)").Unindent();
            using (writer.OpenScope())
            {
                writer.Line($"this.{primaryKey.SelectorName} = x => {primaryKey.BuildKeyAccessor("x")};");
                if (primaryKey.CanInlineBinarySearch)
                {
                    // sorted rows are dense exactly when last - first == count - 1, provided the keys are unique; nothing
                    // enforces that, which is why a lookup checks the row it lands on
                    var member = primaryKey.Properties[0].Identifier;
                    var unsigned = UnsignedDistanceType(primaryKey);
                    writer.Lines($$"""
                        if (sortedData.Length != 0)
                        {
                            this.primaryIndexFirstKey = sortedData[0].{{member}};
                            if (unchecked(({{unsigned}})(sortedData[sortedData.Length - 1].{{member}} - sortedData[0].{{member}})) == ({{unsigned}})(sortedData.Length - 1))
                            {
                                this.primaryIndexDenseLength = sortedData.Length;
                            }
                        }
                        """);
                }
                if (primaryAccess == KeyAccess.Keys)
                {
                    writer.Line($"this.{primaryKey.KeysName} = KeysOf(data, this.{primaryKey.SelectorName});");
                }
                else if (primaryAccess == KeyAccess.KeysOrRows)
                {
                    writer.Lines($$"""
                        if (this.primaryIndexDenseLength == 0)
                        {
                            this.{{primaryKey.KeysName}} = KeysOf(data, this.{{primaryKey.SelectorName}});
                        }
                        """);
                }
                if (table.SecondaryKeys.Length != 0)
                {
                    writer.Line("int[]? sortBuffer = null; // what the sorts below work in: made by the first, used again by the others");
                }
                foreach (var key in table.SecondaryKeys)
                {
                    var keysOut = (AccessOf(key, useKeyArrays) == KeyAccess.Keys) ? $", out this.{key.KeysName}" : "";
                    writer.Line($"this.{key.SelectorName} = x => {key.BuildKeyAccessor("x")};");
                    writer.Line($"this.{key.TableName} = CloneAndSortBy(this.{key.SelectorName}, {key.BuildComparer("")}, ref sortBuffer{keysOut});");
                }
                writer.Line("OnAfterConstruct();");
            }
            writer.Line();
            writer.Line("partial void OnAfterConstruct();");
            writer.Line();
            if (checksOrder)
            {
                EmitSortedByPrimaryKey(writer, element, primaryKey);
                writer.Line();
            }

            foreach (var key in table.SecondaryKeys)
            {
                writer.Line($"public RangeView<{element}> SortBy{key.BuildMethodName()} => new RangeView<{element}>({key.TableName});");
            }

            foreach (var key in keys)
            {
                var access = AccessOf(key, useKeyArrays);
                writer.Line();
                if (key.IsNonUnique)
                {
                    EmitNonUniqueLookups(writer, element, key, access);
                }
                else
                {
                    EmitUniqueLookups(writer, element, key, access, hasMaybeNullWhen);
                }
                writer.Line();
                EmitComparable(writer, element, key, access);
                if (key.HasGeneratedComparer)
                {
                    writer.Line();
                    EmitKeyComparer(writer, key);
                }
            }

            foreach (var (key, length) in GetPrefixLookups(table))
            {
                writer.Line();
                EmitPrefixLookups(writer, element, key, length, AccessOf(key, useKeyArrays));
            }

            if (generateValidator)
            {
                writer.Line();
                using (writer.Block("void ITableUniqueValidate.ValidateUnique(ValidateResult resultSet)"))
                {
                    foreach (var key in keys)
                    {
                        if (!key.IsNonUnique)
                        {
                            writer.Line($"ValidateUniqueCore({key.TableName}, {key.SelectorName}, {key.BuildComparer("")}, \"{key.BuildPropertyTupleName()}\", resultSet);");
                        }
                    }
                }
            }

            if (generateMetaDatabase)
            {
                writer.Line();
                EmitCreateMetaTable(writer, table);
            }
        }

        return writer.ToStringAndReturn();
    }

    // A table is stored in the database binary in the order of its primary key, and searched in that order. Where the
    // primary key has a string member, MasterMemory v3 could order it differently from v4: a "string?" key and a string
    // in a composite key by the current culture, and a key whose [StringComparisonOption] v3 did not apply, without it.
    // Read as it is, such a table from a database built by v3 would be searched by an order it is not in, and lookups
    // would miss rows that are there, without any error. So the rows are checked on the way in, one comparison a row,
    // and put in order when they are not: in a copy, the array handed in is left alone. A table written by v4 passes
    // the check and is used as it is. Keys without a string member have one order in both versions and no check.
    static void EmitSortedByPrimaryKey(CodeWriter writer, string element, KeyBase key)
    {
        var properties = key.Properties.ToArray();

        writer.Line("// A database built by MasterMemory v3 may hold this table in another order (the key was compared by the current");
        writer.Line("// culture, or without its StringComparisonOption). Rows out of order are put in order, in a copy.");
        using (writer.Block($"static {element}[] SortedByPrimaryKey({element}[] rows)"))
        {
            using (writer.Block("for (var i = 1; i < rows.Length; i++)"))
            using (writer.Block("if (ComparePrimaryKey(rows[i - 1], rows[i]) > 0)"))
            {
                writer.Line($"return CloneAndSortBy(rows, x => {key.BuildKeyAccessor("x")}, {key.BuildComparer("")});");
            }
            writer.Line("return rows;");
        }

        writer.Line();
        using (writer.Block($"static int ComparePrimaryKey({element} x, {element} y)"))
        {
            if (properties.Length == 1)
            {
                writer.Line($"return {CompareExpression(properties[0], "x." + properties[0].Identifier, "y." + properties[0].Identifier)};");
            }
            else
            {
                EmitMemberwiseCompare(writer, properties, "x", "y");
            }
        }
    }

    // one row per key: Find, TryFind, FindClosest (the row at the key, or the nearest one), FindRange.
    // Find throws for a key that is not there and TryFind is how to ask for one that may be missing: its row is marked
    // [MaybeNullWhen(false)] where the attribute exists, so that nullable analysis knows what a false leaves in it.
    static void EmitUniqueLookups(CodeWriter writer, string element, KeyBase key, KeyAccess access, bool hasMaybeNullWhen)
    {
        var methodName = key.BuildMethodName();
        var parameters = new KeyParameters(key.Properties.ToArray());
        var index = key.TableName;
        var comparable = key.ComparableName;
        var rowComparable = key.RowComparableName;
        var maybeNull = hasMaybeNullWhen ? "[global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] " : "";

        writer.Line(AggressiveInlining);
        using (writer.Block($"public {element} FindBy{methodName}({parameters.Declaration})"))
        {
            if (key.CanInlineBinarySearch)
            {
                EmitDirectHit(writer, key, "return row;");
            }
            writer.Line($"var index = FindIndexBy{methodName}({parameters.Arguments});");
            writer.Line($"if (index >= 0) {{ return {index}[index]; }}");
            writer.Line($"return ThrowKeyNotFound({parameters.Value});");
        }

        writer.Line();
        writer.Line(AggressiveInlining);
        using (writer.Block($"public bool TryFindBy{methodName}({parameters.Declaration}, {maybeNull}out {element} result)"))
        {
            if (key.CanInlineBinarySearch)
            {
                EmitDirectHit(writer, key, "result = row; return true;");
            }
            writer.Line($"var index = FindIndexBy{methodName}({parameters.Arguments});");
            writer.Line($"if (index >= 0) {{ result = {index}[index]; return true; }}");
            writer.Line("result = default!;");
            writer.Line("return false;");
        }

        // A search in a small table costs the mispredicted jump of each step, so a key that can be compared by
        // arithmetic is searched without jumps there; a larger table is better served by the jumps, which let the
        // processor load what the next step reads ahead of time. Where "larger" begins depends on what a step reads:
        // BranchlessSearchMaxLength rows, or BranchlessKeySearchMaxLength keys, which lie closer together.
        string Search(string rowsOrKeys, bool inKeys) => IsBranchless(key)
            ? $"({rowsOrKeys}.Length <= {(inKeys ? "BranchlessKeySearchMaxLength" : "BranchlessSearchMaxLength")}) ? FindIndexByBranchlessSearch({rowsOrKeys}, comparable) : FindIndexByBinarySearch({rowsOrKeys}, comparable)"
            : $"FindIndexByBinarySearch({rowsOrKeys}, comparable)";

        writer.Line();
        writer.Line("// the index of the row with the key, negative when there is none");
        writer.Line(AggressiveInlining);
        using (writer.Block($"int FindIndexBy{methodName}({parameters.Declaration})"))
        {
            if (access == KeyAccess.KeysOrRows)
            {
                writer.Line($"var keys = {key.KeysName};");
                writer.Line($"if (keys == null) {{ return FindIndexBy{methodName}InRows({parameters.Arguments}); }}");
                writer.Line();
                writer.Line($"var comparable = new {comparable}({parameters.Arguments});");
                writer.Line($"return {Search("keys", inKeys: true)};");
            }
            else
            {
                writer.Line($"var comparable = new {comparable}({parameters.Arguments});");
                writer.Line((access == KeyAccess.Keys)
                    ? $"return {Search(key.KeysName, inKeys: true)};"
                    : $"return {Search(index, inKeys: false)};");
            }
        }

        if (access == KeyAccess.KeysOrRows)
        {
            writer.Line();
            writer.Line("// The keys run without a gap and have no array. A key among them is found at (key - first key) before this is");
            writer.Line("// asked, so what comes here is a key outside of them, or a table that holds a key twice.");
            using (writer.Block($"int FindIndexBy{methodName}InRows({parameters.Declaration})"))
            {
                writer.Line($"var comparable = new {rowComparable}({parameters.Arguments});");
                writer.Line($"return {Search(index, inKeys: false)};");
            }
        }

        writer.Line();
        using (writer.Block($"public {element}? FindClosestBy{methodName}({parameters.Declaration}, bool selectLower = true)"))
        {
            switch (access)
            {
                case KeyAccess.Keys:
                    writer.Line($"return FindUniqueClosestCore({index}, {key.KeysName}, new {comparable}({parameters.Arguments}), selectLower);");
                    break;
                case KeyAccess.KeysOrRows:
                    writer.Line($"var keys = {key.KeysName};");
                    writer.Line("return (keys != null)");
                    writer.Indent();
                    writer.Line($"? FindUniqueClosestCore({index}, keys, new {comparable}({parameters.Arguments}), selectLower)");
                    writer.Line($": FindUniqueClosestCore({index}, new {rowComparable}({parameters.Arguments}), selectLower);");
                    writer.Unindent();
                    break;
                default:
                    writer.Line($"return FindUniqueClosestCore({index}, new {comparable}({parameters.Arguments}), selectLower);");
                    break;
            }
        }

        writer.Line();
        using (writer.Block($"public RangeView<{element}> FindRangeBy{methodName}({parameters.MinDeclaration}, {parameters.MaxDeclaration})"))
        {
            switch (access)
            {
                case KeyAccess.Keys:
                    writer.Line($"return FindUniqueRangeCore({index}, {key.KeysName}, new {comparable}({parameters.MinArguments}), new {comparable}({parameters.MaxArguments}));");
                    break;
                case KeyAccess.KeysOrRows:
                    writer.Line($"var keys = {key.KeysName};");
                    writer.Line("return (keys != null)");
                    writer.Indent();
                    writer.Line($"? FindUniqueRangeCore({index}, keys, new {comparable}({parameters.MinArguments}), new {comparable}({parameters.MaxArguments}))");
                    writer.Line($": FindUniqueRangeCore({index}, new {rowComparable}({parameters.MinArguments}), new {rowComparable}({parameters.MaxArguments}));");
                    writer.Unindent();
                    break;
                default:
                    writer.Line($"return FindUniqueRangeCore({index}, new {comparable}({parameters.MinArguments}), new {comparable}({parameters.MaxArguments}));");
                    break;
            }
        }
    }

    /// <summary>
    /// How a key is passed to a lookup. A key of one member is "key" (and "min", "max"). A composite key is one
    /// parameter per member, named after the property: FindByGenderAndAge(Gender gender, int age), and for a range
    /// (minGender, minAge, maxGender, maxAge). It is not a tuple: a call reads as what it asks, and there is nothing
    /// to wrap in a second pair of parentheses.
    /// </summary>
    sealed class KeyParameters
    {
        // what the generated method bodies name their own variables, and the parameters they add
        static readonly HashSet<string> Reserved = new HashSet<string> { "key", "min", "max", "result", "selectLower", "index", "row", "closest", "comparable", "offset", "data" };

        public string Declaration { get; }
        public string Arguments { get; }
        public string MinDeclaration { get; }
        public string MinArguments { get; }
        public string MaxDeclaration { get; }
        public string MaxArguments { get; }
        // the key as one value, for a message
        public string Value { get; }

        public KeyParameters(KeyProperty[] properties)
        {
            if (properties.Length == 1)
            {
                var type = properties[0].FullTypeName;
                (Declaration, Arguments, Value) = ($"{type} key", "key", "key");
                (MinDeclaration, MinArguments) = ($"{type} min", "min");
                (MaxDeclaration, MaxArguments) = ($"{type} max", "max");
                return;
            }

            var names = new List<string>();
            foreach (var property in properties)
            {
                var name = char.ToLowerInvariant(property.Name[0]) + property.Name.Substring(1);
                if (Reserved.Contains(name) || names.Contains(name))
                {
                    name += "Key" + (names.Count + 1);
                }
                names.Add(name);
            }

            // "class" is a parameter name only as "@class"
            string Escape(string name) => (Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(name) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None) ? "@" + name : name;
            string Join(Func<int, string> item) => string.Join(", ", Enumerable.Range(0, properties.Length).Select(item));

            Declaration = Join(i => $"{properties[i].FullTypeName} {Escape(names[i])}");
            Arguments = Join(i => Escape(names[i]));
            Value = "(" + Arguments + ")";
            MinDeclaration = Join(i => $"{properties[i].FullTypeName} min{properties[i].Name}");
            MinArguments = Join(i => "min" + properties[i].Name);
            MaxDeclaration = Join(i => $"{properties[i].FullTypeName} max{properties[i].Name}");
            MaxArguments = Join(i => "max" + properties[i].Name);
        }

        // the key of a row, as arguments
        public static string ArgumentsOf(KeyProperty[] properties, string row)
        {
            return string.Join(", ", properties.Select(x => row + "." + x.Identifier));
        }

        // a key out of a key array, as arguments: the key itself, or the members of the tuple it is
        public static string ArgumentsOfKey(KeyProperty[] properties, string key)
        {
            return (properties.Length == 1) ? key : ArgumentsOf(properties, key);
        }
    }

    // A unique numeric primary key whose values run without a gap: the row is at (key - first key). The row found there
    // is checked, since nothing guarantees the keys are unique; a miss goes on to the search.
    static void EmitDirectHit(CodeWriter writer, KeyBase key, string onHit)
    {
        var unsigned = UnsignedDistanceType(key);
        writer.Lines($$"""
            var offset = unchecked(({{unsigned}})(key - primaryIndexFirstKey));
            if (offset < ({{unsigned}})primaryIndexDenseLength)
            {
                var row = data[(int)offset];
                if (row.{{key.Properties[0].Identifier}} == key) { {{onHit}} }
            }

            """);
    }

    // several rows per key: Find and FindClosest return every row of the key (of the nearest key), FindRange as above
    static void EmitNonUniqueLookups(CodeWriter writer, string element, KeyBase key, KeyAccess access)
    {
        var methodName = key.BuildMethodName();
        var properties = key.Properties.ToArray();
        var parameters = new KeyParameters(properties);
        var index = key.TableName;
        var comparable = key.ComparableName;
        // what the searches take the index as: its rows, or its rows and their keys
        var searched = (access == KeyAccess.Keys) ? $"{index}, {key.KeysName}" : index;

        using (writer.Block($"public RangeView<{element}> FindBy{methodName}({parameters.Declaration})"))
        {
            writer.Line($"return FindManyCore({searched}, new {comparable}({parameters.Arguments}));");
        }

        writer.Line();
        using (writer.Block($"public RangeView<{element}> FindClosestBy{methodName}({parameters.Declaration}, bool selectLower = true)"))
        {
            if (access == KeyAccess.Keys)
            {
                writer.Line($"var closest = FindClosestIndex({key.KeysName}, new {comparable}({parameters.Arguments}), selectLower);");
                writer.Line($"if ((closest == -1) || (closest >= {key.KeysName}.Length)) {{ return RangeView<{element}>.Empty; }}");
                writer.Line();
                writer.Line("// every row that shares the nearest key");
                writer.Line($"return FindManyCore({searched}, new {comparable}({KeyParameters.ArgumentsOfKey(properties, key.KeysName + "[closest]")}));");
            }
            else
            {
                writer.Line($"var closest = FindClosestIndex({index}, new {comparable}({parameters.Arguments}), selectLower);");
                writer.Line($"if ((closest == -1) || (closest >= {index}.Length)) {{ return RangeView<{element}>.Empty; }}");
                writer.Line();
                writer.Line("// every row that shares the key of the nearest one");
                writer.Line($"var row = {index}[closest];");
                writer.Line($"return FindManyCore({index}, new {comparable}({KeyParameters.ArgumentsOf(properties, "row")}));");
            }
        }

        writer.Line();
        using (writer.Block($"public RangeView<{element}> FindRangeBy{methodName}({parameters.MinDeclaration}, {parameters.MaxDeclaration})"))
        {
            writer.Line($"return FindManyRangeCore({searched}, new {comparable}({parameters.MinArguments}), new {comparable}({parameters.MaxArguments}));");
        }
    }
    // The head of a composite key is a key too: an index sorted by (Gender, Age) is sorted by Gender, so it answers
    // FindByGender without an index of its own being built and kept in memory (the leftmost prefix of a composite
    // index, in the terms of a database). Every head gets its lookups, unless something is already named so: a key
    // declared on exactly those members comes first, then the head of the primary key, then the heads of the
    // secondary keys in the order of their index numbers. Which index answers decides only the order of the rows.
    static List<(KeyBase Key, int Length)> GetPrefixLookups(GenerationContext table)
    {
        var names = new HashSet<string>(table.Keys.Select(x => x.BuildMethodName()));
        var result = new List<(KeyBase Key, int Length)>();
        var candidates = new KeyBase[] { table.PrimaryKey }.Concat(table.SecondaryKeys.ToArray().OrderBy(x => x.IndexNo));
        foreach (var key in candidates)
        {
            for (var length = 1; length < key.Properties.Length; length++)
            {
                if (names.Add(PrefixMethodName(key, length)))
                {
                    result.Add((key, length));
                }
            }
        }
        return result;
    }

    static string PrefixMethodName(KeyBase key, int length)
    {
        return string.Join("And", key.Properties.ToArray().Take(length).Select(x => x.Name));
    }

    // Find and FindRange by the first members of a composite key. The rows that share them lie together in the index of
    // the whole key, in the order of its other members; the result is a range of that index, whether or not the whole
    // key is unique. The struct compares only the members it is given, with the comparisons the index is sorted by.
    static void EmitPrefixLookups(CodeWriter writer, string element, KeyBase key, int length, KeyAccess access)
    {
        var properties = key.Properties.ToArray().Take(length).ToArray();
        var methodName = PrefixMethodName(key, length);
        var parameters = new KeyParameters(properties);
        var comparable = $"{key.IndexName}Prefix{length}Comparable";
        // a composite key is never KeysOrRows: its rows, or its rows and their keys
        var index = (access == KeyAccess.Keys) ? $"{key.TableName}, {key.KeysName}" : key.TableName;

        writer.Line($"// by the first {(length == 1 ? "member" : length + " members")} of the key {key.BuildPropertyTupleName()}, through its index: the rows come in the order of that key");
        using (writer.Block($"public RangeView<{element}> FindBy{methodName}({parameters.Declaration})"))
        {
            writer.Line($"return FindManyCore({index}, new {comparable}({parameters.Arguments}));");
        }

        writer.Line();
        using (writer.Block($"public RangeView<{element}> FindRangeBy{methodName}({parameters.MinDeclaration}, {parameters.MaxDeclaration})"))
        {
            writer.Line($"return FindManyRangeCore({index}, new {comparable}({parameters.MinArguments}), new {comparable}({parameters.MaxArguments}));");
        }

        writer.Line();
        EmitComparableStruct(writer, (access == KeyAccess.Keys) ? key.BuildTypeName() : element, comparable, properties, "IComparable", null, isTheKeyOfOneMember: false);
    }
    // The key of a lookup, as the searches take it. CompareTo orders the key and a row exactly as the comparer the index
    // is sorted with orders two keys; a different order here would search a sorted array by another order.
    static void EmitComparable(CodeWriter writer, string element, KeyBase key, KeyAccess access)
    {
        var branchless = IsBranchless(key);
        var @interface = branchless ? "IBranchlessComparable" : "IComparable";
        var properties = key.Properties.ToArray();

        if (access == KeyAccess.Rows)
        {
            writer.Line("// the key of a lookup: negative, zero or positive as it is before, at or after a row");
            EmitComparableStruct(writer, element, key.ComparableName, properties, @interface, branchless ? properties[0] : null, isTheKeyOfOneMember: false);
            return;
        }

        writer.Line("// the key of a lookup: negative, zero or positive as it is before, at or after the key of a row");
        EmitComparableStruct(writer, key.BuildTypeName(), key.ComparableName, properties, @interface, branchless ? properties[0] : null, isTheKeyOfOneMember: !key.IsComposite);

        if (access == KeyAccess.KeysOrRows)
        {
            writer.Line();
            writer.Line("// the same compared to a row, for a table whose keys run without a gap and have no array");
            EmitComparableStruct(writer, element, key.RowComparableName, properties, @interface, branchless ? properties[0] : null, isTheKeyOfOneMember: false);
        }
    }

    // A struct that holds a key, or the first members of one, and compares it member by member to what the index is
    // searched in (target): a row, or the key of a row. The key of a row is a tuple named as the row names its members,
    // so both are read the same way, except a key of one member, which is the value itself (isTheKeyOfOneMember).
    // The members of a composite key arrive one by one, as the lookups take them, and are kept together.
    static void EmitComparableStruct(CodeWriter writer, string target, string name, KeyProperty[] properties, string @interface, KeyProperty? branchless, bool isTheKeyOfOneMember)
    {
        var element = target;
        var parameters = new KeyParameters(properties);
        var keyType = (properties.Length == 1)
            ? properties[0].FullTypeName
            : "(" + string.Join(", ", properties.Select(x => x.FullTypeName + " " + x.Identifier)) + ")";
        string MemberOfOther(KeyProperty property) => isTheKeyOfOneMember ? "other" : "other." + property.Identifier;

        using (writer.Block($"readonly struct {name} : {@interface}<{element}>"))
        {
            writer.Line($"readonly {keyType} key;");
            writer.Line();
            using (writer.Block($"public {name}({parameters.Declaration})"))
            {
                writer.Line($"this.key = {parameters.Value};");
            }

            writer.Line();
            writer.Line(AggressiveInlining);
            using (writer.Block($"public int CompareTo({element} other)"))
            {
                if (properties.Length == 1)
                {
                    writer.Line($"return {CompareExpression(properties[0], "key", MemberOfOther(properties[0]))};");
                }
                else
                {
                    EmitMemberwiseCompare(writer, properties, "key", "other");
                }
            }

            if (branchless != null)
            {
                writer.Line();
                writer.Line("// (other - key - 1) is negative exactly when other <= key, and exact in a long; its sign, spread over the word, is the mask");
                writer.Line(AggressiveInlining);
                using (writer.Block($"public int AtOrAfterMask({element} other)"))
                {
                    writer.Line($"return unchecked((int)(((long){MemberOfOther(branchless)} - key - 1) >> 63));");
                }
            }
        }
    }
    // The order of a composite key or of an enum key, as the sorts take it: what DatabaseBuilder sorts the rows by, what
    // a secondary index is sorted by when a table is constructed, and what MetaIndex.Comparer returns. The default
    // comparers are not used for these. That of a tuple compares strings by the current culture: the machine that
    // builds the database and the device that loads it could then disagree on the order of the same rows. That of an
    // enum boxes both values on every comparison under Mono and IL2CPP, which is garbage on every load of a table.
    // It is a struct: the sort of an index takes it as a type argument and has the comparison compiled in, and where
    // an IComparer is asked for it is boxed. A key of one member that is not an enum is sorted by a comparer of the
    // runtime instead, which all keys of its type share: a sort compiled for every such key would cost a table more
    // to load for the first time than it saves.
    static void EmitKeyComparer(CodeWriter writer, KeyBase key)
    {
        var name = key.KeyComparerName;
        var keyType = key.BuildTypeName();

        writer.Line("// the order of the index: the same comparisons a lookup makes");
        using (writer.Block($"internal readonly struct {name} : System.Collections.Generic.IComparer<{keyType}>, System.Collections.IComparer"))
        {
            using (writer.Block($"public int Compare({keyType} x, {keyType} y)"))
            {
                if (key.IsComposite)
                {
                    EmitMemberwiseCompare(writer, key, "x", "y");
                }
                else
                {
                    writer.Line($"return {CompareExpression(key.Properties[0], "x", "y")};");
                }
            }
            writer.Line();
            using (writer.Block("int System.Collections.IComparer.Compare(object? x, object? y)"))
            {
                writer.Line($"return Compare(({keyType})x!, ({keyType})y!);");
            }
        }
    }

    // member by member, stopping at the first that differs
    static void EmitMemberwiseCompare(CodeWriter writer, KeyBase key, string left, string right)
    {
        EmitMemberwiseCompare(writer, key.Properties.ToArray(), left, right);
    }

    static void EmitMemberwiseCompare(CodeWriter writer, KeyProperty[] properties, string left, string right)
    {
        writer.Line("int c;");
        for (var i = 0; i < properties.Length; i++)
        {
            var member = properties[i].Identifier;
            var expression = CompareExpression(properties[i], left + "." + member, right + "." + member);
            writer.Line((i == properties.Length - 1)
                ? $"return {expression};"
                : $"c = {expression}; if (c != 0) {{ return c; }}");
        }
    }

    // "negative, zero or positive as left is before, at or after right", in the order the index is sorted by
    static string CompareExpression(KeyProperty property, string left, string right)
    {
        if (property.IsComparableNumberType)
        {
            return $"({left} < {right}) ? -1 : ({left} > {right}) ? 1 : 0";
        }

        if (property.EnumUnderlyingType != null)
        {
            // Comparer<TEnum>.Default orders by the underlying value. Comparing that value says the same, and does not
            // box: under Mono and IL2CPP the default comparer of an enum allocates on every comparison.
            var type = property.EnumUnderlyingType;
            if (!property.IsNullableEnum)
            {
                return $"(({type}){left} < ({type}){right}) ? -1 : (({type}){left} > ({type}){right}) ? 1 : 0";
            }

            // TEnum?: null before every value, as Comparer<TEnum?>.Default has it
            var (l, r) = ($"({type}){left}.GetValueOrDefault()", $"({type}){right}.GetValueOrDefault()");
            return $"{left}.HasValue ? ({right}.HasValue ? (({l} < {r}) ? -1 : ({l} > {r}) ? 1 : 0) : 1) : ({right}.HasValue ? -1 : 0)";
        }

        if (property.Kind == KeyTypeKind.String)
        {
            // ordinal unless [StringComparisonOption] says otherwise, alone or as a member of a composite key
            var option = property.StringComparison;
            return (option == null || option == "Ordinal")
                ? $"string.CompareOrdinal({left}, {right})"
                : $"string.Compare({left}, {right}, System.StringComparison.{option})";
        }

        return $"System.Collections.Generic.Comparer<{property.FullTypeName}>.Default.Compare({left}, {right})";
    }

    // keys a search can halve its range for without a jump: unique, one integer of 32 bits or less
    static bool IsBranchless(KeyBase key)
    {
        return !key.IsNonUnique && !key.IsComposite && key.Properties[0].Kind == KeyTypeKind.Integer32;
    }

    // The type the distance between two keys is computed in. A difference of sorted keys never exceeds the unsigned
    // range of their width, so unchecked subtraction followed by this cast is exact even across the sign.
    static string UnsignedDistanceType(KeyBase key)
    {
        return (key.Properties[0].Kind == KeyTypeKind.Integer64) ? "ulong" : "uint";
    }

    static void EmitCreateMetaTable(CodeWriter writer, GenerationContext table)
    {
        var element = table.FullTypeName;

        using (writer.Block("public static MasterMemory.Meta.MetaTable CreateMetaTable()"))
        {
            writer.Line($"return new MasterMemory.Meta.MetaTable(typeof({element}), typeof({table.ClassName}Table), {table.MemoryTableNameLiteral},");
            writer.Indent();

            writer.Line("new MasterMemory.Meta.MetaProperty[]");
            using (writer.OpenScope(","))
            {
                foreach (var property in table.Properties)
                {
                    writer.Line($"new MasterMemory.Meta.MetaProperty(typeof({element}).GetProperty(\"{property.Name}\")!),");
                }
            }

            writer.Line("new MasterMemory.Meta.MetaIndex[]");
            using (writer.OpenScope(");"))
            {
                foreach (var key in table.Keys)
                {
                    writer.Line("new MasterMemory.Meta.MetaIndex(new System.Reflection.PropertyInfo[]");
                    var isPrimary = key.IsPrimary ? "true" : "false";
                    var isUnique = key.IsNonUnique ? "false" : "true";
                    using (writer.OpenScope($", {isPrimary}, {isUnique}, {key.BuildComparer("")}),"))
                    {
                        foreach (var keyProperty in key.Properties)
                        {
                            writer.Line($"typeof({element}).GetProperty(\"{keyProperty.Name}\")!,");
                        }
                    }
                }
            }

            writer.Unindent();
        }
    }
}
