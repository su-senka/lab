using System.Runtime.InteropServices;

namespace CacheLine;

// Same shape as CustomerRecord in the article.
// On 64-bit: 8 B header + 8 B method table + 25 B of fields, rounded up to 48 B,
// plus the 8 B reference in the array. So 56 B per element in total.
public sealed class CustomerClass
{
    public int Id { get; init; }
    public int Age { get; init; }
    public decimal Balance { get; init; }
    public bool IsActive { get; init; }
}

// 32 B, not 28: decimal holds a ulong, so the struct gets 8 B alignment.
public readonly struct CustomerStruct
{
    public readonly int Id;
    public readonly int Age;
    public readonly decimal Balance;
    public readonly bool IsActive;

    public CustomerStruct(int id, int age, decimal balance, bool isActive)
    {
        Id = id;
        Age = age;
        Balance = balance;
        IsActive = isActive;
    }
}

// Same fields padded to 56 B, i.e. exactly what one class[] element costs (ref + object).
// Streams the same number of bytes as class[] but without the pointer hop.
[StructLayout(LayoutKind.Sequential, Size = 56)]
public readonly struct CustomerStructPadded
{
    public readonly int Id;
    public readonly int Age;
    public readonly decimal Balance;
    public readonly bool IsActive;

    public CustomerStructPadded(int id, int age, decimal balance, bool isActive)
    {
        Id = id;
        Age = age;
        Balance = balance;
        IsActive = isActive;
    }
}

// Builds the arrays for each variant. Element i always holds customer i with the same
// values, whatever the variant, so the IsActive pattern the scan sees (and the branch
// predictor with it) is identical everywhere. Only the memory layout changes.
public static class Customers
{
    const int Seed = 42;

    public static CustomerStruct[] Structs(int n)
    {
        var a = new CustomerStruct[n];
        for (int i = 0; i < n; i++)
            a[i] = new CustomerStruct(i, Age(i), Balance(i), Active(i));
        return a;
    }

    public static CustomerStructPadded[] PaddedStructs(int n)
    {
        var a = new CustomerStructPadded[n];
        for (int i = 0; i < n; i++)
            a[i] = new CustomerStructPadded(i, Age(i), Balance(i), Active(i));
        return a;
    }

    // Allocated in a loop, like the article does it, then fully compacted.
    // Best case for class[]: objects sit back to back in array order.
    public static CustomerClass[] InOrder(int n)
    {
        var a = new CustomerClass[n];
        for (int i = 0; i < n; i++)
            a[i] = Make(i);
        Compact();
        return a;
    }

    // Short-lived garbage allocated between customers, like an app doing other work while
    // it loads data. Ends with one ordinary (gen1) GC, so it's "what churn looks like after
    // the next GC" on every machine.
    //
    // Without that GC the result depends on the machine: the gen0 budget scales with cache
    // size, so on a big server 10K customers + their garbage may never trigger a GC and the
    // objects stay ~1.7 KB apart. collect: false shows that state in the layout report.
    public static CustomerClass[] Churned(int n, bool collect = true)
    {
        const int garbagePerCustomer = 10;
        var rng = new Random(Seed);
        var a = new CustomerClass[n];
        for (int i = 0; i < n; i++)
        {
            a[i] = Make(i);
            for (int j = 0; j < garbagePerCustomer; j++)
            {
                // random size so the JIT can't stack-allocate it (.NET 10 does that for
                // small fixed-size arrays that don't escape)
                var junk = new byte[32 + rng.Next(224)];
                junk[0] = (byte)i;
            }
        }
        if (collect)
            GC.Collect(1, GCCollectionMode.Forced, blocking: true, compacting: true);
        return a;
    }

    // Each customer gets a live neighbour allocated right after it, think of its Name string
    // or Orders list. Array order still matches memory order, but the objects are ~220 B
    // apart instead of 48, and compaction can't fix that because the neighbours are alive.
    public static CustomerClass[] Spread(int n)
    {
        var rng = new Random(Seed);
        var a = new CustomerClass[n];
        var neighbours = new byte[n][];
        for (int i = 0; i < n; i++)
        {
            a[i] = Make(i);
            neighbours[i] = new byte[32 + rng.Next(224)];
        }
        _neighbours = neighbours;
        Compact();
        return a;
    }

    // keeps the Spread neighbours alive while the benchmark runs
    static byte[][]? _neighbours;

    // Objects allocated in random order, so memory order has nothing to do with array order.
    // Compaction keeps address order, so this survives any number of GCs - which is how
    // real collections get scattered (sorting, inserts in the middle, building a list from
    // a dictionary or a cache).
    public static CustomerClass[] Shuffled(int n)
    {
        var order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;
        new Random(Seed).Shuffle(order);

        var a = new CustomerClass[n];
        foreach (int i in order)
            a[i] = Make(i);
        Compact();
        return a;
    }

    public static void Compact()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
    }

    static CustomerClass Make(int i) => new() { Id = i, Age = Age(i), Balance = Balance(i), IsActive = Active(i) };

    static int Age(int i) => 30 + i % 40;
    static decimal Balance(int i) => i * 1.5m;
    static bool Active(int i) => (i & 1) == 0;
}
