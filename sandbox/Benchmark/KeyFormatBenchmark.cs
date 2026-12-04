using System.Linq;
using BenchmarkDotNet.Attributes;
using MessagePack;

namespace Benchmark
{
    /// <summary>
    /// Reading the rows of a table that has member names as keys and one that has integer keys: the deserialization
    /// that loading a database is made of, for the rows of <see cref="KeyFormatReport"/>. With names every row is a
    /// map whose keys are read and matched; with integer keys it is an array.
    /// </summary>
    [Config(typeof(BenchmarkConfig))]
    public class KeyFormatBenchmark
    {
        byte[] statsNamed;
        byte[] statsIndexed;
        byte[] linesNamed;
        byte[] linesIndexed;

        [GlobalSetup]
        public void Setup()
        {
            var stats = KeyFormatReport.CreateStats();
            statsNamed = MessagePackSerializer.Serialize(stats);
            statsIndexed = MessagePackSerializer.Serialize(stats.Select(x => x.ToIndexed()).ToArray());

            var lines = KeyFormatReport.CreateLines();
            linesNamed = MessagePackSerializer.Serialize(lines);
            linesIndexed = MessagePackSerializer.Serialize(lines.Select(x => x.ToIndexed()).ToArray());
        }

        [Benchmark(Description = "numbers, member names", Baseline = true)]
        public StatsNamed[] StatsNamed() => MessagePackSerializer.Deserialize<StatsNamed[]>(statsNamed);

        [Benchmark(Description = "numbers, integer keys")]
        public StatsIndexed[] StatsIndexed() => MessagePackSerializer.Deserialize<StatsIndexed[]>(statsIndexed);

        [Benchmark(Description = "text, member names")]
        public LineNamed[] LinesNamed() => MessagePackSerializer.Deserialize<LineNamed[]>(linesNamed);

        [Benchmark(Description = "text, integer keys")]
        public LineIndexed[] LinesIndexed() => MessagePackSerializer.Deserialize<LineIndexed[]>(linesIndexed);
    }
}
