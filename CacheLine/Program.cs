using BenchmarkDotNet.Running;
using CacheLine;

// dotnet run -c Release -- --layout [count]           where the objects end up in memory
// dotnet run -c Release -- [--counters] [BDN args]     the benchmarks

if (args.Length > 0 && args[0] == "--layout")
{
    LayoutReport.Run(args[1..]);
    return;
}

bool counters = args.Contains("--counters");
BenchmarkRunner.Run<ScanBenchmarks>(new BenchConfig(counters), args.Where(a => a != "--counters").ToArray());
