using MasterMemory.Tests.Fuzz.Target;
using MasterMemory.Tests.Fuzz.Target.Tables;
using Shouldly;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;
using FuzzBuilder = MasterMemory.Tests.Fuzz.Target.DatabaseBuilder;
using FuzzDatabase = MasterMemory.Tests.Fuzz.Target.MemoryDatabase;

namespace MasterMemory.Tests
{
    // An index whose key holds no reference has the keys of its rows in an array beside them, which is what its
    // lookups search. What the lookups answer is the business of FindFuzzTest and FindSpecificationTest; here it is
    // the arrays themselves: that keys[i] is the key of rows[i], whichever way the index was made, and which index
    // has one.
    public class KeyArrayTest
    {
        static FuzzRow Row(int id, Random random) => new FuzzRow
        {
            Id = id,
            Serial = random.NextInt64(),
            Group = random.Next(0, 20),
            Seq = id,
            Bucket = random.Next(0, 5),
            Name = "name" + random.Next(0, 30),
            Kind = (FuzzKind)random.Next(0, 4),
            Code = "code-" + id,
            Score = random.Next(0, 50) * 0.5,
        };

        // every key array of a table, with the rows and the selector of its index; Keys is null where the field is
        static List<(string Index, FuzzRow[] Rows, Array Keys, Delegate Selector)> KeyArrays(FuzzRowTable table)
        {
            const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var result = new List<(string, FuzzRow[], Array, Delegate)>();
            foreach (var field in typeof(FuzzRowTable).GetFields(Flags).Where(x => x.Name.EndsWith("Keys", StringComparison.Ordinal)))
            {
                var index = field.Name.Substring(0, field.Name.Length - "Keys".Length);
                var rows = (index == "primaryIndex") ? table.GetRawDataUnsafe() : (FuzzRow[])typeof(FuzzRowTable).GetField(index, Flags).GetValue(table);
                var selector = (Delegate)typeof(FuzzRowTable).GetField(index + "Selector", Flags).GetValue(table);
                result.Add((index, rows, (Array)field.GetValue(table), selector));
            }
            return result;
        }

