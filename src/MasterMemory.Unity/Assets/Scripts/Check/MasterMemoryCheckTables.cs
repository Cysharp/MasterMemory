using MasterMemory;
using MessagePack;

// The tables of MasterMemoryChecks. Written in what Unity compiles (C# 9): no required members, no file-scoped
// namespaces. One table with member names as keys, as the README has them, and one with integer keys.

public enum CheckElement
{
    Fire, Water, Wind
}

[MemoryTable("check_monster"), MessagePackObject(true)]
public record CheckMonster
{
    [PrimaryKey]
    public int MonsterId { get; init; }

    [SecondaryKey(0), NonUnique]
    [SecondaryKey(1, keyOrder: 1), NonUnique]
    public int Level { get; init; }

    [SecondaryKey(2), NonUnique]
    [SecondaryKey(1, keyOrder: 0), NonUnique]
    public CheckElement Element { get; init; }

    public string Name { get; init; }

    public string Note { get; init; }
}

[MemoryTable("check_item"), MessagePackObject]
public class CheckItem
{
    [PrimaryKey, Key(0)]
    public string Code { get; set; }

    [SecondaryKey(0), NonUnique, Key(1)]
    public int Category { get; set; }

    [Key(2)]
    public string Label { get; set; }

    [Key(3)]
    public long Price { get; set; }
}
