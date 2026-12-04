using System;
using System.Linq;
using System.Text;
using MessagePack;

namespace Benchmark
{
    /// <summary>
    /// What a table takes with member names as keys (<c>[MessagePackObject(true)]</c>) and with integer keys
    /// (<c>[MessagePackObject]</c> and <c>[Key(n)]</c>), each as it is and compressed with LZ4, as a Markdown table.
    /// A MasterMemory database stores a table as the MessagePack bytes of the array of its rows, with LZ4 as one block
    /// around them: that is what is serialized here, so the sizes are those of the table in a database.
    ///
    /// Three kinds of rows, 10,000 of each: one of numbers only, as the parameters of a unit or an item are; one that
    /// is mostly text, as lines of dialogue are; and the rows of the other benchmarks. All of it is made up, from a
    /// fixed seed. The numbers are spread evenly over their ranges, which master data seldom is: real tables repeat
    /// values more and compress better. The text is English-like words from a vocabulary of 3,000; other languages
    /// were not measured.
    /// </summary>
    public static class KeyFormatReport
    {
        const int Rows = 10_000;

        public static void Run()
        {
            var plain = MessagePackSerializerOptions.Default;
            var lz4 = MessagePackSerializerOptions.Default with { MessageProcessor = new Lz4BlockProcessor(int.MaxValue) };

            Console.WriteLine($"| Rows ({Rows:N0}) | Member names | + LZ4 | Integer keys | + LZ4 |");
            Console.WriteLine("|---|---:|---:|---:|---:|");

            var stats = CreateStats();
            Line("numbers: 18 columns", stats, stats.Select(x => x.ToIndexed()).ToArray());

            var lines = CreateLines();
            Line("text: id, key, speaker, body", lines, lines.Select(x => x.ToIndexed()).ToArray());

            var docs = TestData.Create(Rows);
            Line("the benchmark: id, GUID, lorem ipsum", docs, docs.Select(x => new TestDocIndexed { Id = x.Id, Name = x.Name, Lorem = x.Lorem }).ToArray());

            void Line<TNamed, TIndexed>(string name, TNamed[] named, TIndexed[] indexed)
            {
                Console.WriteLine($"| {name} | {Kb(Size(named, plain))} | {Kb(Size(named, lz4))} | {Kb(Size(indexed, plain))} | {Kb(Size(indexed, lz4))} |");
            }
        }

        static long Size<T>(T[] rows, MessagePackSerializerOptions options)
        {
            return MessagePackSerializer.Serialize(rows, options).LongLength;
        }

        static string Kb(long bytes)
        {
            return (bytes / 1024.0).ToString("N0") + " KB";
        }

        internal static StatsNamed[] CreateStats()
        {
            var random = new Random(24680);
            var rows = new StatsNamed[Rows];
            for (var i = 0; i < rows.Length; i++)
            {
                var level = random.Next(1, 100);
                var rarity = random.Next(1, 6);
                rows[i] = new StatsNamed
                {
                    Id = i + 1,
                    Level = level,
                    Rarity = rarity,
                    Element = random.Next(0, 6),
                    MaxHp = random.Next(100, 50_000),
                    Attack = random.Next(10, 10_000),
                    Defense = random.Next(10, 10_000),
                    Speed = random.Next(50, 200),
                    CriticalRate = random.Next(5, 50) / 100f,
                    CriticalDamage = random.Next(150, 300) / 100f,
                    SkillId1 = random.Next(1000, 2000),
                    SkillId2 = random.Next(10) < 4 ? 0 : random.Next(1000, 2000),
                    SkillId3 = random.Next(10) < 7 ? 0 : random.Next(1000, 2000),
                    EvolveFromId = random.Next(10) < 6 ? 0 : i,
                    SellPrice = rarity * level * 100,
                    Exp = (long)level * level * level * 1000,
                    IsLimited = random.Next(10) == 0,
                    SortOrder = i,
                };
            }
            return rows;
        }

