using BenchmarkDotNet.Running;

// BenchmarkDotNet 0.15.8 does not recognize net11.0, so its CsProj toolchain throws. Always run in-process.
string[] effectiveArgs = [.. args, "--inProcess"];

BenchmarkSwitcher.FromAssembly(typeof(PatientBooking.Benchmarks.HotPathBenchmarks).Assembly).Run(effectiveArgs);
