using System;
using System.Buffers;

namespace MasterMemory
{
    // What the tables of a database are serialized into, one after another: one array that grows.
    //
    // A database is one binary and is read from one array or span, so it cannot be larger than an array can be. That
    // is where this stops, and says so: what the array itself would say is that an argument was out of range.
    internal class ByteBufferWriter : IBufferWriter<byte>
    {
        // The most elements an array of bytes can have: Array.MaxLength, which the netstandard targets do not have.
        internal const int MaxLength = 0x7FFFFFC7;

        byte[] buffer;
        int index;

        public int CurrentOffset => index;
        public ReadOnlySpan<byte> WrittenSpan => buffer.AsSpan(0, index);
        public ReadOnlyMemory<byte> WrittenMemory => new ReadOnlyMemory<byte>(buffer, 0, index);
        public ArraySegment<byte> WrittenSegment => new ArraySegment<byte>(buffer, 0, index);

        public ByteBufferWriter()
        {
            buffer = new byte[1024];
            index = 0;
        }

        public void Advance(int count)
        {
            if (count < 0 || count > buffer.Length - index)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }
            index += count;
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            if (sizeHint < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(sizeHint));
            }

            // no size asked for: whatever is free, and at least something
            if (sizeHint == 0)
            {
                if (buffer.Length == index)
                {
                    Grow(1024);
                }
                return new Memory<byte>(buffer, index, buffer.Length - index);
            }

            if (buffer.Length - index < sizeHint)
            {
                Grow(sizeHint);
            }
            return new Memory<byte>(buffer, index, sizeHint);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            return GetMemory(sizeHint).Span;
        }

        void Grow(int needed)
        {
            Array.Resize(ref buffer, NextCapacity(buffer.Length, (long)index + needed));
        }

        // Twice what there is, so that the bytes written so far are copied a number of times that does not grow with
        // their number; more than that if more is asked for at once; and never more than an array can be. The sizes are
        // computed as long: twice a capacity of 1 GB is not an int, and taken for one it came out negative, which left
        // the buffer to grow by no more than what was asked for each time, copying the gigabyte it had on every call.
        internal static int NextCapacity(int capacity, long required)
        {
            ThrowIfLargerThanAnArray(required);
            return (int)Math.Min(MaxLength, Math.Max((long)capacity * 2, required));
        }

        // required: the tables so far and what is about to be written, or the header and the tables of a finished database
        internal static void ThrowIfLargerThanAnArray(long required)
        {
            if (required > MaxLength)
            {
                throw new InvalidOperationException(
                    $"The database is larger than 2 GB: it needs {required:N0} bytes, and a database is one binary of at most {MaxLength:N0} bytes, the most an array can hold. " +
                    "Split the tables over more than one database, make the rows smaller (integer keys instead of member names, [MessagePackObject] with [Key(n)]), " +
                    "or compress the tables (MemoryDatabaseOptions.MessageProcessor).");
            }
        }
    }
}
