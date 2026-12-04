using MasterMemory;
using MessagePack;
using MyProj;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

// What MasterMemory has to do in a Unity player, run as one pass that says "ok" or "FAILED" for each part and returns
// the number that failed. It has no reference to UnityEngine, so the same file is compiled and run by the .NET SDK as
// a first check of the checks themselves; MasterMemoryCheckRunner runs it in the editor and in a player.
public static class MasterMemoryChecks
{
    public static int Run(StringBuilder log)
    {
        var failed = 0;

        void Check(string name, Action body)
        {
            try
            {
                body();
                log.AppendLine("ok      " + name);
            }
            catch (Exception ex)
            {
                failed++;
                log.AppendLine("FAILED  " + name);
                log.AppendLine("        " + ex.ToString().Replace("\n", "\n        "));
            }
        }

        var monsters = CreateMonsters();
        var items = CreateItems();
        byte[] binary = null;
        MemoryDatabase database = null;

        Check("build and load", () =>
        {
            binary = new DatabaseBuilder().Append(monsters).Append(items).Build();
            database = new MemoryDatabase(binary);
            Equal(monsters.Length, database.CheckMonsterTable.Count, "monsters");
            Equal(items.Length, database.CheckItemTable.Count, "items");
        });

        if (database == null)
        {
            return failed; // nothing below can run
        }

        Check("load: memory in parallel, span", () =>
        {
            Equal(monsters.Length, new MemoryDatabase(new ReadOnlyMemory<byte>(binary), null, 4).CheckMonsterTable.Count, "memory, in parallel");
            Equal(items.Length, new MemoryDatabase(new ReadOnlySpan<byte>(binary)).CheckItemTable.Count, "span");

            // a part of a larger buffer
            var buffer = new byte[binary.Length + 64];
            for (var i = 0; i < buffer.Length; i++) buffer[i] = 0xC1;
            Array.Copy(binary, 0, buffer, 17, binary.Length);
            Equal("Dragon", new MemoryDatabase(new ReadOnlySpan<byte>(buffer, 17, binary.Length)).CheckMonsterTable.FindByMonsterId(77).Name, "a slice");
        });

        Check("lookup: unique keys", () =>
        {
            var table = database.CheckMonsterTable;
            Equal("Dragon", table.FindByMonsterId(77).Name, "FindByMonsterId");
            Equal(true, table.TryFindByMonsterId(10, out var slime) && slime.Name == "Slime", "TryFindByMonsterId");
            Equal(false, table.TryFindByMonsterId(11, out _), "TryFindByMonsterId of a key that is not there");
            Throws<KeyNotFoundException>(() => table.FindByMonsterId(11), "FindByMonsterId of a key that is not there");
            Equal(20, table.FindClosestByMonsterId(25, selectLower: true).MonsterId, "FindClosestByMonsterId, lower");
            Equal(30, table.FindClosestByMonsterId(25, selectLower: false).MonsterId, "FindClosestByMonsterId, upper");
            Equal(3, table.FindRangeByMonsterId(15, 45).Count, "FindRangeByMonsterId");

            Equal(300L, database.CheckItemTable.FindByCode("potion").Price, "a string key");
            Equal(false, database.CheckItemTable.TryFindByCode("Potion", out _), "a string key is ordinal");
        });

        Check("lookup: non-unique, enum and composite keys", () =>
        {
            var table = database.CheckMonsterTable;
            Equal(2, table.FindByLevel(5).Count, "FindByLevel");
            Equal(0, table.FindByLevel(6).Count, "FindByLevel of a key that is not there");
            Equal(3, table.FindRangeByLevel(5, 10).Count, "FindRangeByLevel");
            Equal(2, table.FindByElement(CheckElement.Fire).Count, "FindByElement");
            Equal(1, table.FindByElementAndLevel(CheckElement.Water, 5).Count, "FindByElementAndLevel");
            Equal("Slime", table.FindByElementAndLevel(CheckElement.Water, 5)[0].Name, "FindByElementAndLevel, the row");
            Equal(2, table.FindRangeByElementAndLevel(CheckElement.Fire, 0, CheckElement.Fire, 100).Count, "FindRangeByElementAndLevel");
            Equal(2, database.CheckItemTable.FindByCategory(1).Count, "FindByCategory");
        });

        Check("views: foreach, span, reverse, list and LINQ", () =>
        {
            var all = database.CheckMonsterTable.All;
            var sum = 0;
            foreach (var monster in all) sum += monster.MonsterId;
            Equal(monsters.Sum(x => x.MonsterId), sum, "foreach");

            var span = all.AsSpan();
            Equal(10, span[0].MonsterId, "span, first");
            Equal(77, all.Reverse[0].MonsterId, "reverse, first");
            Equal(77, database.CheckMonsterTable.AllReverse.First.MonsterId, "AllReverse");
            Equal(10, all.First.MonsterId, "First");
            Equal(77, all.Last.MonsterId, "Last");

            var names = all.AsReadOnlyList().Where(x => x.Level >= 10).Select(x => x.Name).ToArray();
            Equal("Golem,Phoenix,Dragon", string.Join(",", names), "LINQ over AsReadOnlyList");
            Equal(monsters.Length, all.ToArray().Length, "ToArray");
            Equal(5, database.CheckMonsterTable.SortByLevel[0].Level, "SortByLevel");
        });

        Check("strings are interned within a database", () =>
        {
            var table = database.CheckMonsterTable;
            Equal(false, ReferenceEquals(monsters[0].Note, monsters[1].Note), "the rows that went in have a string object each");
            Equal(true, ReferenceEquals(table.FindByMonsterId(10).Note, table.FindByMonsterId(20).Note), "the same string in two rows is one object");

            var plain = new MemoryDatabase(binary, new MemoryDatabaseOptions { InternString = false }).CheckMonsterTable;
            Equal(false, ReferenceEquals(plain.FindByMonsterId(10).Note, plain.FindByMonsterId(20).Note), "not when InternString is false");

            Equal(false, ReferenceEquals(table.FindByMonsterId(10).Note, new MemoryDatabase(binary).CheckMonsterTable.FindByMonsterId(10).Note), "a database without options has a pool of its own");
        });

        Check("options: shared pool, ClearInternedStrings, a factory of the application's", () =>
        {
            var options = new MemoryDatabaseOptions { FormatterFactory = MessagePackFormatterFactory.DefaultAot };
            var first = new MemoryDatabase(binary, options).CheckMonsterTable.FindByMonsterId(10).Note;
            var second = new MemoryDatabase(binary, options, 2).CheckMonsterTable.FindByMonsterId(20).Note;
            Equal(true, ReferenceEquals(first, second), "databases read with the same options share their strings");

            options.ClearInternedStrings();
            Equal(false, ReferenceEquals(first, new MemoryDatabase(binary, options).CheckMonsterTable.FindByMonsterId(10).Note), "an emptied pool after ClearInternedStrings");

            var written = new DatabaseBuilder(options).Append(monsters).Build();
            Equal(monsters.Length, new MemoryDatabase(written, options with { InternString = false }).CheckMonsterTable.Count, "a builder and a copy made by with");
        });

        Check("the table arrays are registered with MessagePack", () =>
        {
            var bytes = MessagePackSerializer.Serialize(monsters, MessagePackSerializerOptions.DefaultAot);
            Equal(monsters.Length, MessagePackSerializer.Deserialize<CheckMonster[]>(bytes, MessagePackSerializerOptions.DefaultAot).Length, "CheckMonster[] through DefaultAot");
            var itemBytes = MessagePackSerializer.Serialize(items, MessagePackSerializerOptions.DefaultAot);
            Equal("potion", MessagePackSerializer.Deserialize<CheckItem[]>(itemBytes, MessagePackSerializerOptions.DefaultAot)[0].Code, "CheckItem[] through DefaultAot");
        });

        Check("builder: change a loaded database", () =>
        {
            var changed = database.ToDatabaseBuilder()
                .AddOrReplace(new[] { new CheckMonster { MonsterId = 10, Level = 9, Element = CheckElement.Wind, Name = "Slime King", Note = "x" }, new CheckMonster { MonsterId = 99, Level = 1, Element = CheckElement.Wind, Name = "Bat", Note = "x" } })
                .RemoveCheckMonster(20, 30)
                .ToMemoryDatabase();

            Equal(monsters.Length - 1, changed.CheckMonsterTable.Count, "one replaced, one added, two removed");
            Equal("Slime King", changed.CheckMonsterTable.FindByMonsterId(10).Name, "replaced");
            Equal(false, changed.CheckMonsterTable.TryFindByMonsterId(20, out _), "removed");
            Equal(2, changed.CheckMonsterTable.FindByElement(CheckElement.Wind).Count, "the indexes of the changed table");
            Equal(items.Length, changed.CheckItemTable.Count, "the other table");
            Equal("Slime", database.CheckMonsterTable.FindByMonsterId(10).Name, "the original stays");

            var reloaded = new MemoryDatabase(changed.ToDatabaseBuilder().ReplaceAll(items.Take(1)).Build());
            Equal(1, reloaded.CheckItemTable.Count, "ReplaceAll, written and read again");
            Equal("Bat", reloaded.CheckMonsterTable.FindByMonsterId(99).Name, "written and read again");
        });

        Check("validate and metadata", () =>
        {
            Equal(false, database.Validate().IsValidationFailed, "a database that is right");

            var twice = new DatabaseBuilder().Append(new[] { new CheckItem { Code = "a", Category = 1 }, new CheckItem { Code = "a", Category = 2 } }).ToMemoryDatabase();
            Equal(true, twice.Validate().IsValidationFailed, "a unique key that two rows have");

            var meta = MemoryDatabase.GetMetaDatabase();
            var monster = meta.GetTableInfo("check_monster");
            Equal(typeof(CheckMonster), monster.DataType, "the row type");
            Equal(5, monster.Properties.Count, "properties");
            Equal(true, monster.Indexes.Count >= 4, "indexes");
        });

        Check("append rows by their type, known only at run time", () =>
        {
            var builder = new DatabaseBuilder();
            builder.AppendDynamic(typeof(CheckItem), items.Cast<object>().ToList());
            Equal(items.Length, builder.ToMemoryDatabase().CheckItemTable.Count, "AppendDynamic");
            Throws<InvalidOperationException>(() => new DatabaseBuilder().AppendDynamic(typeof(string), new List<object>()), "a type that is no table");
        });

        Check("table info, and a binary that is no database", () =>
        {
            var tables = MemoryDatabase.GetTableInfo(binary);
            Equal(2, tables.Length, "tables");
            var json = tables.Single(x => x.TableName == "check_monster").DumpAsJson();
            Equal(true, json.Contains("Phoenix"), "a table as JSON");

            Throws<Exception>(() => new MemoryDatabase(new byte[] { 1, 2, 3 }), "three bytes");
            var cut = new byte[binary.Length / 2];
            Array.Copy(binary, cut, cut.Length);
            Throws<Exception>(() => new MemoryDatabase(cut), "a database cut in half");
        });

        return failed;
    }

