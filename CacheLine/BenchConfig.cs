using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Exporters.Csv;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Validators;

namespace CacheLine;

public class BenchConfig : ManualConfig
{
    public BenchConfig(bool hardwareCounters)
    {
        Add(DefaultConfig.Instance);

        // Workstation, non-concurrent GC, and no forced GC between iterations: the heap has
        // to stay exactly the way GlobalSetup left it, since the layout is what we measure.
        AddJob(Job.Default
            .WithGcServer(false)
            .WithGcConcurrent(false)
            .WithGcForce(false));

        AddDiagnoser(MemoryDiagnoser.Default);         // scans must show 0 B allocated
        AddExporter(CsvMeasurementsExporter.Default);  // raw per-iteration numbers
        AddValidator(JitOptimizationsValidator.FailOnError);

        if (!hardwareCounters)
            return;

        if (OperatingSystem.IsWindows())
            AddHardwareCounters(
                HardwareCounter.CacheMisses,
                HardwareCounter.LlcMisses,
                HardwareCounter.InstructionRetired,
                HardwareCounter.TotalCycles);
        else
            Console.WriteLine("--counters only works on Windows (ETW, admin shell). Ignoring it.");
    }
}