        internal static LineNamed[] CreateLines()
        {
            var random = new Random(13579);
            var vocabulary = new string[3000];
            for (var i = 0; i < vocabulary.Length; i++)
            {
                var word = new char[random.Next(2, 10)];
                for (var j = 0; j < word.Length; j++) word[j] = (char)('a' + random.Next(26));
                vocabulary[i] = new string(word);
            }
            var speakers = Enumerable.Range(0, 40).Select(i => "speaker_" + i.ToString("D2")).ToArray();

            var rows = new LineNamed[Rows];
            var builder = new StringBuilder();
            for (var i = 0; i < rows.Length; i++)
            {
                builder.Clear();
                var words = random.Next(15, 41);
                for (var w = 0; w < words; w++)
                {
                    if (w > 0) builder.Append(' ');
                    // most words from the head of the vocabulary, as in a language
                    var index = (int)(vocabulary.Length * Math.Pow(random.NextDouble(), 3));
                    builder.Append(vocabulary[index]);
                }

                rows[i] = new LineNamed
                {
                    Id = i + 1,
                    Key = "quest_" + (i / 20).ToString("D4") + "_line_" + (i % 20).ToString("D2"),
                    Speaker = speakers[random.Next(speakers.Length)],
                    Body = builder.ToString(),
                };
            }
            return rows;
        }
    }

    [MessagePackObject(true)]
    public class StatsNamed
    {
        public int Id { get; set; }
        public int Level { get; set; }
        public int Rarity { get; set; }
        public int Element { get; set; }
        public int MaxHp { get; set; }
        public int Attack { get; set; }
        public int Defense { get; set; }
        public int Speed { get; set; }
        public float CriticalRate { get; set; }
        public float CriticalDamage { get; set; }
        public int SkillId1 { get; set; }
        public int SkillId2 { get; set; }
        public int SkillId3 { get; set; }
        public int EvolveFromId { get; set; }
        public int SellPrice { get; set; }
        public long Exp { get; set; }
        public bool IsLimited { get; set; }
        public int SortOrder { get; set; }

        public StatsIndexed ToIndexed()
        {
            return new StatsIndexed
            {
                Id = Id, Level = Level, Rarity = Rarity, Element = Element, MaxHp = MaxHp, Attack = Attack, Defense = Defense,
                Speed = Speed, CriticalRate = CriticalRate, CriticalDamage = CriticalDamage, SkillId1 = SkillId1, SkillId2 = SkillId2,
                SkillId3 = SkillId3, EvolveFromId = EvolveFromId, SellPrice = SellPrice, Exp = Exp, IsLimited = IsLimited, SortOrder = SortOrder,
            };
        }
    }

    [MessagePackObject]
    public class StatsIndexed
    {
        [Key(0)] public int Id { get; set; }
        [Key(1)] public int Level { get; set; }
        [Key(2)] public int Rarity { get; set; }
        [Key(3)] public int Element { get; set; }
        [Key(4)] public int MaxHp { get; set; }
        [Key(5)] public int Attack { get; set; }
        [Key(6)] public int Defense { get; set; }
        [Key(7)] public int Speed { get; set; }
        [Key(8)] public float CriticalRate { get; set; }
        [Key(9)] public float CriticalDamage { get; set; }
        [Key(10)] public int SkillId1 { get; set; }
        [Key(11)] public int SkillId2 { get; set; }
        [Key(12)] public int SkillId3 { get; set; }
        [Key(13)] public int EvolveFromId { get; set; }
        [Key(14)] public int SellPrice { get; set; }
        [Key(15)] public long Exp { get; set; }
        [Key(16)] public bool IsLimited { get; set; }
        [Key(17)] public int SortOrder { get; set; }
    }

    [MessagePackObject(true)]
    public class LineNamed
    {
        public int Id { get; set; }
        public string Key { get; set; }
        public string Speaker { get; set; }
        public string Body { get; set; }

        public LineIndexed ToIndexed()
        {
            return new LineIndexed { Id = Id, Key = Key, Speaker = Speaker, Body = Body };
        }
    }

    [MessagePackObject]
    public class LineIndexed
    {
        [Key(0)] public int Id { get; set; }
        [Key(1)] public string Key { get; set; }
        [Key(2)] public string Speaker { get; set; }
        [Key(3)] public string Body { get; set; }
    }

    [MessagePackObject]
    public class TestDocIndexed
    {
        [Key(0)] public int Id { get; set; }
        [Key(1)] public string Name { get; set; }
        [Key(2)] public string Lorem { get; set; }
    }
}
