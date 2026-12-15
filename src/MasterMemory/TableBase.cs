using MasterMemory.Internal;
using MasterMemory.Validation;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace MasterMemory
{
    public abstract class TableBase<TElement> : Validation.IValidationTable
    {
        protected readonly TElement[] data;

        /// <summary>
        /// The row count up to which a generated lookup that searches the rows calls
        /// <see cref="FindIndexByBranchlessSearch"/>, and above which it calls <see cref="FindIndexByBinarySearch"/>.
        /// Measured on x64 (.NET 10): 2.8 times faster than the jumping search at 100 rows, twice at 10,000 and at
        /// 30,000, 1.3 times at 100,000, and two to three times slower from 300,000 rows on, where the jumps let the
        /// processor load the next row ahead of time. The switch is set well below that crossing, since a device with
        /// smaller caches reaches it earlier.
        /// A lookup that searches an array of keys switches at <see cref="BranchlessKeySearchMaxLength"/>.
        /// </summary>
        protected const int BranchlessSearchMaxLength = 32768;

        /// <summary>
        /// The same switch for a generated lookup that searches an array of keys. A step in the rows reads a reference
        /// and the row it leads to, a step in the keys four bytes of one array: as many keys take a fraction of the
        /// caches, and the crossing is further out.
        /// Measured on x64 (.NET 10), keys looked up in a loop. On one processor the search without jumps is 1.5 to
        /// 2.6 times faster up to 100,000 keys and a quarter slower at 1,000,000. On another it is 2.2 times faster up
        /// to 100,000, 1.6 to 1.9 times from 200,000 to 1,000,000 and 1.2 times at 3,000,000; where the key of a
        /// lookup comes out of the lookup before, 1.3 to 1.4 times up to 200,000, 1.1 times at 1,000,000 and slower
        /// at 3,000,000. The switch is set where the two agree.
        /// The size is not all of it. Where every lookup lands in another table, and the caches have little of it,
        /// the search without jumps is the slower one at every size from a few hundred keys on, below the switch as
        /// above it: up to a quarter while the keys are still in a cache, 1.5 to 1.75 times when they come from
        /// memory, since its steps wait for one another and the jumps load the next step ahead of time. No switch by
        /// size tells the one use from the other; this one is set for a table that is in use.
        /// </summary>
        protected const int BranchlessKeySearchMaxLength = 131072;

        // Common Properties
        public int Count => data.Length;
        public RangeView<TElement> All => new RangeView<TElement>(data);
        public ReverseRangeView<TElement> AllReverse => new RangeView<TElement>(data).Reverse;
        public TElement[] GetRawDataUnsafe() => data;

        Type Validation.IValidationTable.ElementType => typeof(TElement);
        object Validation.IValidationTable.Rows => All.AsReadOnlyList();

        public TableBase(TElement[] sortedData)
        {
            this.data = sortedData;
        }

        // Validate

        /// <summary>
        /// Reports every row whose key another row has already. Rows of one key lie next to each other in the index of
        /// that key, and what one key is, is decided by the comparison the index is sorted and searched by: under
        /// OrdinalIgnoreCase "abc" and "ABC" are one key, and a lookup finds only one of the two rows.
        /// </summary>
        static protected void ValidateUniqueCore<TKey>(TElement[] indexArray, Func<TElement, TKey> keySelector, IComparer<TKey> comparer, string message, ValidateResult resultSet)
        {
            if (indexArray.Length == 0) return;

            var previous = keySelector(indexArray[0]);
            for (int i = 1; i < indexArray.Length; i++)
            {
                var item = indexArray[i];
                var v = keySelector(item);
                if (comparer.Compare(previous, v) == 0)
                {
                    resultSet.AddFail(typeof(TElement), "Unique failed: " + message + ", value = " + v, item!);
                }
                previous = v;
            }
        }

        // Util

        /// <summary>
        /// A secondary index: the rows of the table in a new array, in the order of another key. Rows that share that
        /// key are in the order they have in the table, the order of the primary key.
        /// </summary>
        /// <param name="sortBuffer">
        /// What the sort works in. The constructor of a table declares one, null, and hands it to the sort of each of
        /// its indexes: the first makes the buffer and the others use it again.
        /// </param>
        protected TElement[] CloneAndSortBy<TKey, TComparer>(Func<TElement, TKey> indexSelector, TComparer comparer, ref int[]? sortBuffer)
            where TComparer : IComparer<TKey>
        {
            return CloneAndSortBy(data, indexSelector, comparer, ref sortBuffer);
        }

        /// <summary>
        /// The rows in a new array, in the order of a key; rows that share the key in the order they are in
        /// <paramref name="rows"/>.
        /// </summary>
        static protected TElement[] CloneAndSortBy<TKey, TComparer>(TElement[] rows, Func<TElement, TKey> keySelector, TComparer comparer)
            where TComparer : IComparer<TKey>
        {
            int[]? sortBuffer = null;
            return CloneAndSortBy(rows, keySelector, comparer, ref sortBuffer);
        }

        static TElement[] CloneAndSortBy<TKey, TComparer>(TElement[] rows, Func<TElement, TKey> keySelector, TComparer comparer, ref int[]? sortBuffer)
            where TComparer : IComparer<TKey>
        {
            return StableSort.Sort(rows, KeysOf(rows, keySelector), comparer, ref sortBuffer);
        }

        /// <summary>
        /// A secondary index with the keys of its rows beside them: <paramref name="keys"/>[i] is the key of the
        /// row i of the index. The lookups of the index then search the keys, which lie one after another in memory,
        /// and read a row only once it is found; searching the rows reads one object for every step, each wherever it
        /// is in memory. The sort has the keys already, so what the array costs is its memory.
        /// </summary>
        protected TElement[] CloneAndSortBy<TKey, TComparer>(Func<TElement, TKey> indexSelector, TComparer comparer, ref int[]? sortBuffer, out TKey[] keys)
            where TComparer : IComparer<TKey>
        {
            return StableSort.Sort(data, KeysOf(data, indexSelector), comparer, ref sortBuffer, out keys);
        }

        /// <summary>
        /// The key of every row, in the order of the rows: what the lookups of a primary index search in, where it
        /// has its keys in an array.
        /// </summary>
        static protected TKey[] KeysOf<TKey>(TElement[] rows, Func<TElement, TKey> keySelector)
        {
            var keys = new TKey[rows.Length];
            for (int i = 0; i < rows.Length; i++)
            {
                keys[i] = keySelector(rows[i]);
            }
            return keys;
        }

        static protected TElement ThrowKeyNotFound<TKey>(TKey key)
        {
            throw new KeyNotFoundException(FormattableString.Invariant($"DataType: {typeof(TElement).FullName}, Key: {key}"));
        }

        // An index is searched by a key that compares itself to what the index is searched in (the generated code
        // declares one struct per key): the rows of the index, or the keys of those rows where the index has them in an
        // array of their own. The searches below that take rows and keys return the rows the keys were found at.

        /// <summary>
        /// The index of the row, or of the key, <paramref name="comparable"/> compares equal to, negative when there
        /// is none. A binary search with a conditional jump per step: the better choice for a large table.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)] // a forwarding call: the search itself is not inlined
        static protected int FindIndexByBinarySearch<T, TComparable>(T[] rowsOrKeys, TComparable comparable)
            where TComparable : struct, IComparable<T>
        {
            return BinarySearch.Find(rowsOrKeys, comparable);
        }

        /// <summary>
        /// The index of the row, or of the key, <paramref name="comparable"/> compares equal to, negative when there
        /// is none. A search that halves its range without a conditional jump, at every size: the better choice up to
        /// <see cref="BranchlessSearchMaxLength"/> rows or <see cref="BranchlessKeySearchMaxLength"/> keys, and the
        /// caller's to make.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)] // a forwarding call: the search itself is not inlined
        static protected int FindIndexByBranchlessSearch<T, TComparable>(T[] rowsOrKeys, TComparable comparable)
            where TComparable : struct, IBranchlessComparable<T>
        {
            return BinarySearch.FindBranchless(rowsOrKeys, comparable);
        }

        /// <summary>
        /// The row equal to the key, or the nearest one below (<paramref name="selectLower"/>) or above it; default
        /// when there is no row on that side: the table is empty, the key is before every row and the lower one was
        /// asked for, or it is after every row and the upper one was.
        /// </summary>
        static protected TElement? FindUniqueClosestCore<TComparable>(TElement[] indexArray, TComparable comparable, bool selectLower)
            where TComparable : struct, IComparable<TElement>
        {
            return FindUniqueClosestCore(indexArray, indexArray, comparable, selectLower);
        }

        /// <summary>The same, searched in the keys of the rows: keys[i] is the key of rows[i].</summary>
        static protected TElement? FindUniqueClosestCore<TKey, TComparable>(TElement[] rows, TKey[] keys, TComparable comparable, bool selectLower)
            where TComparable : struct, IComparable<TKey>
        {
            // FindClosest answers -1 below the first key and keys.Length above the last
            var index = BinarySearch.FindClosest(keys, comparable, selectLower);
            return ((uint)index < (uint)rows.Length) ? rows[index] : default(TElement);
        }

        /// <summary>
        /// The rows from the first at or after <paramref name="min"/> to the last at or before <paramref name="max"/>,
        /// in the order of the index; its Reverse is the same rows the other way.
        /// </summary>
        static protected RangeView<TElement> FindUniqueRangeCore<TComparable>(TElement[] indexArray, TComparable min, TComparable max)
            where TComparable : struct, IComparable<TElement>
        {
            return FindUniqueRangeCore(indexArray, indexArray, min, max);
        }

        /// <summary>The same, searched in the keys of the rows: keys[i] is the key of rows[i].</summary>
        static protected RangeView<TElement> FindUniqueRangeCore<TKey, TComparable>(TElement[] rows, TKey[] keys, TComparable min, TComparable max)
            where TComparable : struct, IComparable<TKey>
        {
            var lo = BinarySearch.FindClosest(keys, min, false);
            var hi = BinarySearch.FindClosest(keys, max, true);

            if ( lo == -1 ) lo = 0;
            if ( hi == keys.Length ) hi -= 1;

            return RangeView<TElement>.FromBounds(rows, lo, hi);
        }

        // Many

        static protected RangeView<TElement> FindManyCore<TComparable>(TElement[] indexKeys, TComparable comparable)
            where TComparable : struct, IComparable<TElement>
        {
            return FindManyCore(indexKeys, indexKeys, comparable);
        }

        /// <summary>
        /// Every row <paramref name="comparable"/> compares equal to the key of, searched in the keys of the rows:
        /// keys[i] is the key of rows[i].
        /// </summary>
        static protected RangeView<TElement> FindManyCore<TKey, TComparable>(TElement[] rows, TKey[] keys, TComparable comparable)
            where TComparable : struct, IComparable<TKey>
        {
            var lo = BinarySearch.LowerBound(keys, comparable);
            if (lo == -1) return RangeView<TElement>.Empty;

            var hi = BinarySearch.UpperBound(keys, comparable);
            if (hi == -1) return RangeView<TElement>.Empty;

            return RangeView<TElement>.FromBounds(rows, lo, hi);
        }

        /// <summary>
        /// The index FindUniqueClosestCore reads its row at. For a key several rows share, the generated code takes
        /// the key found here and asks FindManyCore for all of its rows.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)] // a forwarding call: the search itself is not inlined
        static protected int FindClosestIndex<T, TComparable>(T[] rowsOrKeys, TComparable comparable, bool selectLower)
            where TComparable : struct, IComparable<T>
        {
            return BinarySearch.FindClosest(rowsOrKeys, comparable, selectLower);
        }

        /// <summary>
        /// The rows from the first at or after <paramref name="min"/> to the last at or before <paramref name="max"/>;
        /// empty when min is after max, since the last row at or before max then lies before the first at or after min.
        /// </summary>
        static protected RangeView<TElement> FindManyRangeCore<TComparable>(TElement[] indexArray, TComparable min, TComparable max)
            where TComparable : struct, IComparable<TElement>
        {
            return FindManyRangeCore(indexArray, indexArray, min, max);
        }

        /// <summary>The same, searched in the keys of the rows: keys[i] is the key of rows[i].</summary>
        static protected RangeView<TElement> FindManyRangeCore<TKey, TComparable>(TElement[] rows, TKey[] keys, TComparable min, TComparable max)
            where TComparable : struct, IComparable<TKey>
        {
            //... want lo to be the lowest  index of the values >= than min.
            //... lo should be in the range [0,arraylength]

            var lo = BinarySearch.LowerBoundClosest(keys, min);

            //... want hi to be the highest index of the values <= than max
            //... hi should be in the range [-1,arraylength-1]

            var hi = BinarySearch.UpperBoundClosest(keys, max);

            Debug.Assert( lo >= 0 );
            Debug.Assert( hi < keys.Length );

            if ( hi < lo )
               return RangeView<TElement>.Empty;

            return RangeView<TElement>.FromBounds(rows, lo, hi);
        }
    }
}
