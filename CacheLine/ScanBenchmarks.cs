using BenchmarkDotNet.Attributes;

namespace CacheLine;

// Counts IsActive customers, same as the article. The gaps between rows split the
// class vs struct difference:
//
//   Struct         32 B/element, inline
//   StructPadded   56 B/element, inline         Struct -> StructPadded       = more bytes
//   ClassInOrder   56 B/element, via reference  StructPadded -> ClassInOrder = pointer hop
//   ClassChurned   garbage allocated in between, then one normal GC
//   ClassSpread    in order, but a live object between each customer
//   ClassShuffled  objects in random memory order  ClassInOrder -> ClassShuffled = scatter
public class ScanBenchmarks
{
    [Params(10_000, 100_000, 1_000_000, 10_000_000)]
    public int Count;

    CustomerStruct[] _structs = null!;
    CustomerStructPadded[] _padded = null!;
    CustomerClass[] _classes = null!;

    [GlobalSetup(Target = nameof(Struct))]
    public void SetupStruct() => _structs = Customers.Structs(Count);

    [GlobalSetup(Target = nameof(StructPadded))]
    public void SetupPadded() => _padded = Customers.PaddedStructs(Count);

    [GlobalSetup(Target = nameof(ClassInOrder))]
    public void SetupInOrder() => _classes = Customers.InOrder(Count);

    [GlobalSetup(Target = nameof(ClassChurned))]
    public void SetupChurned() => _classes = Customers.Churned(Count);

    [GlobalSetup(Target = nameof(ClassSpread))]
    public void SetupSpread() => _classes = Customers.Spread(Count);

    [GlobalSetup(Target = nameof(ClassShuffled))]
    public void SetupShuffled() => _classes = Customers.Shuffled(Count);

    [Benchmark(Baseline = true)]
    public int Struct()
    {
        var a = _structs;
        int n = 0;
        for (int i = 0; i < a.Length; i++)
            if (a[i].IsActive) n++;
        return n;
    }

    [Benchmark]
    public int StructPadded()
    {
        var a = _padded;
        int n = 0;
        for (int i = 0; i < a.Length; i++)
            if (a[i].IsActive) n++;
        return n;
    }

    // the class variants all run the exact same loop, only the setup differs
    [Benchmark] public int ClassInOrder() => CountActive(_classes);
    [Benchmark] public int ClassChurned() => CountActive(_classes);
    [Benchmark] public int ClassSpread() => CountActive(_classes);
    [Benchmark] public int ClassShuffled() => CountActive(_classes);

    static int CountActive(CustomerClass[] a)
    {
        int n = 0;
        for (int i = 0; i < a.Length; i++)
            if (a[i].IsActive) n++;
        return n;
    }
}
