using MessagePack;
using System;
using System.Threading;

namespace MasterMemory
{
    /// <summary>
    /// How the tables of a database are read and written: the formatters of the rows, the processor the tables are
    /// compressed with, whether strings are interned. One instance is given to the database and to the builder alike,
    /// and is meant to be made once and kept: it holds what MessagePack has made for the formatters, and the pool of
    /// the strings that were interned, so that the next database shares both.
    /// </summary>
    /// <remarks>
    /// <code>
    /// static readonly MemoryDatabaseOptions options = new MemoryDatabaseOptions { MessageProcessor = new Lz4BlockProcessor() };
    ///
    /// var binary = new DatabaseBuilder(options).Append(rows).Build();
    /// var database = new MemoryDatabase(binary, options);
    /// </code>
    /// A changed copy is made with <c>with</c>: <c>options with { InternString = false }</c>. A copy starts with nothing
    /// of what the original holds: it has a pool of its own.
    /// </remarks>
    public sealed record MemoryDatabaseOptions
    {
        // The formatters of the default factory are the same for every options that have no factory of their own.
        // Master data is not attacker-controlled input, so the dictionaries and sets inside a row keep the default comparer.
        static readonly MessagePackFormatterResolver defaultResolver = CreateResolver(MessagePackFormatterFactory.DefaultAot);

        // What MessagePack made for these options: serializer options over a resolver. A resolver is where the
        // formatters of a factory chain are kept once they are made, so each of the two is first of all a cache of
        // formatters. Neither is a part of what the options say: a copy made by `with` starts without them (the copy
        // constructor below), and two options that say the same are equal whatever they hold.
        //
        // The chain as the options have it: FormatterFactory, or DefaultAot. A builder writes with it, and a database
        // reads with it when strings are not interned.
        MessagePackSerializerOptions? serializerOptions;

        // The same chain with MessagePack's interning factory in front of it, which a database reads with when strings
        // are interned. Its resolver has formatters of its own for that chain, and it is also where the pool of
        // interned strings is: the pool is the interning factory's, and nothing but this chain has that factory.
        MessagePackSerializerOptions? serializerOptionsWithInterning;

        public MemoryDatabaseOptions()
        {
        }

        // what `with` calls
        MemoryDatabaseOptions(MemoryDatabaseOptions original)
        {
            InternString = original.InternString;
            FormatterFactory = original.FormatterFactory;
            MessageProcessor = original.MessageProcessor;
        }

        /// <summary>
        /// Whether a string is one object wherever it occurs: in two rows, in two tables, and in two databases that are
        /// read with these options. The default is true. It is about reading; a builder writes the same either way.
        /// </summary>
        /// <remarks>
        /// The pool that finds a string that was read before belongs to these options. Every database read with them
        /// goes through it, so a database that is loaded again (master data that is reloaded while the application
        /// runs) gets the string objects the one before it has, for every string that did not change. The pool keeps
        /// its strings alive as long as the options are, also when no database has them any more;
        /// <see cref="ClearInternedStrings"/> lets go of them. A database does not hold on to the options it was read
        /// with: options that are not kept are collected, and their pool with them, once the database is loaded. So is
        /// the pool of a database that is given no options, which has options made for itself.
        /// </remarks>
        public bool InternString { get; init; } = true;

        /// <summary>
        /// The formatters of the rows and their members. The default, null, is
        /// <see cref="MessagePackFormatterFactory.DefaultAot"/>: source-generated and built-in formatters only, the
        /// same on the JIT as under IL2CPP and Native AOT.
        /// </summary>
        public MessagePackFormatterFactory? FormatterFactory { get; init; }

        /// <summary>
        /// What the tables are compressed with: a builder writes them through it, and a database reads them through
        /// it. The default, null, leaves a table as it is. The Lz4BlockProcessor of the MessagePack.LZ4 package is what
        /// a database built by MasterMemory v3 is read with; a processor also reads a table that is not compressed.
        /// </summary>
        public MessagePackMessageProcessor? MessageProcessor { get; init; }