        static void ShouldHoldTheKeysOfTheRows(FuzzRowTable table, bool primaryKeyHasGaps)
        {
            var arrays = KeyArrays(table);

            // the primary key and the indexes of Serial, Group, (Group, Seq), Kind, Score and (Bucket, Kind, Seq);
            // not those with a string: Name, (Name, Kind) and Code
            arrays.Select(x => x.Index).OrderBy(x => x, StringComparer.Ordinal).ShouldBe(new[]
            {
                "primaryIndex", "secondaryIndex0", "secondaryIndex1", "secondaryIndex3", "secondaryIndex5", "secondaryIndex7", "secondaryIndex8",
            });

            foreach (var (index, rows, keys, selector) in arrays)
            {
                if (index == "primaryIndex" && !primaryKeyHasGaps)
                {
                    keys.ShouldBeNull();
                    continue;
                }

                keys.ShouldNotBeNull(index);
                keys.Length.ShouldBe(rows.Length, index);
                rows.Length.ShouldBe(table.Count, index);
                for (var i = 0; i < rows.Length; i++)
                {
                    keys.GetValue(i).ShouldBe(selector.DynamicInvoke(rows[i]), $"{index}[{i}]");
                }
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(17)]
        [InlineData(300)]
        [InlineData(5000)]
        public void EveryKeyArrayHoldsTheKeysOfItsRows(int count)
        {
            var random = new Random(count);
            var rows = Enumerable.Range(0, count).Select(i => Row(i * 3 + 1, random)).ToArray();

            // an empty table has an empty array, and a table of one row no gap
            ShouldHoldTheKeysOfTheRows(new FuzzRowTable(rows), primaryKeyHasGaps: count != 1);
        }

        // Rows that are in the order of a secondary key already are not sorted, and the keys read out of them are
        // the array as they are: the other way through the sort.
        [Fact]
        public void AnIndexThatIsInOrderAlready()
        {
            var random = new Random(4);
            var rows = Enumerable.Range(0, 400).Select(i => Row(i * 2, random)).ToArray();
            foreach (var row in rows)
            {
                row.Serial = row.Id * 10L;
                row.Group = row.Id / 7;
                row.Bucket = row.Id / 50;
                row.Kind = (FuzzKind)(row.Id / 250);
                row.Score = row.Id * 0.25;
            }

            ShouldHoldTheKeysOfTheRows(new FuzzRowTable(rows), primaryKeyHasGaps: true);
        }

        // a table out of a database binary, and one a builder made of the tables of another database
        [Fact]
        public void ThroughADatabase()
        {
            var random = new Random(5);
            var rows = Enumerable.Range(0, 300).Select(i => Row(i * 5, random)).OrderBy(_ => random.Next()).ToArray();

            var db = new FuzzDatabase(new FuzzBuilder().Append(rows).Build());
            ShouldHoldTheKeysOfTheRows(db.FuzzRowTable, primaryKeyHasGaps: true);

            var builder = db.ToDatabaseBuilder();
            builder.AddOrReplace(new[] { Row(7, random), Row(10, random) });
            builder.RemoveFuzzRow(new[] { 15, 20 });
            var changed = builder.ToMemoryDatabase().FuzzRowTable;
            changed.Count.ShouldBe(299);
            ShouldHoldTheKeysOfTheRows(changed, primaryKeyHasGaps: true);
        }

        // A unique primary key of one integer whose values run without a gap is read at (key - first key): such a
        // table has no key array for it, and answers the same as one that has.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void APrimaryKeyWithoutAGapHasNoArray(bool withGap)
        {
            var random = new Random(6);
            var rows = Enumerable.Range(0, 100).Select(i => Row(i + 10, random)).ToArray(); // 10 .. 109
            if (withGap) rows[99].Id = 5000;                                              // 10 .. 108, 5000
            var table = new FuzzRowTable(rows);

            var keys = KeyArrays(table).Single(x => x.Index == "primaryIndex").Keys;
            if (withGap)
            {
                keys.Cast<int>().ShouldBe(rows.Select(x => x.Id));
            }
            else
            {
                keys.ShouldBeNull();
            }
            ShouldHoldTheKeysOfTheRows(table, primaryKeyHasGaps: withGap);

            for (var id = 10; id <= 108; id++)
            {
                table.FindById(id).ShouldBeSameAs(rows[id - 10]);
            }
            table.TryFindById(9, out _).ShouldBeFalse();
            table.TryFindById(110, out _).ShouldBeFalse();
            table.TryFindById(int.MinValue, out _).ShouldBeFalse();
            table.TryFindById(int.MaxValue, out _).ShouldBeFalse();
            Should.Throw<KeyNotFoundException>(() => table.FindById(9));

            table.FindClosestById(9, selectLower: true).ShouldBeNull();
            table.FindClosestById(9, selectLower: false).ShouldBeSameAs(rows[0]);
            table.FindClosestById(50, selectLower: true).ShouldBeSameAs(rows[40]);
            table.FindClosestById(6000, selectLower: true).ShouldBeSameAs(rows[99]);
            table.FindClosestById(6000, selectLower: false).ShouldBeNull();

            table.FindRangeById(12, 14).ToArray().ShouldBe(new[] { rows[2], rows[3], rows[4] });
            table.FindRangeById(0, 11).ToArray().ShouldBe(new[] { rows[0], rows[1] });
            table.FindRangeById(105, 108).Count.ShouldBe(4);
            table.FindRangeById(int.MinValue, int.MaxValue).Count.ShouldBe(100);
        }

        // Keys that look as if they ran without a gap and do not, because one is there twice: the table has no array
        // (first and last say "no gap"), a key at its position is found there, and every other one in the rows.
        [Fact]
        public void AKeyThatIsThereTwiceInATableWithoutAnArray()
        {
            var random = new Random(7);
            var rows = new[] { Row(1, random), Row(2, random), Row(2, random), Row(4, random) };
            var table = new FuzzRowTable(rows);

            KeyArrays(table).Single(x => x.Index == "primaryIndex").Keys.ShouldBeNull();
            table.FindById(1).ShouldBeSameAs(rows[0]);
            table.FindById(4).ShouldBeSameAs(rows[3]);
            table.FindById(2).Id.ShouldBe(2);
            table.TryFindById(3, out _).ShouldBeFalse();
            table.FindRangeById(2, 4).Count.ShouldBe(3);
        }
    }
}
