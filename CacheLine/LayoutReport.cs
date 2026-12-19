using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CacheLine;

// Shows where the class objects actually ended up in memory, walking the array in index
// order. Uses the same builders as the benchmarks, so it's the layout they measure.
public static class LayoutReport
{
    public static void Run(string[] args)
    {
        int n = args.Length > 0 ? int.Parse(args[0]) : 1_000_000;

        Console.WriteLine($"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.ProcessArchitecture}, " +
                          $"server GC: {GCSettings.IsServerGC}, n = {n:N0}");
        Console.WriteLine($"CustomerStruct {Unsafe.SizeOf<CustomerStruct>()} B, " +
                          $"CustomerStructPadded {Unsafe.SizeOf<CustomerStructPadded>()} B");
        Console.WriteLine();
        Console.WriteLine("step = address of a[i+1] minus address of a[i]");
        Console.WriteLine();
        Console.WriteLine($"{"",-24} {"GCs while building",-20} {"median |step|",14} {"next ≤64 B ahead",17} {"backwards",10} {"|step| > 64 KB",15}");

        Report("in order", n, Customers.InOrder);
        Report("churned, before any GC", n, c => Customers.Churned(c, collect: false));
        Report("churned", n, c => Customers.Churned(c));
        Report("spread", n, Customers.Spread);
        Report("shuffled", n, Customers.Shuffled);

        Console.WriteLine();
        Console.WriteLine("in order should step by the object size (48 B on 64-bit) nearly every time.");
        Console.WriteLine("'before any GC' depends on the machine's gen0 budget: if 0 GCs ran, the garbage is still in between.");
    }

    static void Report(string name, int n, Func<int, CustomerClass[]> build)
    {
        Customers.Compact();
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        var a = build(n);
        string gcs = $"{GC.CollectionCount(0) - g0}/{GC.CollectionCount(1) - g1}/{GC.CollectionCount(2) - g2}";

        Print(name, gcs, Addresses(a));
    }

    static long[] Addresses(CustomerClass[] a)
    {
        var addr = new long[a.Length];
        int before = GC.CollectionCount(0);

        // Reads the reference itself, i.e. the object's address. Only valid until the next
        // GC moves things, so check that none ran while we were reading.
        for (int i = 0; i < a.Length; i++)
            addr[i] = Unsafe.As<CustomerClass, nint>(ref a[i]);

        if (GC.CollectionCount(0) != before)
            Console.WriteLine("  ! a GC ran while reading addresses, the next line is garbage - run it again");
        return addr;
    }

    static void Print(string name, string gcs, long[] addr)
    {
        int steps = addr.Length - 1;
        var abs = new long[steps];
        int adjacent = 0, backwards = 0, far = 0;

        for (int i = 0; i < steps; i++)
        {
            long d = addr[i + 1] - addr[i];
            abs[i] = Math.Abs(d);
            if (d > 0 && d <= 64) adjacent++;
            if (d < 0) backwards++;
            if (abs[i] > 64 * 1024) far++;
        }
        Array.Sort(abs);

        Console.WriteLine($"{name,-24} {gcs,-20} {abs[steps / 2],12:N0} B {Pct(adjacent, steps),17} {Pct(backwards, steps),10} {Pct(far, steps),15}");
    }

    static string Pct(int x, int total) => $"{100.0 * x / total:F1} %";
}
