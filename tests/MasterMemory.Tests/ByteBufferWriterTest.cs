using System;
using System.Linq;

namespace MasterMemory.Tests
{
    // The buffer the tables of a database are serialized into. A database is one binary, so the buffer is one array
    // and ends where an array does: at 2 GB. None of this allocates anything of that size; how the buffer grows is a
    // function of two numbers.
    public class ByteBufferWriterTest
    {
        const int Gigabyte = 1 << 30;

        [Fact]
        public void TheBufferDoublesAndStopsWhereAnArrayDoes()
        {
            ByteBufferWriter.NextCapacity(1024, 1025).ShouldBe(2048);
            ByteBufferWriter.NextCapacity(1024, 5000).ShouldBe(5000);
            ByteBufferWriter.NextCapacity(Gigabyte / 2, Gigabyte / 2 + 1).ShouldBe(Gigabyte);

            // Twice a gigabyte is not an int. Taken for one it came out negative, the buffer grew to what was asked for
            // and no further, and every few kilobytes after the first gigabyte copied all of it: a database of more than
            // 1 GB was never finished.
            ByteBufferWriter.NextCapacity(Gigabyte, Gigabyte + 1L).ShouldBe(ByteBufferWriter.MaxLength);
            ByteBufferWriter.NextCapacity(Gigabyte + 4096, Gigabyte + 8192L).ShouldBe(ByteBufferWriter.MaxLength);
            ByteBufferWriter.NextCapacity(ByteBufferWriter.MaxLength - 1, ByteBufferWriter.MaxLength).ShouldBe(ByteBufferWriter.MaxLength);

            ByteBufferWriter.MaxLength.ShouldBe(Array.MaxLength);
        }

        // More than an array can hold is said as what it is, with what can be done about it. The array would say that
        // an argument was out of range.
        [Fact]
        public void MoreThanADatabaseCanBeIsSaidSo()
        {
            foreach (var required in new[] { ByteBufferWriter.MaxLength + 1L, int.MaxValue, int.MaxValue + 1L, 5L * Gigabyte, long.MaxValue })
            {
                var grow = Should.Throw<InvalidOperationException>(() => ByteBufferWriter.NextCapacity(Gigabyte, required));
                grow.Message.ShouldContain("larger than 2 GB");
                grow.Message.ShouldContain(required.ToString("N0"));
                grow.Message.ShouldContain("MessageProcessor");

                Should.Throw<InvalidOperationException>(() => ByteBufferWriter.ThrowIfLargerThanAnArray(required)).Message.ShouldContain("larger than 2 GB");
            }

            ByteBufferWriter.ThrowIfLargerThanAnArray(ByteBufferWriter.MaxLength);
            ByteBufferWriter.ThrowIfLargerThanAnArray(0);
        }

        [Fact]
        public void WhatIsWrittenIsWhatIsThere()
        {
            var writer = new ByteBufferWriter();
            var expected = new byte[100_000];
            new Random(1).NextBytes(expected);

            // in pieces of every kind: a size that is asked for, no size, more than the buffer has
            var written = 0;
            var sizes = new[] { 1, 0, 7, 1023, 0, 4096, 1, 0, 20_000, 3 };
            for (var i = 0; written < expected.Length; i++)
            {
                var hint = sizes[i % sizes.Length];
                var memory = writer.GetMemory(hint);
                if (hint == 0) memory.Length.ShouldBeGreaterThan(0); else memory.Length.ShouldBe(hint);

                var count = Math.Min(memory.Length, expected.Length - written);
                expected.AsSpan(written, count).CopyTo(memory.Span);
                writer.Advance(count);
                written += count;
                writer.CurrentOffset.ShouldBe(written);
            }

            writer.WrittenSpan.ToArray().ShouldBe(expected);
            writer.WrittenMemory.ToArray().ShouldBe(expected);
            writer.WrittenSegment.ToArray().ShouldBe(expected);

            // a span is the same memory
            var span = writer.GetSpan(4);
            span.Length.ShouldBe(4);
            span[0] = 0xAB;
            writer.Advance(1);
            writer.WrittenSpan[expected.Length].ShouldBe((byte)0xAB);
        }

        [Fact]
        public void WhatWasNotHandedOutCannotBeAdvancedOver()
        {
            var writer = new ByteBufferWriter();
            Should.Throw<ArgumentOutOfRangeException>(() => writer.GetMemory(-1));
            Should.Throw<ArgumentOutOfRangeException>(() => writer.Advance(-1));

            var free = writer.GetMemory().Length;
            Should.Throw<ArgumentOutOfRangeException>(() => writer.Advance(free + 1));
            writer.Advance(free);
            writer.CurrentOffset.ShouldBe(free);
        }

        // The same holds for a finished database, the header included: Build and WriteToStream say it before either
        // makes or writes anything. A builder of a database of ordinary size is not in their way.
        [Fact]
        public void AnOrdinaryDatabaseIsBuiltAndWrittenAsBefore()
        {
            var builder = GoldenData.CreateBuilder();
            var binary = builder.Build();

            using var stream = new System.IO.MemoryStream();
            builder.WriteToStream(stream);
            stream.ToArray().ShouldBe(binary);

            new MemoryDatabase(binary).SampleTable.Count.ShouldBe(GoldenData.Samples().Count());
        }
    }
}
