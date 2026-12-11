```

BenchmarkDotNet v0.14.0, macOS 27.2 (26B123) [Darwin 27.2.0]
Apple M4 Pro, 1 CPU, 14 logical and 14 physical cores
.NET SDK 10.0.100
  [Host]    : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD
  MediumRun : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD

Job=MediumRun  IterationCount=15  LaunchCount=2  
WarmupCount=10  

```
| Method                | Categories   | Mean        | Error    | StdDev   | Ratio | RatioSD | Gen0   | Gen1   | Allocated | Alloc Ratio |
|---------------------- |------------- |------------:|---------:|---------:|------:|--------:|-------:|-------:|----------:|------------:|
| Bare_Concurrent64     | Concurrent64 |    19.54 μs | 0.107 μs | 0.160 μs |  1.00 |    0.01 | 0.1526 |      - |   1.31 KB |        1.00 |
| Resilion_Concurrent64 | Concurrent64 |    21.29 μs | 0.332 μs | 0.497 μs |  1.09 |    0.03 | 0.4578 | 0.1221 |   3.94 KB |        3.02 |
| Polly_Concurrent64    | Concurrent64 |    23.33 μs | 1.427 μs | 2.136 μs |  1.19 |    0.11 | 0.6409 | 0.2136 |   5.37 KB |        4.11 |
|                       |              |             |          |          |       |         |        |        |           |             |
| Bare_Sequential       | Sequential   | 1,189.02 μs | 4.982 μs | 7.457 μs |  1.00 |    0.01 |      - |      - |   1.34 KB |        1.00 |
| Resilion_Sequential   | Sequential   | 1,203.54 μs | 6.661 μs | 9.970 μs |  1.01 |    0.01 |      - |      - |   3.98 KB |        2.96 |
| Polly_Sequential      | Sequential   | 1,205.95 μs | 6.543 μs | 8.956 μs |  1.01 |    0.01 |      - |      - |   4.81 KB |        3.58 |