        /// <summary>
        /// Lets go of the pool of interned strings: of the pool itself, not only of what is in it. The strings stay
        /// with the databases that have them. The next database read with these options starts a new pool, so it does
        /// not share its strings with the ones before it. A database that is being read meanwhile finishes with the
        /// pool it started with.
        /// </summary>
        /// <remarks>
        /// For options that are kept while databases come and go, to drop the strings that no database has any more;
        /// and after the only database there will be is loaded, as the pool is of no use from then on.
        /// </remarks>
        public void ClearInternedStrings()
        {
            // TODO: MessagePack 4.0.0. Its StringInterningFormatterFactory has Clear(), which empties the pool and
            // nothing else; 4.0.0-rc.1 does not have it. When the package reference becomes 4.0.0:
            //   - keep the factory in a field (StringInterningFormatterFactory? interningFactory), made in
            //     CreateInterningResolver by Publish, so that two threads end up with one factory
            //   - here, in place of the line below: Volatile.Read(ref interningFactory)?.Clear();
            //   - take Skip off CompatibilityTest.ClearInternedStringsKeepsTheFormatters
            //   - say so in the summary above, in the comments of the two fields and of CreateInterningResolver,
            //     and in the README: the formatters stay, and a database that is being read meanwhile goes on in
            //     the emptied pool
            //
            // Until then the pool cannot be had without the chain it is in, so the whole of it goes: the pool, and
            // the formatters that were made for reading with it. The next database makes them again.
            // What a builder writes with (serializerOptions) is another chain and stays.
            Volatile.Write(ref serializerOptionsWithInterning, null);
        }

        public bool Equals(MemoryDatabaseOptions? other)
        {
            return other is not null
                && InternString == other.InternString
                && Equals(FormatterFactory, other.FormatterFactory)
                && Equals(MessageProcessor, other.MessageProcessor);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = InternString ? 1 : 0;
                hash = (hash * 397) ^ (FormatterFactory?.GetHashCode() ?? 0);
                hash = (hash * 397) ^ (MessageProcessor?.GetHashCode() ?? 0);
                return hash;
            }
        }

        // What a database and a builder keep of the options they were given: what the options say, so that a builder
        // made from a database writes the way the database was read, and the formatters a builder writes with
        // (serializerOptions). Not the chain that interns, and so not the pool. A database lives long and the pool is of use only while databases are being read, so the pool stays
        // with the instance the application has: it goes when the application lets go of that instance or calls
        // ClearInternedStrings, whatever databases there still are.
        internal MemoryDatabaseOptions WithoutPool()
        {
            var copy = new MemoryDatabaseOptions(this);
            copy.serializerOptions = GetWriteOptions();
            return copy;
        }

        // What a builder writes with, and a database reads with when strings are not interned. Made once.
        internal MessagePackSerializerOptions GetWriteOptions()
        {
            return Volatile.Read(ref serializerOptions)
                ?? Publish(ref serializerOptions, CreateOptions(FormatterFactory == null ? defaultResolver : CreateResolver(FormatterFactory)));
        }

        // What a database is read with. Made once, and again after ClearInternedStrings.
        internal MessagePackSerializerOptions GetReadOptions()
        {
            if (!InternString)
            {
                return GetWriteOptions();
            }

            return Volatile.Read(ref serializerOptionsWithInterning) ?? Publish(ref serializerOptionsWithInterning, CreateOptions(CreateInterningResolver()));
        }

        // MessagePack's StringInterningFormatterFactory, in front of everything else: a string that was read before is
        // looked up in its pool and the instance found there is used (on .NET 9 and later by its characters, so a
        // string that is already there is not allocated a second time). It is put in front here and not by the
        // application, because a resolver does not give its chain back: nothing can be put in front of options that
        // are made already.
        //
        // The factory is made here and nothing else has it, so its pool is reached through these options only. That
        // is what makes letting go of the resolver the same as letting go of the pool: there is no set to empty (which
        // would keep the memory it had grown to), and nothing to lock.
        MessagePackFormatterResolver CreateInterningResolver()
        {
            return CreateResolver(MessagePackFormatterFactory.Combine(new StringInterningFormatterFactory(), FormatterFactory ?? MessagePackFormatterFactory.DefaultAot));
        }

        MessagePackSerializerOptions CreateOptions(MessagePackFormatterResolver resolver)
        {
            return new MessagePackSerializerOptions(resolver) { MessageProcessor = MessageProcessor };
        }

        static MessagePackFormatterResolver CreateResolver(MessagePackFormatterFactory factory)
        {
            return new MessagePackFormatterResolver(factory) { HashFloodingResistant = false };
        }

        // Two threads that come here at the same time both get the one that was stored first: databases that are
        // loaded at the same time have to end up with one pool.
        static MessagePackSerializerOptions Publish(ref MessagePackSerializerOptions? field, MessagePackSerializerOptions made)
        {
            return Interlocked.CompareExchange(ref field, made, null) ?? made;
        }
    }
}

#if !NET5_0_OR_GREATER

namespace System.Runtime.CompilerServices
{
    // what the compiler asks for where a property has an init accessor; in the framework from .NET 5 on
    internal static class IsExternalInit
    {
    }
}

#endif