    // every string is an object of its own, so that two rows share one only if interning made them
    static CheckMonster[] CreateMonsters()
    {
        string Fresh(string value) => new string(value.ToCharArray());

        return new[]
        {
            new CheckMonster { MonsterId = 77, Level = 50, Element = CheckElement.Fire, Name = Fresh("Dragon"), Note = Fresh("a note that every monster has") },
            new CheckMonster { MonsterId = 10, Level = 5, Element = CheckElement.Water, Name = Fresh("Slime"), Note = Fresh("a note that every monster has") },
            new CheckMonster { MonsterId = 30, Level = 10, Element = CheckElement.Wind, Name = Fresh("Golem"), Note = Fresh("a note that every monster has") },
            new CheckMonster { MonsterId = 20, Level = 5, Element = CheckElement.Wind, Name = Fresh("Fairy"), Note = Fresh("a note that every monster has") },
            new CheckMonster { MonsterId = 40, Level = 30, Element = CheckElement.Fire, Name = Fresh("Phoenix"), Note = Fresh("a note that every monster has") },
        };
    }

    static CheckItem[] CreateItems()
    {
        return new[]
        {
            new CheckItem { Code = "potion", Category = 1, Label = "Potion", Price = 300 },
            new CheckItem { Code = "ether", Category = 1, Label = "Ether", Price = 1500 },
            new CheckItem { Code = "sword", Category = 2, Label = "Sword", Price = 9_000_000_000 },
        };
    }

    static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new Exception(what + ": expected " + expected + ", was " + actual);
        }
    }

    static void Throws<TException>(Action action, string what)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new Exception(what + ": no " + typeof(TException).Name + " was thrown");
    }
}
