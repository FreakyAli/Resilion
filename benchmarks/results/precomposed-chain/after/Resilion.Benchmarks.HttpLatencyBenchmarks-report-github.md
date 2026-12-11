```

BenchmarkDotNet v0.14.0, macOS 27.2 (26B123) [Darwin 27.2.0]
Apple M4 Pro, 1 CPU, 14 logical and 14 physical cores
.NET SDK 10.0.100
  [Host]    : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD
  MediumRun : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD

Job=MediumRun  IterationCount=15  LaunchCount=2  
WarmupCount=10  

```
| Method                | Mean        | Error     | StdDev    | Ratio | RatioSD | Gen0   | Gen1   | Allocated | Alloc Ratio |
|---------------------- |------------:|----------:|----------:|------:|--------:|-------:|-------:|----------:|------------:|
| Bare_Sequential       | 1,197.91 μs |  7.190 μs | 10.079 μs |  1.00 |    0.01 |      - |      - |   1.34 KB |        1.00 |
| Resilion_Sequential   | 1,247.57 μs | 14.455 μs | 20.265 μs |  1.04 |    0.02 |      - |      - |   3.98 KB |        2.96 |
| Polly_Sequential      | 1,251.85 μs | 12.307 μs | 17.252 μs |  1.05 |    0.02 |      - |      - |   4.81 KB |        3.58 |
| Bare_Concurrent64     |    20.29 μs |  0.180 μs |  0.269 μs |  0.02 |    0.00 | 0.1526 |      - |   1.31 KB |        0.97 |
| Resilion_Concurrent64 |    21.88 μs |  0.438 μs |  0.656 μs |  0.02 |    0.00 | 0.4578 | 0.0916 |   3.94 KB |        2.93 |
| Polly_Concurrent64    |    23.34 μs |  0.966 μs |  1.446 μs |  0.02 |    0.00 | 0.6409 | 0.2136 |   5.37 KB |        3.99 |
