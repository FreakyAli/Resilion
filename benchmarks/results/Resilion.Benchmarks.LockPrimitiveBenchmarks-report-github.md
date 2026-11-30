```

BenchmarkDotNet v0.14.0, macOS 27.2 (26B123) [Darwin 27.2.0]
Apple M4 Pro, 1 CPU, 14 logical and 14 physical cores
.NET SDK 10.0.100
  [Host]    : .NET 9.0.0 (9.0.24.52809), Arm64 RyuJIT AdvSIMD
  MediumRun : .NET 9.0.0 (9.0.24.52809), Arm64 RyuJIT AdvSIMD

Job=MediumRun  IterationCount=15  LaunchCount=2  
WarmupCount=10  

```
| Method        | Threads | Mean     | Error    | StdDev   | Ratio | RatioSD | Allocated | Alloc Ratio |
|-------------- |-------- |---------:|---------:|---------:|------:|--------:|----------:|------------:|
| **Monitor**       | **1**       | **16.35 ns** | **0.157 ns** | **0.234 ns** |  **1.00** |    **0.02** |         **-** |          **NA** |
| ThreadingLock | 1       | 14.39 ns | 0.077 ns | 0.103 ns |  0.88 |    0.01 |         - |          NA |
|               |         |          |          |          |       |         |           |             |
| **Monitor**       | **4**       | **23.48 ns** | **0.374 ns** | **0.537 ns** |  **1.00** |    **0.03** |         **-** |          **NA** |
| ThreadingLock | 4       | 24.21 ns | 0.285 ns | 0.426 ns |  1.03 |    0.03 |         - |          NA |
|               |         |          |          |          |       |         |           |             |
| **Monitor**       | **16**      | **29.28 ns** | **0.158 ns** | **0.236 ns** |  **1.00** |    **0.01** |         **-** |          **NA** |
| ThreadingLock | 16      | 29.77 ns | 0.572 ns | 0.838 ns |  1.02 |    0.03 |         - |          NA |
|               |         |          |          |          |       |         |           |             |
| **Monitor**       | **64**      | **45.23 ns** | **1.777 ns** | **2.548 ns** |  **1.00** |    **0.08** |         **-** |          **NA** |
| ThreadingLock | 64      | 44.27 ns | 0.428 ns | 0.600 ns |  0.98 |    0.06 |         - |          NA |
