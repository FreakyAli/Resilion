```

BenchmarkDotNet v0.14.0, macOS 27.2 (26B123) [Darwin 27.2.0]
Apple M4 Pro, 1 CPU, 14 logical and 14 physical cores
.NET SDK 10.0.100
  [Host]    : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD
  MediumRun : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD

Job=MediumRun  IterationCount=15  LaunchCount=2  
WarmupCount=10  

```
| Method                | Mean        | Error     | StdDev     | Ratio | RatioSD | Gen0   | Gen1   | Allocated | Alloc Ratio |
|---------------------- |------------:|----------:|-----------:|------:|--------:|-------:|-------:|----------:|------------:|
| Bare_Sequential       | 1,174.30 μs | 14.775 μs |  20.224 μs |  1.00 |    0.02 |      - |      - |   1.33 KB |        1.00 |
| Resilion_Sequential   | 1,235.50 μs | 94.775 μs | 138.920 μs |  1.05 |    0.12 |      - |      - |   4.38 KB |        3.29 |
| Polly_Sequential      | 1,198.24 μs | 21.738 μs |  29.755 μs |  1.02 |    0.03 |      - |      - |   4.81 KB |        3.61 |
| Bare_Concurrent64     |    19.18 μs |  0.249 μs |   0.373 μs |  0.02 |    0.00 | 0.1526 |      - |   1.31 KB |        0.98 |
| Resilion_Concurrent64 |    21.29 μs |  0.653 μs |   0.977 μs |  0.02 |    0.00 | 0.5188 | 0.1221 |   4.34 KB |        3.26 |
| Polly_Concurrent64    |    21.56 μs |  0.803 μs |   1.202 μs |  0.02 |    0.00 | 0.6409 | 0.2136 |   5.38 KB |        4.04 |
