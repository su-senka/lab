# class[] vs struct[]: pointer hop or scatter?

Follow-up to [Cache Lines: The Invisible Boundary Your .NET Code Keeps Crossing](https://dotnetdigest.com/cache-lines-the-invisible-boundary-your-net-code-keeps-crossing).

The article scans a `CustomerRecord[]` for `IsActive` and the class version comes out slower than the struct one. I asked how much of that is the header + indirection cost and how much is objects being scattered around the heap. The answer was that they're related, and that scatter is usually the bigger problem.

But in the article's benchmark the objects are allocated in a loop, one after another. They end up back to back in memory in array order, and the GC keeps that order when it compacts. So there's no scatter in that benchmark at all. Whatever gap it shows has to come from something else.

This repo tries to split the gap into parts.

## What's measured

Same scan as the article (count `IsActive`), same fields, six variants:

| Benchmark       | Bytes per element | What's different |
|-----------------|-------------------|------------------|
| `Struct`        | 32, inline        | baseline |
| `StructPadded`  | 56, inline        | more bytes to stream through |
| `ClassInOrder`  | 8 ref + 48 object | the pointer hop (same 56 B as above), objects back to back |
| `ClassChurned`  | 8 ref + 48 object | garbage allocated between the objects while loading, then one normal GC |
| `ClassSpread`   | 8 ref + 48 object | in order, but a live ~170 B object between each customer (think Name string or Orders list) |
| `ClassShuffled` | 8 ref + 48 object | objects in random memory order = real scatter |

So:

- `StructPadded / Struct` is the cost of the extra bytes (header, padding, the reference).
- `ClassInOrder / StructPadded` is the cost of the pointer hop alone.
- `ClassShuffled / ClassInOrder` is the cost of scatter.
- `ClassChurned` checks whether ordinary allocation churn causes any scatter in the first place.
- `ClassSpread` is the in-between case: order is fine but the objects aren't packed.

A few things to keep it honest:

- `a[i]` always holds customer `i` with the same values in every variant. Shuffling only changes *where* the objects live, not the data order, so the branch predictor sees the same `IsActive` pattern everywhere. If you shuffle the array itself, you're also measuring branch mispredictions.
- `ClassInOrder`, `ClassSpread` and `ClassShuffled` get a full compacting GC after setup, `ClassChurned` gets a gen1 one. The first version of `ClassChurned` had no GC at the end, and that made it measure different things on different machines (see below).
- The job runs with `GcForce = false`, so BDN doesn't GC between iterations and the layout stays as set up.
- Sizes are checked, not assumed (see `--layout` below). The struct is 32 B, not 28, because `decimal` contains a `ulong`.
- Counts go from 10K (fits in L2) to 10M (560 MB of class data, definitely RAM).

## Running

Needs the .NET 10 SDK (or change `TargetFramework` to `net8.0`). Run from this folder.

```
dotnet run -c Release -- --filter '*'
```

Results go to `BenchmarkDotNet.Artifacts/results/`. The `-measurements.csv` file has every iteration if you want to do stats on it.

Hardware counters (cache misses, LLC misses, instructions, cycles) work on Windows only, from an admin shell:

```
dotnet run -c Release -- --filter '*' --counters
```

On Linux you can get similar numbers with `perf stat` around a single benchmark.

There's also a GitHub Actions workflow ([`cache-line`](../.github/workflows/cache-line.yml), runs on code changes or by hand) that runs everything on Linux x64, Windows x64 and Linux arm64. The results end up in the run summary and as artifacts. Hosted runners are shared VMs and the CPU changes between runs, so compare ratios within a run, not raw times across runs.

### Where do the objects actually end up?

```
dotnet run -c Release -- --layout 10000
dotnet run -c Release -- --layout 1000000
```

It walks each class array in index order and looks at the address step from `a[i]` to `a[i+1]`. It uses the same setup code as the benchmarks. Output on an M4 MacBook, .NET 10, n = 1M:

```
CustomerStruct 32 B, CustomerStructPadded 56 B

                         GCs while building    median |step|  next ≤64 B ahead  backwards  |step| > 64 KB
in order                 2/2/2                          48 B            99.5 %      0.0 %           0.0 %
churned, before any GC   190/63/4                       48 B            99.6 %      0.0 %           0.0 %
churned                  211/70/2                       48 B            99.9 %      0.0 %           0.0 %
spread                   3/2/1                         216 B             0.0 %      0.0 %           0.0 %
shuffled                 1/1/1                  14,098,752 B             0.0 %     50.0 %          99.7 %
```

250+ GCs worth of churn and the objects are still back to back in array order. The gen0/gen1 GCs compact the survivors and keep their order, so the garbage just disappears. To get real scatter something has to break the order: sorting, inserts in the middle, building the list from a dictionary or a cache.

There's a catch though, and the first Actions run found it. The gen0 budget (how much you can allocate before a gen0 GC) depends on the machine, it grows with the cache size. On the M4, 10K customers with their garbage trigger a couple of GCs. On the Windows and arm64 runners they triggered none, so the customers were still sitting ~1.7 KB apart with dead garbage in between, and the scan was 3-4x slower than in order. You can reproduce it on any machine:

```
DOTNET_GCgen0size=0x10000000 dotnet run -c Release -- --layout 10000
```

```
churned, before any GC   0/0/0                       1,760 B             0.0 %      0.0 %           0.0 %
```

So the author has a point there: freshly allocated objects mixed with garbage are spread out, until the next GC. After that they're packed again.

## Results

My laptop plus two runs on the GitHub Actions runners (the second one is from the [`lab` workflow run](https://github.com/su-senka/lab/actions/runs/50488733336)). Raw output for each is in [`results/`](results). The runners are shared VMs, so only the ratios mean something, not the absolute times. StdDev is under 7% of the mean on every row except EPYC 9V74 at 1M (9.5%) and EPYC 7763 Linux at 100K in run 2 (11%, see below).

| Machine | Where |
|---|---|
| Apple M4, macOS, .NET 10.0.15 Arm64 | MacBook Air, local |
| AMD EPYC 7763, Linux x64, .NET 10.0.16 | `ubuntu-latest` runner, both runs |
| AMD EPYC 9V74, Windows x64, .NET 10.0.16 | `windows-latest` runner, run 1 |
| AMD EPYC 7763, Windows x64, .NET 10.0.16 | `windows-latest` runner, run 2 |
| Neoverse-N2, Linux Arm64, .NET 10.0.16 | `ubuntu-24.04-arm` runner, both runs |
| Intel Xeon 8573C, Windows x64, .NET 10.0.16 | `windows-latest`, very first run (before `ClassChurned` got its GC and `ClassSpread` existed, so only the other four count) |

### Ratios at 1M / 10M customers

That's 56 MB / 560 MB of class data, so out of cache on all of them.

| | bytes<br>Padded / Struct | pointer hop<br>InOrder / Padded | churn<br>Churned / InOrder | spread<br>Spread / InOrder | scatter<br>Shuffled / InOrder | class / struct<br>article's setup |
|---|---|---|---|---|---|---|
| Apple M4                 | 1.86 / 1.71 | 0.98 / 0.96 | 1.00 / 1.00 | 4.17 / 4.14 | 3.28 / 4.49 | 1.83 / 1.64 |
| EPYC 7763 Linux          | 1.87 / 1.59 | 0.93 / 0.90 | 0.99 / 1.00 | 2.38 / 2.53 | 2.45 / 3.12 | 1.74 / 1.43 |
| EPYC 7763 Linux, run 2   | 2.06 / 1.70 | 0.90 / 0.88 | 1.01 / 1.01 | 2.26 / 2.55 | 2.51 / 3.20 | 1.85 / 1.50 |
| EPYC 7763 Windows        | 1.63 / 1.64 | 0.99 / 0.92 | 0.98 / 1.01 | 2.47 / 2.59 | 2.51 / 3.08 | 1.61 / 1.51 |
| EPYC 9V74 Windows        | 1.89 / 1.80 | 1.31 / 1.09 | 0.99 / 0.99 | 4.01 / 4.15 | 3.46 / 4.63 | 2.48 / 1.95 |
| Neoverse-N2              | 2.35 / 1.78 | 0.94 / 0.95 | 0.94 / 1.03 | 5.12 / 3.14 | 4.12 / 3.33 | 2.21 / 1.69 |
| Neoverse-N2, run 2       | 1.95 / 1.84 | 0.97 / 0.95 | 0.93 / 0.99 | 3.34 / 3.34 | 2.57 / 3.55 | 1.90 / 1.74 |
| Xeon 8573C               | 2.01 / 1.45 | 1.05 / 1.00 | - | - | 2.88 / 3.24 | 2.11 / 1.46 |

The full tables with all four sizes are in each `report.md`. At 10K and 100K everything is closer together, since the data mostly fits in cache.

### What I read from it

- In the article's setup the gap is the tax, and the tax is mostly bytes. class[] is 1.4-2.5x slower than struct[], and a struct padded to the same 56 B is just as slow. 56 / 32 = 1.75, which is about what you get.
- The pointer hop by itself is cheap, within ~10% on almost everything. The exception is the EPYC 9V74 at 1M, ~1.3x. I only got that chip once so I can't say if it's the chip or that VM. I expected the M4 to hide the hop (it has a prefetcher that follows pointers), but the x64 machines agree with it.
- Churn doesn't matter once a GC has run. The GC compacts survivors in order and the garbage disappears. Before that first GC it does matter: the arm64 runner did zero GCs while building 10K churned customers and they were 1,760 B apart (see its `layout.txt`).
- Spread out costs about as much as shuffled. Customers in perfect array order but with one live object between each of them (216 B apart instead of 48) are 2.3-5.1x slower than packed. Random order is 2.5-4.6x. So it's not only about order: once each object needs its own cache line, you pay for it.

The first Linux run had one odd row, churn at 1.30 for 100K on the EPYC 7763. Run 2 added the 100K layout and it's packed like the others (99.9% of steps are 48 B). The per-iteration times explain it: at 100K the 7763 Linux VM flips between two speeds, ~73 µs and ~94 µs, and `ClassChurned` switches between them several times within one benchmark (`measurements.csv` in `epyc-7763-linux-run2`). In run 2 `StructPadded` landed on the slow one the whole time, which is why its hop ratio at 100K is 0.78. So that's the VM, not churn. 5.6 MB is past L2 and lives in an L3 that's shared with other tenants, I'd guess that's where it comes from but I didn't check.

So, back to the question. In the article's benchmark there is no scatter, the whole gap is the cost of the class layout, and most of that is size, not the hop. But in a real app, where customers are allocated next to their strings and lists, or the list gets sorted, spread/scatter is a much bigger cost than the tax. On that part the author is right, it just isn't what that benchmark shows.

## Files

- `Customers.cs` - the types and the code that builds each layout
- `ScanBenchmarks.cs` - the benchmarks
- `BenchConfig.cs` - BDN job config
- `LayoutReport.cs` - the `--layout` mode
- `results/` - raw output from the runs above
